using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Knowledge.Embeddings;
using InterviewAssistant.Knowledge.Evaluation;
using InterviewAssistant.Knowledge.Ingestion;
using InterviewAssistant.Knowledge.Packs;
using InterviewAssistant.Knowledge.Parsing;
using InterviewAssistant.Storage;
using Microsoft.Data.Sqlite;

namespace UnitTests;

/// <summary>Database with packs + conflicting notes for the retrieval evaluation.</summary>
public sealed class RetrievalEvalFixture : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-eval-" + Guid.NewGuid().ToString("N"));
    public SqliteKnowledgeRepository Repo { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        var db = Path.Combine(_dir, "sessions.db");
        await new SqliteSessionRepository(db).InitializeAsync();
        Repo = new SqliteKnowledgeRepository(db);
        await RetrievalBenchmark.PrepareAsync(Repo, new KnowledgeIndexer(Repo), default);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }
}

public class RetrievalEvaluationTests(RetrievalEvalFixture f) : IClassFixture<RetrievalEvalFixture>
{
    [Fact]
    public void Dataset_has_at_least_100_queries_covering_every_required_category()
    {
        var q = RetrievalEvaluationSet.Queries;
        Assert.True(q.Count >= 100, $"{q.Count} queries");
        Assert.Equal(q.Count, q.Select(x => x.Id).Distinct().Count());
        foreach (var cat in new[] { "english", "mandarin", "mixed", "ambiguous", "none", "conflicting", "engine" })
            Assert.Contains(q, x => x.Category == cat);
        Assert.All(q.Where(x => !x.ExpectNone), x => Assert.NotEmpty(x.Targets));
    }

    [Fact]
    public void Every_label_points_to_an_existing_pack_heading()
    {
        var headings = KnowledgePacks.Documents().ToDictionary(d => d.Name, d => MarkdownParser.Parse(d.Markdown, d.Name).Sections.Select(s => s.Heading).Distinct().ToList());
        foreach (var t in RetrievalEvaluationSet.Queries.SelectMany(q => q.Targets).Distinct())
        {
            Assert.True(headings.ContainsKey(t.Pack), $"unknown pack {t.Pack}");
            if (t.Heading is not null)
                Assert.True(headings[t.Pack].Any(h => h.Contains(t.Heading, StringComparison.OrdinalIgnoreCase)), $"{t.Pack} has no heading containing '{t.Heading}'");
        }
    }

    [Fact]
    public async Task Lexical_retrieval_meets_the_quality_floor()
    {
        var (s, results) = await RetrievalBenchmark.RunAsync(f.Repo, RetrievalMode.Lexical, null, "Lexical (FTS5 + ranking)");
        // Floors are set below the measured values in docs/KNOWLEDGE_RETRIEVAL_EVALUATION.md to catch regressions.
        Assert.True(s.HitRate >= 0.95, Describe(s, results));
        Assert.True(s.Mrr >= 0.90, Describe(s, results));
        Assert.True(s.NoResultAccuracy >= 0.85, Describe(s, results));
        // Known limitation (documented): near-verbatim unverified notes can outrank authoritative docs;
        // what must always hold is that the prompt then carries the "unverified source" caution.
        Assert.True(s.ConflictAuthoritativeFirst >= 0.5, Describe(s, results));
        Assert.Equal(1.0, s.ConflictCautionShown);
        Assert.True(s.ByCategory["mandarin"].HitRate >= 0.85, Describe(s, results));
        Assert.True(s.ByCategory["engine"].HitRate >= 0.8, Describe(s, results));
    }

    [Fact]
    public async Task Hybrid_with_local_hashing_embeddings_runs_and_reports_semantic_scores()
    {
        var (s, _) = await RetrievalBenchmark.RunAsync(f.Repo, RetrievalMode.Hybrid, new HashingEmbeddingProvider(), "Hybrid (FTS5 + hashing vectors)");
        Assert.True(s.HitRate >= 0.9, $"hit rate {s.HitRate:0.000}");
        Assert.Equal(RetrievalEvaluationSet.Queries.Count, s.Queries);
    }

    private static string Describe(EvalSummary s, IReadOnlyList<EvalQueryResult> results) =>
        RetrievalBenchmark.ToMarkdown([s], results.Where(r => !r.Hit).ToList());

    /// <summary>Writes the full report (opt-in: GDIA_EVAL_REPORT=1; output path in GDIA_EVAL_REPORT_PATH).</summary>
    [Fact]
    public async Task Write_retrieval_evaluation_report()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GDIA_EVAL_REPORT") == "1", "Set GDIA_EVAL_REPORT=1 to write the retrieval evaluation report.");
        var (lexical, lexResults) = await RetrievalBenchmark.RunAsync(f.Repo, RetrievalMode.Lexical, null, "Lexical (FTS5 + ranking)");
        var (lexical3, _) = await RetrievalBenchmark.RunAsync(f.Repo, RetrievalMode.Lexical, null, "Lexical (FTS5 + ranking)", k: 3);
        var (hybrid, _) = await RetrievalBenchmark.RunAsync(f.Repo, RetrievalMode.Hybrid, new HashingEmbeddingProvider(), "Hybrid (FTS5 + local hashing vectors)");
        var (semantic, _) = await RetrievalBenchmark.RunAsync(f.Repo, RetrievalMode.Semantic, new HashingEmbeddingProvider(), "Vectors only (local hashing)");
        var totals = await f.Repo.GetTotalsAsync();
        var env = $"Measured {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz} on the development PC · {Environment.ProcessorCount} logical CPUs · .NET {Environment.Version} · "
                  + $"{totals.Documents} documents / {totals.Chunks} chunks · Debug build, in-process, SQLite on local disk.";
        var md = RetrievalBenchmark.ToMarkdown([lexical, lexical3, hybrid, semantic], lexResults.Where(r => !r.Hit).ToList(), env);
        var path = Environment.GetEnvironmentVariable("GDIA_EVAL_REPORT_PATH") ?? Path.Combine(Path.GetTempPath(), "gdia-retrieval-eval.md");
        await File.WriteAllTextAsync(path, md);
    }
}
