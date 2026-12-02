using System.Diagnostics;
using System.Globalization;
using System.Text;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Knowledge.Embeddings;
using InterviewAssistant.Knowledge.Ingestion;
using InterviewAssistant.Knowledge.Packs;
using InterviewAssistant.Knowledge.Retrieval;

namespace InterviewAssistant.Knowledge.Evaluation;

public sealed record EvalQueryResult(
    EvalQuery Query,
    IReadOnlyList<string> Retrieved,
    int FirstRelevantRank,
    int RelevantRetrieved,
    int TargetsFound,
    double LatencyMs,
    int ContextTokens,
    bool AuthoritativeFirst,
    bool HasCaution)
{
    public bool Hit => Query.ExpectNone ? Retrieved.Count == 0 : FirstRelevantRank > 0;
    public double Precision => Query.ExpectNone ? (Retrieved.Count == 0 ? 1 : 0) : Retrieved.Count == 0 ? 0 : (double)RelevantRetrieved / Retrieved.Count;
    public double Recall => Query.Targets.Count == 0 ? 1 : (double)TargetsFound / Query.Targets.Count;
    public double ReciprocalRank => FirstRelevantRank > 0 ? 1.0 / FirstRelevantRank : 0;
}

public sealed record EvalSummary(
    string Label,
    int K,
    int Queries,
    double PrecisionAtK,
    double RecallAtK,
    double Mrr,
    double HitRate,
    double NoResultAccuracy,
    double ConflictAuthoritativeFirst,
    double ConflictCautionShown,
    double MeanLatencyMs,
    double P50LatencyMs,
    double P95LatencyMs,
    double MaxLatencyMs,
    double MeanContextTokens,
    IReadOnlyDictionary<string, (int Count, double HitRate, double Mrr)> ByCategory);

/// <summary>
/// Measures retrieval quality and latency on <see cref="RetrievalEvaluationSet"/>: precision@K (share of
/// returned chunks that are relevant), recall@K (share of labelled targets found), MRR, hit rate,
/// correct "nothing relevant" rate, authoritative-first rate on conflicting documents, latency and
/// context size. Every number comes from an actual run; nothing is estimated.
/// </summary>
public static class RetrievalBenchmark
{
    public const string NotesCollection = "eval-notes";

    /// <summary>Installs the packs and the conflicting notes into an (empty, isolated) repository.</summary>
    public static async Task PrepareAsync(IKnowledgeRepository repository, KnowledgeIndexer indexer, CancellationToken ct)
    {
        await KnowledgePacks.InstallAsync(repository, indexer, new ImportOptions(), ct).ConfigureAwait(false);
        await repository.UpsertCollectionAsync(new KnowledgeCollection
        {
            Id = NotesCollection, Name = "Evaluation notes (unverified)", Owner = KnowledgeOwner.StudyNotes, DefaultTrust = TrustLevel.Unverified, CreatedUtc = DateTimeOffset.UtcNow,
        }, ct).ConfigureAwait(false);
        var notes = (await repository.ListCollectionsAsync(ct).ConfigureAwait(false)).First(c => c.Id == NotesCollection);
        foreach (var (name, md) in RetrievalEvaluationSet.ConflictingNotes)
            await indexer.ImportPackDocumentAsync(notes, name, md.Replace("\r\n", "\n"), new ImportOptions { Trust = TrustLevel.Unverified }, ct).ConfigureAwait(false);
    }

