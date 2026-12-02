using InterviewAssistant.Core.Export;

namespace InterviewAssistant.Export;

public enum ExistingFilePolicy
{
    /// <summary>Refuse (the caller asks the user first). Default: never overwrite silently.</summary>
    Fail = 0,
    /// <summary>The user confirmed replacing the file.</summary>
    Overwrite = 1,
    /// <summary>Write "name (2).ext" instead.</summary>
    KeepBoth = 2,
}

public sealed record ExportResult(string Path, long Bytes, TimeSpan Elapsed);

/// <summary>
/// Writes exports safely: the provider renders into a temporary file in the destination folder, which is
/// moved into place only after it was written completely, so a failure or cancellation never leaves a
/// truncated document or replaces an existing one.
/// </summary>
public sealed class ExportService
{
    private readonly Dictionary<ExportFormat, IExportProvider> _providers;

    public ExportService(IEnumerable<IExportProvider>? providers = null)
    {
        var list = providers?.ToList();
        // An empty list (e.g. an unregistered IEnumerable resolved by DI) means "use the built-in formats".
        _providers = (list is { Count: > 0 } ? list : [new TxtExportProvider(), new MarkdownExportProvider(), new JsonExportProvider(), new CsvExportProvider(),
            new SrtExportProvider(), new DocxExportProvider(), new PdfExportProvider()]).ToDictionary(p => p.Format);
    }

    public IReadOnlyCollection<IExportProvider> Providers => _providers.Values;

    public IExportProvider For(ExportFormat format) => _providers.TryGetValue(format, out var p) ? p : throw new ExportException($"The {format} format is not available.");

    public string DialogFilter(ExportFormat format) { var p = For(format); return $"{p.DisplayName} (*{p.Extension})|*{p.Extension}"; }

    /// <summary>Plain-text preview of the document (what the export will contain, independent of the file format).</summary>
    public static string Preview(ExportDocument document, int maxChars = 20_000)
    {
        var text = document.Options.Format switch
        {
            ExportFormat.Srt => SrtExportProvider.Build(document),
            ExportFormat.Csv => CsvExportProvider.Build(document),
            ExportFormat.Markdown => MarkdownExportProvider.Build(document),
            _ => TxtExportProvider.Build(document),
        };
        return text.Length <= maxChars ? text : text[..maxChars] + "\n… (preview truncated)";
    }

    public async Task<ExportResult> ExportAsync(ExportDocument document, string path, ExistingFilePolicy policy, CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var provider = For(document.Options.Format);
        var target = Validate(path, provider.Extension);
        if (File.Exists(target))
        {
            switch (policy)
            {
                case ExistingFilePolicy.Fail: throw new ExportException($"\"{Path.GetFileName(target)}\" already exists. Choose another name or confirm replacing it.");
                case ExistingFilePolicy.KeepBoth: target = NextFreeName(target); break;
            }
        }
        var temp = Path.Combine(Path.GetDirectoryName(target)!, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.partial");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous))
            {
                await provider.WriteAsync(document, stream, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite: policy == ExistingFilePolicy.Overwrite);
            return new ExportResult(target, new FileInfo(target).Length, started.Elapsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ExportException)
        {
            TryDelete(temp);
            throw new ExportException(Describe(ex, target), ex);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>Full path with the right extension; refuses device paths, invalid names and missing folders.</summary>
    public static string Validate(string path, string extension)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ExportException("Choose where to save the export.");
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal))
            throw new ExportException("Exports cannot be written to device paths.");
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new ExportException("The file name is not valid.", ex); }
        var name = Path.GetFileName(full);
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.TrimEnd('.', ' ').Length == 0)
            throw new ExportException("The file name is not valid.");
        var stem = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3])))
            throw new ExportException("That file name is reserved by Windows.");
        if (!string.Equals(Path.GetExtension(full), extension, StringComparison.OrdinalIgnoreCase)) full += extension;
        var dir = Path.GetDirectoryName(full);
        if (dir is null || !Directory.Exists(dir)) throw new ExportException("The destination folder does not exist.");
        return full;
    }

    public static string NextFreeName(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; i < 10_000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        throw new ExportException("Could not find a free file name.");
    }

    private static string Describe(Exception ex, string target) => ex switch
    {
        UnauthorizedAccessException => $"Windows denied access to \"{Path.GetDirectoryName(target)}\". Choose a folder you can write to (for example Documents).",
        IOException io when (io.HResult & 0xFFFF) is 0x70 or 0x27 => "There is not enough free disk space for the export.",
        IOException io when (io.HResult & 0xFFFF) is 0x20 or 0x21 => $"\"{Path.GetFileName(target)}\" is open in another program. Close it and try again.",
        IOException => $"The export could not be written: {ex.Message}",
        _ => $"The export failed: {ex.Message}",
    };

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
