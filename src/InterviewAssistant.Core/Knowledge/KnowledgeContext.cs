using System.Text;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Knowledge;

/// <summary>One knowledge source used for an answer (shown in the source panel and stored with the suggestion).</summary>
public sealed record KnowledgeSource(
    string Citation,
    long ChunkId,
    string DocumentId,
    string Title,
    string Collection,
    string Heading,
    string Location,
    double Score,
    TrustLevel Trust,
    string? Version,
    string? SourceUrl,
    string Excerpt,
    IReadOnlyList<string> Reasons)
{
    public string TrustLabel => KnowledgeContextBuilder.TrustLabel(Trust);
}

/// <summary>What the answer prompt receives from the knowledge base, plus everything needed to inspect it.</summary>
public sealed record KnowledgeContext(
    IReadOnlyList<KnowledgeSnippet> Snippets,
    IReadOnlyList<KnowledgeSource> Sources,
    RetrievalTimings Timings,
    int ContextTokens,
    string? Limitation,
    IReadOnlyList<string> Cautions)
{
    public static KnowledgeContext None(string? limitation, RetrievalTimings? t = null) =>
        new([], [], t ?? new RetrievalTimings(0, 0, 0, 0, 0, 0, 0), 0, limitation, []);
}

public sealed record KnowledgeRequest
{
    public required string Question { get; init; }
    public string ConversationContext { get; init; } = "";
    public string Role { get; init; } = "";
    public string? Engine { get; init; }
    public string? EngineVersion { get; init; }
    public string? Framework { get; init; }
    /// <summary>Collections to search; null = every enabled collection (or the job's associated ones).</summary>
    public IReadOnlyCollection<string>? CollectionIds { get; init; }
    public string? ActiveProfileId { get; init; }
}

public interface IKnowledgeContextBuilder
{
    Task<KnowledgeContext> BuildAsync(KnowledgeRequest request, KnowledgeSettings settings, CancellationToken ct);
}

/// <summary>
/// Turns retrieval results into labelled prompt snippets: each one carries a citation id (K1…), its trust
/// category, version and document title, and the whole block is fenced as untrusted reference data by the
/// composer. Adds cautions for version mismatches and for results that mix engines / frameworks.
/// Retrieved documents are technical reference only; candidate facts come from the verified profile.
/// </summary>
public sealed class KnowledgeContextBuilder(IKnowledgeRetriever retriever, Func<CancellationToken, Task<IReadOnlyCollection<string>>> enabledCollections) : IKnowledgeContextBuilder
{
    public static string TrustLabel(TrustLevel t) => t switch
    {
        TrustLevel.VerifiedCandidateFact => "verified candidate fact",
        TrustLevel.AuthoritativeDocumentation => "authoritative documentation summary",
        TrustLevel.UserNotes => "user's own notes",
        TrustLevel.Unverified => "unverified imported document",
        TrustLevel.AiGenerated => "AI-generated text (not verified)",
        _ => "unknown",
    };

    public async Task<KnowledgeContext> BuildAsync(KnowledgeRequest request, KnowledgeSettings settings, CancellationToken ct)
    {
        if (!settings.Enabled) return KnowledgeContext.None("The knowledge base is turned off.");
        var collections = request.CollectionIds ?? await enabledCollections(ct).ConfigureAwait(false);
        var result = await retriever.RetrieveAsync(new RetrievalQuery
        {
            Question = request.Question,
            ConversationContext = request.ConversationContext,
            Role = request.Role,
            Engine = request.Engine,
            EngineVersion = request.EngineVersion,
            Framework = request.Framework,
            CollectionIds = collections,
            CandidateCount = settings.CandidateCount,
            MaxResults = settings.MaxChunks,
            TokenBudget = settings.TokenBudget,
            MinRelevance = settings.MinRelevance,
            Mode = settings.Mode,
            ActiveProfileId = request.ActiveProfileId,
        }, ct).ConfigureAwait(false);
        return FromResult(result, request);
    }

    public static KnowledgeContext FromResult(RetrievalResult result, KnowledgeRequest request)
    {
        var cautions = new List<string>();
        var snippets = new List<KnowledgeSnippet>();
        var sources = new List<KnowledgeSource>();
        foreach (var c in result.Chunks)
        {
            var d = c.Document;
            var label = new StringBuilder($"{c.Citation} | {d.Title}");
            if (c.Chunk.Heading.Length > 0) label.Append($" › {c.Chunk.Heading}");
            if (!string.IsNullOrWhiteSpace(d.Version)) label.Append($" | version: {d.Version}");
            label.Append($" | {TrustLabel(d.Trust)}");
            snippets.Add(new KnowledgeSnippet(label.ToString(), c.Chunk.Text));
            sources.Add(new KnowledgeSource(c.Citation, c.Chunk.Id, d.Id, d.Title, c.CollectionName, c.Chunk.Heading, c.Chunk.Location, c.Score, d.Trust,
                d.Version, d.SourceUrl, Excerpt(c.Chunk.Text), c.Reasons));
            if (c.Reasons.Any(r => r.StartsWith("version", StringComparison.Ordinal)))
                cautions.Add($"{c.Citation} is for {d.Version}, which differs from the target version {request.EngineVersion}.");
        }
        var engines = result.Chunks.Select(c => c.Document.Engine).Where(e => !string.IsNullOrEmpty(e)).Distinct().ToList();
        var frameworks = result.Chunks.Select(c => c.Document.Framework).Where(f => !string.IsNullOrEmpty(f)).Distinct().ToList();
        if (engines.Count > 1) cautions.Add($"The references cover different engines ({string.Join(", ", engines)}); do not mix their APIs.");
        if (frameworks.Count > 1) cautions.Add($"The references cover different frameworks ({string.Join(", ", frameworks)}); their APIs differ.");
        if (result.Chunks.Any(c => c.Document.Trust >= TrustLevel.Unverified))
            cautions.Add("Some references are unverified imports; prefer authoritative sources when they disagree.");
        return new KnowledgeContext(snippets, sources, result.Timings, result.ContextTokens, result.Limitation, cautions);
    }

    private static string Excerpt(string text) => text.Length <= 280 ? text : text[..280] + "…";
}