    public static async Task<(EvalSummary Summary, IReadOnlyList<EvalQueryResult> Results)> RunAsync(
        IKnowledgeRepository repository, RetrievalMode mode, IEmbeddingProvider? embeddings, string label, int k = 5, CancellationToken ct = default)
    {
        var retriever = new KnowledgeRetriever(repository, embeddingProvider: () => embeddings);
        var collections = (await repository.ListCollectionsAsync(ct).ConfigureAwait(false)).Where(c => c.Enabled).Select(c => c.Id).ToList();
        if (embeddings is not null) await new EmbeddingIndexer(repository).EmbedPendingAsync(embeddings, collections, null, ct).ConfigureAwait(false);
        var documents = new Dictionary<string, KnowledgeDocument>();

        RetrievalQuery Query(EvalQuery q) => new()
        {
            Question = q.Query, CollectionIds = collections, Mode = mode, MaxResults = k, Engine = q.Engine,
        };

        // Warm-up pass (JIT, SQLite page cache, embedding cache) so latencies describe steady state.
        foreach (var q in RetrievalEvaluationSet.Queries.Take(10)) await retriever.RetrieveAsync(Query(q), ct).ConfigureAwait(false);

        var results = new List<EvalQueryResult>();
        foreach (var q in RetrievalEvaluationSet.Queries)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            var r = await retriever.RetrieveAsync(Query(q), ct).ConfigureAwait(false);
            var ms = sw.Elapsed.TotalMilliseconds;
            var labels = new List<string>();
            var relevantRanks = new List<int>();
            var found = new HashSet<EvalTarget>();
            for (var i = 0; i < r.Chunks.Count; i++)
            {
                var c = r.Chunks[i];
                var pack = c.Document.SourcePath.StartsWith("pack:", StringComparison.Ordinal) ? c.Document.SourcePath[5..] : c.Document.SourcePath;
                labels.Add($"{pack} › {c.Chunk.Heading}");
                var matched = q.Targets.Where(t => t.Pack == pack && (t.Heading is null || c.Chunk.Heading.Contains(t.Heading, StringComparison.OrdinalIgnoreCase))).ToList();
                if (matched.Count > 0) relevantRanks.Add(i + 1);
                foreach (var t in matched) found.Add(t);
            }
            var authoritativeFirst = r.Chunks.Count > 0 && r.Chunks[0].Document.Trust == TrustLevel.AuthoritativeDocumentation;
            var hasCaution = KnowledgeContextBuilder.FromResult(r, new KnowledgeRequest { Question = q.Query }).Cautions.Count > 0;
            results.Add(new EvalQueryResult(q, labels, relevantRanks.Count > 0 ? relevantRanks.Min() : 0, relevantRanks.Count, found.Count, ms, r.ContextTokens, authoritativeFirst, hasCaution));
        }
        return (Summarize(label, k, results), results);
    }

    public static EvalSummary Summarize(string label, int k, IReadOnlyList<EvalQueryResult> results)
    {
        var answerable = results.Where(r => !r.Query.ExpectNone).ToList();
        var none = results.Where(r => r.Query.ExpectNone).ToList();
        var conflicting = results.Where(r => r.Query.Category == "conflicting").ToList();
        var latencies = results.Select(r => r.LatencyMs).Order().ToList();
        double Pct(double p) => latencies[Math.Clamp((int)Math.Ceiling(p * latencies.Count) - 1, 0, latencies.Count - 1)];
        var byCategory = results.GroupBy(r => r.Query.Category).ToDictionary(g => g.Key, g => (g.Count(), g.Average(r => r.Hit ? 1.0 : 0), g.Average(r => r.Query.ExpectNone ? (r.Hit ? 1.0 : 0) : r.ReciprocalRank)));
        return new EvalSummary(
            label, k, results.Count,
            answerable.Average(r => r.Precision),
            answerable.Average(r => r.Recall),
            answerable.Average(r => r.ReciprocalRank),
            answerable.Average(r => r.Hit ? 1.0 : 0),
            none.Count == 0 ? 1 : none.Average(r => r.Hit ? 1.0 : 0),
            conflicting.Count == 0 ? 1 : conflicting.Average(r => r.AuthoritativeFirst ? 1.0 : 0),
            conflicting.Count == 0 ? 1 : conflicting.Average(r => r.HasCaution ? 1.0 : 0),
            latencies.Average(), Pct(0.5), Pct(0.95), latencies[^1],
            answerable.Average(r => r.ContextTokens),
            byCategory);
    }

    public static string ToMarkdown(IReadOnlyList<EvalSummary> summaries, IReadOnlyList<EvalQueryResult>? misses = null, string? environment = null)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        if (environment is not null) sb.AppendLine(environment).AppendLine();
        sb.AppendLine("| Configuration | Queries | P@K | R@K | MRR | Hit rate | No-result accuracy | Conflicts: authoritative first | Conflicts: caution in prompt | Mean ms | P50 ms | P95 ms | Max ms | Mean context tokens |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var s in summaries)
            sb.AppendLine(string.Format(inv, "| {0} (K={1}) | {2} | {3:0.000} | {4:0.000} | {5:0.000} | {6:0.000} | {7:0.000} | {8:0.000} | {9:0.000} | {10:0.00} | {11:0.00} | {12:0.00} | {13:0.00} | {14:0} |",
                s.Label, s.K, s.Queries, s.PrecisionAtK, s.RecallAtK, s.Mrr, s.HitRate, s.NoResultAccuracy, s.ConflictAuthoritativeFirst, s.ConflictCautionShown,
                s.MeanLatencyMs, s.P50LatencyMs, s.P95LatencyMs, s.MaxLatencyMs, s.MeanContextTokens));
        sb.AppendLine();
        sb.AppendLine("| Configuration | Category | Queries | Hit rate | MRR (no-result: accuracy) |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var s in summaries)
            foreach (var (cat, v) in s.ByCategory.OrderBy(x => x.Key))
                sb.AppendLine(string.Format(inv, "| {0} | {1} | {2} | {3:0.000} | {4:0.000} |", s.Label, cat, v.Count, v.HitRate, v.Mrr));
        if (misses is { Count: > 0 })
        {
            sb.AppendLine().AppendLine("Queries without a correct result in the top K (first configuration):").AppendLine();
            foreach (var m in misses)
                sb.AppendLine($"- `{m.Query.Id}` {m.Query.Query} → {(m.Retrieved.Count == 0 ? "(nothing returned)" : string.Join("; ", m.Retrieved.Take(3)))}");
        }
        return sb.ToString();
    }
}
