using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using InterviewAssistant.Core.Knowledge;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace InterviewAssistant.Knowledge.Parsing;

internal static class StreamLimits
{
    /// <summary>Copies into memory (parsers need a seekable stream) while enforcing the file-size limit.</summary>
    public static async Task<MemoryStream> BufferAsync(Stream content, ImportLimits limits, CancellationToken ct)
    {
        var ms = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (ms.Length > limits.MaxFileBytes) throw new DocumentImportException($"The file is larger than the {limits.MaxFileBytes / 1024 / 1024} MB limit.");
        }
        ms.Position = 0;
        return ms;
    }
}

/// <summary>
/// PDF text extraction with PdfPig (Apache-2.0, fully managed, local). One section per page. PDFs that
/// contain only scanned images have no text layer: that is reported as a failure, never as success.
/// OCR is not performed.
/// </summary>
public sealed class PdfDocumentParser : IDocumentParser
{
    public IReadOnlyCollection<string> Extensions { get; } = [".pdf"];

    public async Task<ExtractedDocument> ParseAsync(Stream content, string fileName, ImportLimits limits, CancellationToken ct)
    {
        await using var ms = await StreamLimits.BufferAsync(content, limits, ct).ConfigureAwait(false);
        return await Task.Run(() => Parse(ms, fileName, limits, ct), ct).ConfigureAwait(false);
    }

