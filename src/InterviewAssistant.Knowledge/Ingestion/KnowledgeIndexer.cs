using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Knowledge.Indexing;
using InterviewAssistant.Knowledge.Parsing;

namespace InterviewAssistant.Knowledge.Ingestion;

/// <summary>Metadata applied to every document of one import.</summary>
public sealed record ImportOptions
{
    public string Category { get; init; } = "";
    public string? Version { get; init; }
    public string? Engine { get; init; }
    public string? Framework { get; init; }
    public string? License { get; init; }
    public string? SourceUrl { get; init; }
    /// <summary>Null = collection default.</summary>
    public TrustLevel? Trust { get; init; }
    /// <summary>Candidate profile that owns the imported documents (resume / project files).</summary>
    public string? ProfileId { get; init; }
    /// <summary>Extra ignore patterns for folder imports (glob).</summary>
    public IReadOnlyCollection<string> IgnorePatterns { get; init; } = [];
    public ImportLimits Limits { get; init; } = new();
    public ChunkingOptions Chunking { get; init; } = new();
}

public sealed record ImportProgress(int Done, int Total, string CurrentItem, int Failed);

public sealed record ImportItemResult(string Source, string? DocumentId, string Outcome, string Message);

public sealed record ImportReport(IReadOnlyList<ImportItemResult> Items, IReadOnlyList<string> Skipped, TimeSpan Elapsed)
{
    public int Imported => Items.Count(i => i.Outcome is "imported" or "updated");
    public int Duplicates => Items.Count(i => i.Outcome == "duplicate");
    public int Unchanged => Items.Count(i => i.Outcome == "unchanged");
    public int Failed => Items.Count(i => i.Outcome is "failed" or "unsupported");
    public string Summary => $"{Imported} imported, {Unchanged} unchanged, {Duplicates} duplicate(s), {Failed} failed, {Skipped.Count} skipped · {Elapsed.TotalSeconds:0.0} s";
}

