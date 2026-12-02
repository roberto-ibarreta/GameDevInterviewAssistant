using System.Reflection;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Knowledge.Ingestion;

namespace InterviewAssistant.Knowledge.Packs;

/// <summary>
/// Default collections and the built-in knowledge packs (original summaries embedded as Markdown with
/// front matter: title, collection, engine, framework, version, source URL, license). Installing is
/// idempotent: unchanged pack documents are skipped, changed ones are re-indexed.
/// </summary>
public static class KnowledgePacks
{
    /// <summary>Bump when pack content changes so the app re-checks the packs at startup.</summary>
    public const string Version = "2026.12.1";

    /// <summary>Bump when parsing, chunking or tokenization changes: installed packs are then re-indexed at startup.</summary>
    public const int IndexFormat = 3;

    private static string Salt => $"|index-format:{IndexFormat}";

    public static IReadOnlyList<KnowledgeCollection> DefaultCollections(DateTimeOffset now) =>
    [
        Built("unity", "Unity", "Unity engine scripting, lifecycle, assets and serialization.", engine: "Unity"),
        Built("godot", "Godot", "Godot 4 engine with C#: nodes, scenes, signals, resources.", engine: "Godot"),
        Built("csharp", "C#", "C# language and .NET runtime fundamentals."),
        Built("multiplayer", "Multiplayer Networking", "Engine-neutral multiplayer concepts: authority, prediction, reconciliation, interpolation, lag compensation."),
        Built("photon", "Photon", "Photon PUN 2, Fusion 2 and Quantum 3.", engine: "Unity", framework: "Photon"),
        Built("mirror", "Mirror", "Mirror networking for Unity.", engine: "Unity", framework: "Mirror"),
        Built("fishnet", "FishNet", "Fish-Networking for Unity.", engine: "Unity", framework: "FishNet"),
        Built("unity-netcode", "Unity Netcode", "Netcode for GameObjects and Netcode for Entities.", engine: "Unity"),
        Built("godot-multiplayer", "Godot Multiplayer", "Godot 4 MultiplayerAPI, spawner and synchronizer.", engine: "Godot", framework: "Godot MultiplayerAPI"),
        Built("architecture", "Software Architecture", "Patterns and architecture for game code."),
        Built("performance", "Performance Optimization", "Profiling, memory, rendering and CPU optimization."),
        Built("candidate-experience", "Candidate Experience", "Resumes and project documents of candidate profiles (unverified until reviewed).",
            owner: KnowledgeOwner.CandidateExperience, trust: TrustLevel.Unverified),
        Built("interview-prep", "Interview Preparation", "Interview technique and preparation notes.", owner: KnowledgeOwner.InterviewPreparation),
        Built("custom", "Custom Knowledge", "Your own notes and documents.", owner: KnowledgeOwner.StudyNotes, trust: TrustLevel.UserNotes),
    ];

    private static KnowledgeCollection Built(string id, string name, string description, string? engine = null, string? framework = null,
        KnowledgeOwner owner = KnowledgeOwner.TechnicalDocumentation, TrustLevel trust = TrustLevel.AuthoritativeDocumentation) => new()
    {
        Id = id, Name = name, Description = description, BuiltIn = true, Enabled = true, Owner = owner, DefaultTrust = trust,
        Engine = engine, Framework = framework, CreatedUtc = DateTimeOffset.UnixEpoch,
    };

    /// <summary>Embedded pack documents: (resource file name, markdown text, target collection id).</summary>
    public static IReadOnlyList<(string Name, string Markdown, string CollectionId)> Documents()
    {
        var asm = typeof(KnowledgePacks).Assembly;
        var list = new List<(string, string, string)>();
        foreach (var resource in asm.GetManifestResourceNames().Where(n => n.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            using var stream = asm.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd().Replace("\r\n", "\n");
            var name = FileName(resource);
            var collection = FrontMatter(text, "collection") ?? "custom";
            list.Add((name, text, collection));
        }
        return list;
    }

    /// <summary>
    /// Creates missing default collections (existing ones keep the user's enabled flag) and indexes the packs.
    /// </summary>
    public static async Task<ImportReport> InstallAsync(IKnowledgeRepository repository, KnowledgeIndexer indexer, ImportOptions options, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var existing = (await repository.ListCollectionsAsync(ct).ConfigureAwait(false)).ToDictionary(c => c.Id);
        var now = DateTimeOffset.UtcNow;
        foreach (var c in DefaultCollections(now))
            if (!existing.ContainsKey(c.Id))
                await repository.UpsertCollectionAsync(c with { CreatedUtc = now }, ct).ConfigureAwait(false);
        var collections = (await repository.ListCollectionsAsync(ct).ConfigureAwait(false)).ToDictionary(c => c.Id);

        var items = new List<ImportItemResult>();
        foreach (var (name, markdown, collectionId) in Documents())
        {
            ct.ThrowIfCancellationRequested();
            if (!collections.TryGetValue(collectionId, out var collection))
            {
                items.Add(new ImportItemResult(name, null, "failed", $"Unknown collection '{collectionId}'."));
                continue;
            }
            var hash = KnowledgeIndexer.Hash(System.Text.Encoding.UTF8.GetBytes(markdown + Salt));
            var current = await repository.FindBySourcePathAsync(collection.Id, "pack:" + name, ct).ConfigureAwait(false);
            if (current is not null && current.ContentHash == hash && current.Status == DocumentStatus.Indexed)
            {
                items.Add(new ImportItemResult(name, current.Id, "unchanged", ""));
                continue;
            }
            items.Add(await indexer.ImportPackDocumentAsync(collection, name, markdown, options with { Trust = TrustLevel.AuthoritativeDocumentation, Category = "" }, ct, Salt).ConfigureAwait(false));
        }
        return new ImportReport(items, [], sw.Elapsed);
    }

    private static string FileName(string resource)
    {
        // "InterviewAssistant.Knowledge.Packs.unity-ngo.md" → "unity-ngo.md"
        var withoutExt = resource[..^3];
        var dot = withoutExt.LastIndexOf('.');
        return (dot >= 0 ? withoutExt[(dot + 1)..] : withoutExt) + ".md";
    }

    internal static string? FrontMatter(string markdown, string key)
    {
        if (!markdown.StartsWith("---", StringComparison.Ordinal)) return null;
        foreach (var line in markdown.Split('\n').Skip(1))
        {
            if (line.Trim() == "---") break;
            var colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return line[(colon + 1)..].Trim();
        }
        return null;
    }
}