    private static ExtractedDocument Parse(Stream ms, string fileName, ImportLimits limits, CancellationToken ct)
    {
        PdfDocument pdf;
        try
        {
            pdf = PdfDocument.Open(ms, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new DocumentImportException("The PDF is password-protected. Remove the protection and import it again.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DocumentImportException($"The PDF could not be read ({ex.GetType().Name}). It may be damaged.");
        }

        using (pdf)
        {
            var warnings = new List<string>();
            var sections = new List<TextSection>();
            var total = 0;
            var pages = pdf.NumberOfPages;
            if (pages > limits.MaxPdfPages) warnings.Add($"Only the first {limits.MaxPdfPages} of {pages} pages were imported.");
            var emptyPages = 0;
            for (var p = 1; p <= Math.Min(pages, limits.MaxPdfPages); p++)
            {
                ct.ThrowIfCancellationRequested();
                string text;
                try
                {
                    var page = pdf.GetPage(p);
                    text = ContentOrderTextExtractor.GetText(page);
                    if (string.IsNullOrWhiteSpace(text)) text = page.Text;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    warnings.Add($"Page {p} could not be read ({ex.GetType().Name}).");
                    continue;
                }
                text = TextDecoding.Clean(text.Replace("\r\n", "\n")).Trim();
                if (text.Length < 10)
                {
                    emptyPages++;
                    continue;
                }
                total += text.Length;
                if (total > limits.MaxExtractedChars) throw new DocumentImportException($"The extracted text exceeds the {limits.MaxExtractedChars:N0}-character limit.");
                sections.Add(new TextSection("", text, $"p. {p}"));
            }

            if (sections.Count == 0)
                throw new DocumentImportException(pages == 0
                    ? "The PDF has no pages."
                    : "No extractable text: this PDF appears to contain scanned images only. OCR is not supported — import a text-based PDF, DOCX or TXT instead.");
            if (emptyPages > 0) warnings.Add($"{emptyPages} page(s) had no extractable text (scanned images or blank) and were skipped.");

            var title = pdf.Information?.Title is { Length: > 0 } t ? t : Path.GetFileNameWithoutExtension(fileName);
            var all = string.Join("\n", sections.Select(s => s.Text));
            return new ExtractedDocument(title, sections, warnings, TextDecoding.GuessLanguage(all), pages);
        }
    }
}

/// <summary>
/// DOCX extraction with the Open XML SDK (MIT): opened read-only; headings become sections, lists and
/// tables keep their structure. Macros (.docm), embedded objects and external content are never processed.
/// </summary>
public sealed class DocxDocumentParser : IDocumentParser
{
    public IReadOnlyCollection<string> Extensions { get; } = [".docx"];

    public async Task<ExtractedDocument> ParseAsync(Stream content, string fileName, ImportLimits limits, CancellationToken ct)
    {
        await using var ms = await StreamLimits.BufferAsync(content, limits, ct).ConfigureAwait(false);
        return await Task.Run(() => Parse(ms, fileName, limits, ct), ct).ConfigureAwait(false);
    }

    private static ExtractedDocument Parse(Stream ms, string fileName, ImportLimits limits, CancellationToken ct)
    {
        WordprocessingDocument doc;
        try
        {
            doc = WordprocessingDocument.Open(ms, false, new OpenSettings { AutoSave = false });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DocumentImportException($"The DOCX file could not be read ({ex.GetType().Name}). It may be damaged or not a Word document.");
        }

        using (doc)
        {
            var body = doc.MainDocumentPart?.Document?.Body ?? throw new DocumentImportException("The DOCX file has no document body.");
            var sections = new List<TextSection>();
            var heading = "";
            var title = doc.PackageProperties.Title is { Length: > 0 } t ? t : "";
            var buffer = new StringBuilder();
            var block = 0;
            var total = 0;

            void Flush()
            {
                var text = buffer.ToString().Trim();
                if (text.Length > 0) sections.Add(new TextSection(heading, text, $"section {++block}"));
                buffer.Clear();
            }

            foreach (var element in body.Elements())
            {
                ct.ThrowIfCancellationRequested();
                switch (element)
                {
                    case Paragraph p:
                    {
                        var text = string.Concat(p.Descendants<Text>().Select(x => x.Text)).Trim();
                        if (text.Length == 0) continue;
                        var style = p.ParagraphProperties?.ParagraphStyleId?.Val?.Value ?? "";
                        if (style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) || style.Equals("Title", StringComparison.OrdinalIgnoreCase))
                        {
                            Flush();
                            heading = text;
                            if (title.Length == 0) title = text;
                            continue;
                        }
                        var isList = p.ParagraphProperties?.NumberingProperties is not null || style.Contains("List", StringComparison.OrdinalIgnoreCase);
                        buffer.AppendLine(isList ? "- " + text : text);
                        total += text.Length;
                        break;
                    }
                    case Table table:
                        foreach (var row in table.Elements<TableRow>())
                        {
                            var cells = row.Elements<TableCell>().Select(c => string.Join(" ", c.Descendants<Text>().Select(x => x.Text)).Trim());
                            var line = string.Join(" | ", cells);
                            buffer.AppendLine(line);
                            total += line.Length;
                        }
                        break;
                }
                if (total > limits.MaxExtractedChars) throw new DocumentImportException($"The extracted text exceeds the {limits.MaxExtractedChars:N0}-character limit.");
            }
            Flush();
            if (sections.Count == 0) throw new DocumentImportException("The DOCX file contains no text.");
            var all = string.Join("\n", sections.Select(s => s.Text));
            return new ExtractedDocument(title.Length > 0 ? title : Path.GetFileNameWithoutExtension(fileName), sections.Select(s => s with { Text = TextDecoding.Clean(s.Text) }).ToList(),
                [], TextDecoding.GuessLanguage(all));
        }
    }
}

/// <summary>Picks a parser by file extension.</summary>
public sealed class DocumentParserRegistry
{
    private readonly Dictionary<string, IDocumentParser> _byExtension = new(StringComparer.OrdinalIgnoreCase);

    public DocumentParserRegistry(IEnumerable<IDocumentParser>? parsers = null)
    {
        foreach (var p in parsers ?? [new PlainTextParser(), new MarkdownParser(), new SourceCodeParser(), new HtmlParser(), new PdfDocumentParser(), new DocxDocumentParser()])
            foreach (var ext in p.Extensions) _byExtension[ext] = p;
    }

    public IReadOnlyCollection<string> SupportedExtensions => _byExtension.Keys;

    public IDocumentParser? For(string fileName) => _byExtension.GetValueOrDefault(Path.GetExtension(fileName));

    /// <summary>Open-file dialog filter covering every supported format.</summary>
    public string DialogFilter => "Supported documents|" + string.Join(";", _byExtension.Keys.Order().Select(e => "*" + e));
}