/// <summary>
/// Ingestion pipeline: validate → parse (read-only) → redact secrets → flag injection text → chunk →
/// store with lexical index. Duplicate content (same hash in the collection) is skipped; a changed file
/// at a known path replaces its earlier version (incremental re-index). Cancellable; reports progress.
/// Never executes, opens links in, or runs anything from imported content.
/// </summary>
public sealed class KnowledgeIndexer(
    IKnowledgeRepository repository,
    DocumentParserRegistry? parsers = null,
    IDocumentChunker? chunker = null,
    TimeProvider? time = null)
{
    private readonly DocumentParserRegistry _parsers = parsers ?? new DocumentParserRegistry();
    private readonly IDocumentChunker _chunker = chunker ?? new StructureAwareChunker();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public DocumentParserRegistry Parsers => _parsers;

    public async Task<ImportReport> ImportFilesAsync(string collectionId, IReadOnlyList<string> paths, ImportOptions options, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var collection = await GetCollectionAsync(collectionId, ct).ConfigureAwait(false);
        var items = new List<ImportItemResult>();
        var skipped = new List<string>();
        var list = paths.Take(options.Limits.MaxDocumentsPerImport).ToList();
        if (paths.Count > list.Count) skipped.Add($"Only the first {list.Count} files were imported (limit).");
        for (var i = 0; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ImportProgress(i, list.Count, Path.GetFileName(list[i]), items.Count(x => x.Outcome is "failed" or "unsupported")));
            items.Add(await ImportFileAsync(collection, list[i], Path.GetFileName(list[i]), options, ct).ConfigureAwait(false));
        }
        progress?.Report(new ImportProgress(list.Count, list.Count, "", items.Count(x => x.Outcome is "failed" or "unsupported")));
        return new ImportReport(items, skipped, sw.Elapsed);
    }

    /// <summary>Imports every supported file under a folder (read-only; default + custom exclusions).</summary>
    public async Task<ImportReport> ImportDirectoryAsync(string collectionId, string root, ImportOptions options, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var collection = await GetCollectionAsync(collectionId, ct).ConfigureAwait(false);
        root = ImportSafety.ValidatePath(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The folder does not exist.");
        var skipped = new List<string>();
        var files = await Task.Run(() => ImportSafety.EnumerateFiles(root, _parsers.SupportedExtensions, options.IgnorePatterns, options.Limits.MaxDocumentsPerImport, skipped).ToList(), ct).ConfigureAwait(false);
        var items = new List<ImportItemResult>();
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(root, files[i]);
            progress?.Report(new ImportProgress(i, files.Count, relative, items.Count(x => x.Outcome is "failed" or "unsupported")));
            items.Add(await ImportFileAsync(collection, files[i], relative, options, ct).ConfigureAwait(false));
        }
        progress?.Report(new ImportProgress(files.Count, files.Count, "", items.Count(x => x.Outcome is "failed" or "unsupported")));
        return new ImportReport(items, skipped, sw.Elapsed);
    }

    /// <summary>Imports pasted text (job description, notes). <paramref name="format"/> is "md" or "txt".</summary>
    public async Task<ImportItemResult> ImportTextAsync(string collectionId, string title, string text, ImportOptions options, string format = "md", CancellationToken ct = default)
    {
        var collection = await GetCollectionAsync(collectionId, ct).ConfigureAwait(false);
        if (text.Length > options.Limits.MaxExtractedChars) return new ImportItemResult(title, null, "failed", "The text is longer than the import limit.");
        var extracted = format == "md" ? MarkdownParser.Parse(text, title) : PlainTextParser.Parse(text, title);
        return await StoreAsync(collection, extracted, sourcePath: "", sourceType: "pasted", fileSize: Encoding.UTF8.GetByteCount(text),
            modified: null, hashSource: Encoding.UTF8.GetBytes(text), options, existing: null, ct).ConfigureAwait(false);
    }

    /// <summary>Imports one built-in pack document (embedded Markdown with front matter).</summary>
    /// <param name="hashSalt">Mixed into the content hash (index-format version), so a changed indexer re-indexes packs.</param>
    public async Task<ImportItemResult> ImportPackDocumentAsync(KnowledgeCollection collection, string resourceName, string markdown, ImportOptions options, CancellationToken ct, string? hashSalt = null)
    {
        var extracted = MarkdownParser.Parse(markdown, resourceName);
        var hash = Encoding.UTF8.GetBytes(markdown + hashSalt);
        var existing = await repository.FindBySourcePathAsync(collection.Id, "pack:" + resourceName, ct).ConfigureAwait(false);
        return await StoreAsync(collection, extracted, "pack:" + resourceName, "pack", hash.Length, null, hash, options, existing, ct).ConfigureAwait(false);
    }

    private async Task<ImportItemResult> ImportFileAsync(KnowledgeCollection collection, string path, string display, ImportOptions options, CancellationToken ct)
    {
        try
        {
            var full = ImportSafety.ValidatePath(path);
            var info = new FileInfo(full);
            if (!info.Exists) return new ImportItemResult(display, null, "failed", "File not found.");
            var parser = _parsers.For(full);
            if (parser is null) return new ImportItemResult(display, null, "unsupported", $"Unsupported format ({info.Extension}). Supported: {string.Join(", ", _parsers.SupportedExtensions.Order())}.");
            if (info.Length > options.Limits.MaxFileBytes) return new ImportItemResult(display, null, "failed", $"Larger than the {options.Limits.MaxFileBytes / 1024 / 1024} MB limit.");

            var bytes = await File.ReadAllBytesAsync(full, ct).ConfigureAwait(false);
            var hash = Hash(bytes);
            var existing = await repository.FindBySourcePathAsync(collection.Id, full, ct).ConfigureAwait(false);
            if (existing is not null && existing.ContentHash == hash && existing.Status == DocumentStatus.Indexed)
                return new ImportItemResult(display, existing.Id, "unchanged", "Already indexed and unchanged.");
            var duplicate = await repository.FindByHashAsync(collection.Id, hash, ct).ConfigureAwait(false);
            if (duplicate is not null && duplicate.Id != existing?.Id)
                return new ImportItemResult(display, duplicate.Id, "duplicate", $"Same content as \"{duplicate.Title}\".");

            ExtractedDocument extracted;
            using (var ms = new MemoryStream(bytes, writable: false))
                extracted = await parser.ParseAsync(ms, info.Name, options.Limits, ct).ConfigureAwait(false);
            return await StoreAsync(collection, extracted, full, info.Extension.TrimStart('.').ToLowerInvariant(), info.Length,
                info.LastWriteTimeUtc, bytes, options, existing, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (DocumentImportException ex)
        {
            await RecordFailureAsync(collection, path, ex.Message, ex.Unsupported, ct).ConfigureAwait(false);
            return new ImportItemResult(display, null, ex.Unsupported ? "unsupported" : "failed", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new ImportItemResult(display, null, "failed", ex.Message);
        }
    }

    private async Task<ImportItemResult> StoreAsync(KnowledgeCollection collection, ExtractedDocument extracted, string sourcePath, string sourceType,
        long fileSize, DateTime? modified, byte[] hashSource, ImportOptions options, KnowledgeDocument? existing, CancellationToken ct)
    {
        var warnings = extracted.Warnings.ToList();
        var redactions = 0;
        var injection = false;
        var sections = extracted.Sections.Select(s =>
        {
            var (text, n) = ImportSafety.RedactSecrets(s.Text);
            redactions += n;
            injection |= ImportSafety.LooksLikePromptInjection(text);
            return s with { Text = text };
        }).ToList();
        if (redactions > 0) warnings.Add($"{redactions} possible secret(s) (keys, tokens, passwords) were redacted before indexing.");
        if (injection) warnings.Add("Contains text that addresses an AI model (possible prompt injection). It is indexed as data only and never followed.");
        var doc = extracted with { Sections = sections };
        var meta = extracted.Metadata;

        var id = existing?.Id ?? Guid.NewGuid().ToString("N");
        var chunks = _chunker.Chunk(id, doc, options.Chunking);
        var document = new KnowledgeDocument
        {
            Id = id,
            CollectionId = collection.Id,
            Title = Limit(meta.GetValueOrDefault("title") ?? doc.Title, 200),
            SourcePath = sourcePath,
            SourceUrl = options.SourceUrl ?? meta.GetValueOrDefault("source"),
            Category = options.Category.Length > 0 ? options.Category : meta.GetValueOrDefault("category") ?? "",
            ContentHash = Hash(hashSource),
            FileSize = fileSize,
            ImportedUtc = _time.GetUtcNow(),
            ModifiedUtc = modified is { } m ? new DateTimeOffset(m, TimeSpan.Zero) : null,
            Version = options.Version ?? meta.GetValueOrDefault("version"),
            SourceType = sourceType,
            Language = meta.GetValueOrDefault("language") ?? doc.Language,
            License = options.License ?? meta.GetValueOrDefault("license"),
            Status = chunks.Count > 0 ? DocumentStatus.Indexed : DocumentStatus.Failed,
            Warnings = string.Join("\n", warnings),
            Owner = collection.Owner,
            Trust = options.Trust ?? collection.DefaultTrust,
            Engine = options.Engine ?? meta.GetValueOrDefault("engine") ?? collection.Engine,
            Framework = options.Framework ?? meta.GetValueOrDefault("framework") ?? collection.Framework,
            ChunkCount = chunks.Count,
            TextChars = sections.Sum(s => (long)s.Text.Length),
            ProfileId = options.ProfileId ?? existing?.ProfileId,
        };
        await repository.SaveDocumentAsync(document, chunks, JsonSerializer.Serialize(sections, Json), ct).ConfigureAwait(false);
        return new ImportItemResult(document.Title, id, existing is null ? "imported" : "updated",
            $"{chunks.Count} chunk(s)" + (warnings.Count > 0 ? " · " + string.Join(" ", warnings) : ""));
    }

    /// <summary>
    /// Re-indexes a collection: file documents whose file changed are re-imported, missing files are
    /// reported, and with <paramref name="rechunk"/> every document is re-chunked from its stored text
    /// (needed after changing chunk size or the terminology dictionary).
    /// </summary>
    public async Task<ImportReport> ReindexCollectionAsync(string collectionId, ImportOptions options, bool rechunk, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var collection = await GetCollectionAsync(collectionId, ct).ConfigureAwait(false);
        var docs = await repository.ListDocumentsAsync(collectionId, ct).ConfigureAwait(false);
        var items = new List<ImportItemResult>();
        for (var i = 0; i < docs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var d = docs[i];
            progress?.Report(new ImportProgress(i, docs.Count, d.Title, items.Count(x => x.Outcome == "failed")));
            var isFile = d.SourcePath.Length > 0 && !d.SourcePath.StartsWith("pack:", StringComparison.Ordinal) && Path.IsPathRooted(d.SourcePath);
            if (isFile && File.Exists(d.SourcePath) && !rechunk)
            {
                items.Add(await ImportFileAsync(collection, d.SourcePath, d.Title, options with { Category = d.Category, Version = d.Version, Engine = d.Engine, Framework = d.Framework, License = d.License, SourceUrl = d.SourceUrl, Trust = d.Trust }, ct).ConfigureAwait(false));
                continue;
            }
            if (isFile && !File.Exists(d.SourcePath) && !rechunk)
            {
                items.Add(new ImportItemResult(d.Title, d.Id, "unchanged", "Source file no longer exists; the indexed copy was kept."));
                continue;
            }
            if (!rechunk)
            {
                items.Add(new ImportItemResult(d.Title, d.Id, "unchanged", ""));
                continue;
            }
            items.Add(await RechunkAsync(d, options.Chunking, ct).ConfigureAwait(false));
        }
        progress?.Report(new ImportProgress(docs.Count, docs.Count, "", items.Count(x => x.Outcome == "failed")));
        return new ImportReport(items, [], sw.Elapsed);
    }

    private async Task<ImportItemResult> RechunkAsync(KnowledgeDocument d, ChunkingOptions chunking, CancellationToken ct)
    {
        var json = await repository.GetDocumentSectionsAsync(d.Id, ct).ConfigureAwait(false);
        var sections = json is null ? null : JsonSerializer.Deserialize<List<TextSection>>(json, Json);
        if (sections is null || sections.Count == 0) return new ImportItemResult(d.Title, d.Id, "failed", "No stored text to re-chunk; import the file again.");
        var chunks = _chunker.Chunk(d.Id, new ExtractedDocument(d.Title, sections, [], d.Language), chunking);
        await repository.SaveDocumentAsync(d with { ChunkCount = chunks.Count, Status = DocumentStatus.Indexed }, chunks, null, ct).ConfigureAwait(false);
        return new ImportItemResult(d.Title, d.Id, "updated", $"{chunks.Count} chunk(s)");
    }

    private async Task RecordFailureAsync(KnowledgeCollection collection, string path, string message, bool unsupported, CancellationToken ct)
    {
        // Failed imports are listed in the collection so the user sees them (no chunks are stored).
        try
        {
            var existing = await repository.FindBySourcePathAsync(collection.Id, path, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                await repository.UpdateDocumentStatusAsync(existing.Id, unsupported ? DocumentStatus.Unsupported : DocumentStatus.Failed, message, ct).ConfigureAwait(false);
                return;
            }
            var info = new FileInfo(path);
            await repository.SaveDocumentAsync(new KnowledgeDocument
            {
                Id = Guid.NewGuid().ToString("N"),
                CollectionId = collection.Id,
                Title = info.Name,
                SourcePath = Path.GetFullPath(path),
                ContentHash = "",
                FileSize = info.Exists ? info.Length : 0,
                ImportedUtc = _time.GetUtcNow(),
                SourceType = info.Extension.TrimStart('.').ToLowerInvariant(),
                Status = unsupported ? DocumentStatus.Unsupported : DocumentStatus.Failed,
                Warnings = message,
                Owner = collection.Owner,
                Trust = collection.DefaultTrust,
            }, [], null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Recording the failure is best effort; the report still carries it.
        }
    }

    private async Task<KnowledgeCollection> GetCollectionAsync(string id, CancellationToken ct) =>
        (await repository.ListCollectionsAsync(ct).ConfigureAwait(false)).FirstOrDefault(c => c.Id == id)
        ?? throw new InvalidOperationException("The knowledge collection does not exist.");

    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Limit(string s, int max) => s.Length <= max ? s : s[..max];
}
