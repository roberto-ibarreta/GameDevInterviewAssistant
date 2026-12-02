using InterviewAssistant.AI;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Evaluation;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;

namespace UnitTests;

public class AnswerQualityEvaluationTests
{
    private static readonly PinyinService Pinyin = new();

    [Fact]
    public void Corpus_has_at_least_80_unique_cases_covering_every_domain()
    {
        var cases = EvaluationCorpus.Cases;
        Assert.True(cases.Count >= 80, $"{cases.Count} cases");
        Assert.Equal(cases.Count, cases.Select(c => c.Id).Distinct().Count());
        Assert.All(Enum.GetValues<EvalDomain>(), d => Assert.True(cases.Count(c => c.Domain == d) >= 5, $"{d}: {cases.Count(c => c.Domain == d)}"));
        Assert.All(cases, c => Assert.NotEmpty(c.ExpectAny));
    }

    private static (AlignedAnswer Answer, AnswerParseStats Stats) Parse(string text)
    {
        var p = new AnswerStreamParser();
        var a = new AlignedAnswer();
        foreach (var e in p.Push(text).Concat(p.Complete()).OfType<AnswerLineCompleted>()) a.Apply(e);
        return (a, p.Stats);
    }

    [Fact]
    public void Evaluator_flags_filler_unsupported_claims_unpaired_sentences_and_wrong_languages()
    {
        var c = EvaluationCorpus.Cases.First(x => x.Id == "m01");
        var (good, goodStats) = Parse("A|ZH|1: 我会先在客户端预测输入。\nA|EN|1: I'd predict input on the client and reconcile with the server snapshot.\nA|ZH|2: 服务器确认以后再重放没确认的输入。\nA|EN|2: When the server confirms, I replay the inputs it hasn't processed yet so movement stays responsive.\n");
        var ok = AnswerStructureEvaluator.Evaluate(c, good, goodStats, AnswerLanguageMode.Both, ResponseLength.Natural, Pinyin);
        Assert.True(ok.Passed, string.Join("; ", ok.Checks.Where(x => !x.Passed).Select(x => x.Name + ": " + x.Detail)));
        Assert.True(ok.MentionsExpectedConcept);

        var (bad, badStats) = Parse("Great question!\nA|EN|1: Great question! At my last company I shipped three multiplayer games with prediction.\nA|ZH|2: 第二句。\n");
        var report = AnswerStructureEvaluator.Evaluate(c, bad, badStats, AnswerLanguageMode.Both, ResponseLength.Natural, Pinyin);
        Assert.False(report.Passed);
        Assert.Contains(report.Checks, x => x.Name == "no filler" && !x.Passed);
        Assert.Contains(report.Checks, x => x.Name == "no unsupported claims" && !x.Passed);
        Assert.Contains(report.Checks, x => x.Name == "alignment" && !x.Passed);
        Assert.Contains(report.Checks, x => x.Name == "protocol" && !x.Passed);

        var (english, enStats) = Parse("A|EN|1: Server reconciliation replays unacknowledged inputs after each authoritative snapshot arrives from the server.\n");
        var zhOnly = AnswerStructureEvaluator.Evaluate(c, english, enStats, AnswerLanguageMode.MandarinOnly, ResponseLength.Natural, Pinyin);
        Assert.Contains(zhOnly.Checks, x => x.Name == "languages" && !x.Passed);
    }

    /// <summary>
    /// Deterministic structural run of the whole corpus through the real pipeline (context builder, composer,
    /// generation runner, parser, Pinyin) with the offline mock provider, in every language mode. This proves
    /// the pipeline and the evaluator — not model quality, which needs a real provider and human review.
    /// </summary>
    [Theory]
    [InlineData(AnswerLanguageMode.Both, BilingualOrder.MandarinFirst)]
    [InlineData(AnswerLanguageMode.Both, BilingualOrder.EnglishFirst)]
    [InlineData(AnswerLanguageMode.EnglishOnly, BilingualOrder.MandarinFirst)]
    [InlineData(AnswerLanguageMode.MandarinOnly, BilingualOrder.MandarinFirst)]
    public async Task Whole_corpus_passes_structural_checks_through_the_live_pipeline_with_the_mock_provider(AnswerLanguageMode mode, BilingualOrder order)
    {
        var settings = new InMemorySettingsService(new AppSettings
        {
            Language = new LanguageSettings { AnswerLanguage = mode, DisplayOrder = order },
        }.Normalize());
        var runner = new AnswerEvaluationRunner(
            new GenerationRunner(new LlmProviderFactory(new MockLlmOptions { ChunkDelay = TimeSpan.Zero, FirstTokenDelay = TimeSpan.Zero, ChunkSize = 7 }),
                new ProviderRouter(TimeProvider.System), TimeProvider.System),
            Pinyin, settings);

        var (summary, runs) = await runner.BenchmarkAsync(EvaluationCorpus.Cases, null, CancellationToken.None);
        Assert.Equal(EvaluationCorpus.Cases.Count, summary.Completed);
        Assert.True(summary.IsMockProvider);
        Assert.NotNull(summary.FirstSentence);
        if (mode != AnswerLanguageMode.EnglishOnly) Assert.NotNull(summary.FirstMandarin);
        var failures = runs.Where(r => !r.Structure.Passed)
            .Select(r => $"{r.Case.Id}: {string.Join("; ", r.Structure.Checks.Where(c => !c.Passed).Select(c => c.Name + " " + c.Detail))}").ToList();
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        // Order is respected: in Mandarin-first bilingual mode the first spoken line is Mandarin.
        if (mode == AnswerLanguageMode.Both)
            Assert.All(runs, r => Assert.True(order == BilingualOrder.MandarinFirst ? r.Timings.FirstMandarinMs <= r.Timings.FirstSentenceMs + 0.001 : true));
    }
}
