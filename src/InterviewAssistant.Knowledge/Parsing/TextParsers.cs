using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Knowledge;

namespace InterviewAssistant.Knowledge.Parsing;

/// <summary>Shared helpers: safe text decoding, binary detection, size limits, language guess.</summary>
internal static class TextDecoding
{
    static TextDecoding() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static async Task<string> ReadAllTextAsync(Stream stream, ImportLimits limits, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (ms.Length > limits.MaxFileBytes) throw new DocumentImportException($"The file is larger than the {limits.MaxFileBytes / 1024 / 1024} MB limit.");
        }
        var bytes = ms.ToArray();
        var probe = bytes.AsSpan(0, Math.Min(bytes.Length, 8192));
        if (probe.IndexOf((byte)0) >= 0 && !HasUtf16Bom(bytes))
            throw new DocumentImportException("The file looks binary, not text.", unsupported: true);
        var text = Decode(bytes);
        if (text.Length > limits.MaxExtractedChars)
            throw new DocumentImportException($"The extracted text exceeds the {limits.MaxExtractedChars:N0}-character limit.");
        return text.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    private static bool HasUtf16Bom(byte[] b) => b.Length >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF));

    /// <summary>BOM → that encoding; valid UTF-8 → UTF-8; otherwise GB18030 (common for Chinese files), else Latin-1.</summary>
    internal static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (HasUtf16Bom(bytes)) return (bytes[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            try { return Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes); }
            catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
        }
    }

    public static string GuessLanguage(string text)
    {
        var sample = text.Length > 20000 ? text[..20000] : text;
        return ScriptDetector.Detect(sample) switch
        {
            Core.Models.DetectedLanguage.Mandarin => "zh",
            Core.Models.DetectedLanguage.Mixed => "mixed",
            _ => "en",
        };
    }

    /// <summary>Removes control characters (except newlines / tabs) that could confuse prompts or the UI.</summary>
    public static string Clean(string s) =>
        new(s.Where(c => !char.IsControl(c) || c is '\n' or '\t').ToArray());
}

/// <summary>Plain text: paragraphs grouped into sections with line references.</summary>
public sealed class PlainTextParser : IDocumentParser
{
    public IReadOnlyCollection<string> Extensions { get; } = [".txt", ".text", ".log"];

    public async Task<ExtractedDocument> ParseAsync(Stream content, string fileName, ImportLimits limits, CancellationToken ct)
    {
        var text = await TextDecoding.ReadAllTextAsync(content, limits, ct).ConfigureAwait(false);
        return Parse(text, Path.GetFileNameWithoutExtension(fileName));
    }

    public static ExtractedDocument Parse(string text, string title)
    {
        text = TextDecoding.Clean(text.Replace("\r\n", "\n"));
        return new ExtractedDocument(title, ParagraphSections(text), [], TextDecoding.GuessLanguage(text));
    }

    /// <summary>Paragraphs (blank-line separated) with "lines a–b" locations.</summary>
    internal static List<TextSection> ParagraphSections(string text, string heading = "", bool isCode = false, int lineOffset = 0)
    {
        var sections = new List<TextSection>();
        var lines = text.Split('\n');
        var start = -1;
        var sb = new StringBuilder();
        for (var i = 0; i <= lines.Length; i++)
        {
            var blank = i == lines.Length || string.IsNullOrWhiteSpace(lines[i]);
            if (!blank)
            {
                if (start < 0) start = i;
                sb.AppendLine(lines[i].TrimEnd());
            }
            else if (start >= 0)
            {
                sections.Add(new TextSection(heading, sb.ToString().TrimEnd(), $"lines {start + 1 + lineOffset}–{i + lineOffset}", isCode));
                sb.Clear();
                start = -1;
            }
        }
        return sections;
    }
}

/// <summary>
/// Markdown: YAML-style front matter (metadata), heading hierarchy (heading path kept with each section),
/// fenced code blocks kept whole.
/// </summary>
public sealed partial class MarkdownParser : IDocumentParser
{
    public IReadOnlyCollection<string> Extensions { get; } = [".md", ".markdown"];

    // A closing "###" sequence must be separated by whitespace, so "C#" at the end of a heading is kept.
    [GeneratedRegex(@"^(#{1,6})\s+(.+?)(?:\s+#+)?\s*$")]
    private static partial Regex HeadingRegex();

    public async Task<ExtractedDocument> ParseAsync(Stream content, string fileName, ImportLimits limits, CancellationToken ct)
    {
        var text = TextDecoding.Clean(await TextDecoding.ReadAllTextAsync(content, limits, ct).ConfigureAwait(false));
        return Parse(text, Path.GetFileNameWithoutExtension(fileName));
    }

    public static ExtractedDocument Parse(string text, string fallbackTitle)
    {
        var lines = text.Split('\n');
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            for (i = 1; i < lines.Length && lines[i].Trim() != "---"; i++)
            {
                var colon = lines[i].IndexOf(':');
                if (colon > 0) metadata[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim().Trim('"');
            }
            i++;
        }

        var sections = new List<TextSection>();
        var headingPath = new string?[7];
        string title = metadata.GetValueOrDefault("title") ?? "";
        var buffer = new StringBuilder();
        var bufferStart = i;
        var inCode = false;
        var codeStart = 0;
        var code = new StringBuilder();

        string CurrentHeading() => string.Join(" › ", headingPath.Skip(1).Where(h => h is not null));
        void FlushText(int endLine)
        {
            var t = buffer.ToString().Trim();
            if (t.Length > 0)
                sections.AddRange(PlainTextParser.ParagraphSections(t, CurrentHeading(), lineOffset: bufferStart)
                    .Select(s => s with { Location = $"lines {bufferStart + 1}–{endLine}" }));
            buffer.Clear();
        }

        for (; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal) || line.TrimStart().StartsWith("~~~", StringComparison.Ordinal))
            {
                if (!inCode)
                {
                    FlushText(i);
                    inCode = true;
                    codeStart = i;
                    code.Clear().AppendLine(line);
                }
                else
                {
                    code.AppendLine(line);
                    sections.Add(new TextSection(CurrentHeading(), code.ToString().TrimEnd(), $"lines {codeStart + 1}–{i + 1}", IsCode: true));
                    inCode = false;
                    bufferStart = i + 1;
                }
                continue;
            }
            if (inCode)
            {
                code.AppendLine(line);
                continue;
            }
            var m = HeadingRegex().Match(line);
            if (m.Success)
            {
                FlushText(i);
                var level = m.Groups[1].Length;
                headingPath[level] = m.Groups[2].Value.Trim();
                for (var l = level + 1; l < headingPath.Length; l++) headingPath[l] = null;
                if (level == 1 && title.Length == 0) title = headingPath[1]!;
                bufferStart = i + 1;
                continue;
            }
            if (buffer.Length == 0) bufferStart = i;
            buffer.AppendLine(line);
        }
        if (inCode) sections.Add(new TextSection(CurrentHeading(), code.ToString().TrimEnd(), $"lines {codeStart + 1}–{lines.Length}", IsCode: true));
        FlushText(lines.Length);

        return new ExtractedDocument(title.Length > 0 ? title : fallbackTitle, sections, [], TextDecoding.GuessLanguage(text)) { Metadata = metadata };
    }
}

/// <summary>
/// Source and data files (C#, GDScript, shaders, JSON, YAML…): read as text, never executed. Sections
/// follow blank-line separated blocks; the nearest type / method declaration is used as the heading.
/// </summary>
public sealed partial class SourceCodeParser : IDocumentParser
{
    public IReadOnlyCollection<string> Extensions { get; } = [".cs", ".gd", ".shader", ".hlsl", ".cginc", ".json", ".yaml", ".yml", ".xml", ".csproj", ".toml", ".ini", ".cfg"];

    [GeneratedRegex(@"^\s*(public|internal|private|protected|partial|static|sealed|abstract|class|struct|interface|record|enum|func|extends|class_name)\b.*", RegexOptions.CultureInvariant)]
    private static partial Regex DeclarationRegex();

    public async Task<ExtractedDocument> ParseAsync(Stream content, string fileName, ImportLimits limits, CancellationToken ct)
    {
        var text = TextDecoding.Clean(await TextDecoding.ReadAllTextAsync(content, limits, ct).ConfigureAwait(false));
        var lines = text.Split('\n');
        var sections = new List<TextSection>();
        var heading = "";
        var start = -1;
        var sb = new StringBuilder();
        for (var i = 0; i <= lines.Length; i++)
        {
            var blank = i == lines.Length || string.IsNullOrWhiteSpace(lines[i]);
            if (!blank)
            {
                if (start < 0) start = i;
                if (DeclarationRegex().IsMatch(lines[i]) && lines[i].Length < 200) heading = lines[i].Trim().TrimEnd('{').Trim();
                sb.AppendLine(lines[i].TrimEnd());
            }
            else if (start >= 0)
            {
                sections.Add(new TextSection(heading, sb.ToString().TrimEnd(), $"lines {start + 1}–{i}", IsCode: true));
                sb.Clear();
                start = -1;
            }
        }
        return new ExtractedDocument(Path.GetFileName(fileName), sections, [], "en");
    }
}

/// <summary>
/// HTML: scripts, styles and other active content removed; tags stripped; entities decoded; headings
/// become sections. Links are never followed and nothing is loaded from the network.
/// </summary>
public sealed partial class HtmlParser : IDocumentParser
{
    public IReadOnlyCollection<string> Extensions { get; } = [".html", ".htm"];

    [GeneratedRegex(@"<(script|style|noscript|iframe|object|embed|svg|template)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ActiveContentRegex();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"<h([1-6])[^>]*>(.*?)</h\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<(br|/p|/div|/li|/tr|/h[1-6]|/pre|/section|/article)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEndRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex SpacesRegex();

    public async Task<ExtractedDocument> ParseAsync(Stream content, string fileName, ImportLimits limits, CancellationToken ct)
    {
        var html = await TextDecoding.ReadAllTextAsync(content, limits, ct).ConfigureAwait(false);
        var title = TitleRegex().Match(html) is { Success: true } t ? Strip(t.Groups[1].Value).Trim() : Path.GetFileNameWithoutExtension(fileName);
        html = ActiveContentRegex().Replace(CommentRegex().Replace(html, " "), " ");
        // Turn headings into Markdown headings so the Markdown parser builds the section structure.
        html = HeadingRegex().Replace(html, m => $"\n\n{new string('#', int.Parse(m.Groups[1].Value))} {Strip(m.Groups[2].Value).Trim()}\n\n");
        var text = BlockEndRegex().Replace(html, "\n");
        text = Strip(text);
        text = string.Join('\n', text.Split('\n').Select(l => SpacesRegex().Replace(l, " ").Trim()));
        var doc = MarkdownParser.Parse(TextDecoding.Clean(text), title);
        return doc with { Title = string.IsNullOrWhiteSpace(title) ? doc.Title : title, Warnings = ["HTML: scripts and styles removed; links were not followed."] };
    }

    private static string Strip(string s) => WebUtility.HtmlDecode(TagRegex().Replace(s, " "));
}
