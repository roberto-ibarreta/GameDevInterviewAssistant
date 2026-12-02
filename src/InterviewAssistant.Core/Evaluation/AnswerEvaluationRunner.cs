using System.Diagnostics;
using System.Text;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Evaluation;

public sealed record EvalRun(
    EvalCase Case,
    GenerationResult Result,
    AnswerTimings Timings,
    StructureReport Structure,
    string EnglishText,
    string MandarinText);

public sealed record BenchmarkSummary(
    string Provider,
    string Model,
    int Completed,
    int Failed,
    LatencySummary? Connect,
    LatencySummary? FirstToken,
    LatencySummary? FirstSentence,
    LatencySummary? FirstMandarin,
    LatencySummary? FirstPair,
    LatencySummary? Total,
    LatencySummary? Pinyin,
    bool IsMockProvider)
{
    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{Provider} ({Model}): {Completed} completed, {Failed} failed" + (IsMockProvider ? " — MOCK provider: measures the app pipeline only, not a real model" : ""));
        void Line(string name, LatencySummary? s) => sb.AppendLine($"  {name,-22} {(s is null ? "n/a" : s.ToString())}");
        Line("connect", Connect);
        Line("first token", FirstToken);
        Line("first sentence", FirstSentence);
        Line("first Mandarin sentence", FirstMandarin);
        Line("first aligned pair", FirstPair);
        Line("complete", Total);
        Line("pinyin (per answer)", Pinyin);
        return sb.ToString();
    }
}

/// <summary>
/// Runs evaluation / benchmark questions through the same pipeline live answers use (context builder,
/// composer, generation runner, stream parser, Pinyin). Questions are sent one at a time. Explicit user
/// action only: it sends the questions to the active (or given) provider.
/// </summary>
public sealed class AnswerEvaluationRunner(GenerationRunner runner, IPinyinService pinyin, ISettingsService settings, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<EvalRun> RunAsync(EvalCase c, CancellationToken ct, ProviderProfile? provider = null, AppSettings? overrideSettings = null)
    {
        var s = overrideSettings ?? settings.Current;
        var conversation = new ConversationState(settings: s.Conversation);
        var question = conversation.RegisterQuestion(c.Question, TimeSpan.FromSeconds(1), ScriptDetector.Detect(c.Question),
            DialogueAnalyzer.Analyze(c.Question).Type);

        var t0 = Stopwatch.GetTimestamp();
        var (context, stats) = ContextBuilder.Build(question, conversation, s);
        var contextMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        var t1 = Stopwatch.GetTimestamp();
        var prompt = PromptComposer.Compose(s.Prompt.UserTemplate, context);
        var composeMs = Stopwatch.GetElapsedTime(t1).TotalMilliseconds;

        var parser = new AnswerStreamParser();
        var aligned = new AlignedAnswer();
        var bilingual = s.Language.AnswerLanguage == AnswerLanguageMode.Both;
        double? firstSentence = null, firstMandarin = null, firstPair = null;
        double pinyinMs = 0;

        void Handle(IReadOnlyList<AnswerParseEvent> events, double elapsed)
        {
            foreach (var e in events.OfType<AnswerLineCompleted>())
            {
                var pair = aligned.Apply(e);
                if (e.Kind != AnswerPartKind.Answer) continue;
                firstSentence ??= elapsed;
                if (e.Lang == AnswerLang.Mandarin)
                {
                    firstMandarin ??= elapsed;
                    var p0 = Stopwatch.GetTimestamp();
                    pinyin.Convert(e.Text);
                    pinyinMs += Stopwatch.GetElapsedTime(p0).TotalMilliseconds;
                }
                if (!bilingual || pair is { English: not null, Mandarin: not null }) firstPair ??= elapsed;
            }
        }

        var request = new GenerationRequest(LlmTask.AnswerGeneration, prompt.SystemPrompt, [new LlmMessage(LlmRole.User, prompt.UserMessage)])
        {
            Attempts = provider is null ? null : [provider],
        };
        var result = await runner.RunAsync(s, request, p =>
        {
            switch (p)
            {
                case GenerationAttemptStarted:
                    parser = new AnswerStreamParser();
                    aligned = new AlignedAnswer();
                    break;
                case GenerationTextDelta d:
                    Handle(parser.Push(d.Text), d.ElapsedMs);
                    break;
            }
            return ValueTask.CompletedTask;
        }, ct).ConfigureAwait(false);
        if (result.Outcome == GenerationOutcome.Completed) Handle(parser.Complete(), result.TotalMs);

        var timings = new AnswerTimings
        {
            ContextAssemblyMs = contextMs,
            PromptCompositionMs = composeMs,
            ProviderConnectMs = result.ConnectMs,
            FirstTokenMs = result.FirstTokenMs,
            FirstSentenceMs = firstSentence,
            FirstMandarinMs = firstMandarin,
            FirstAlignedPairMs = firstPair,
            TotalMs = result.Outcome == GenerationOutcome.Completed ? result.TotalMs : null,
            PinyinMs = pinyinMs,
            InputTokens = result.Usage?.InputTokens,
            OutputTokens = result.Usage?.OutputTokens,
            EstimatedPromptTokens = TokenEstimator.Estimate(prompt.SystemPrompt) + TokenEstimator.Estimate(prompt.UserMessage),
            Provider = result.Profile?.Name ?? "",
            Model = result.Profile?.Model ?? "",
        };
        var structure = AnswerStructureEvaluator.Evaluate(c, aligned, parser.Stats, s.Language.AnswerLanguage, s.Language.ResponseLength, pinyin);
        _ = stats;
        return new EvalRun(c, result, timings, structure, aligned.JoinEnglish(), aligned.JoinMandarin());
    }

    /// <summary>Latency benchmark: runs <paramref name="cases"/> sequentially and summarizes P50 / P95 / max (measured).</summary>
    public async Task<(BenchmarkSummary Summary, IReadOnlyList<EvalRun> Runs)> BenchmarkAsync(IReadOnlyList<EvalCase> cases,
        IProgress<string>? progress, CancellationToken ct, ProviderProfile? provider = null)
    {
        var runs = new List<EvalRun>();
        for (var i = 0; i < cases.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Question {i + 1} of {cases.Count}…");
            runs.Add(await RunAsync(cases[i], ct, provider).ConfigureAwait(false));
        }
        LatencySummary? S(Func<AnswerTimings, double?> f) =>
            LatencySummary.From(runs.Where(r => r.Result.Outcome == GenerationOutcome.Completed).Select(r => f(r.Timings)).OfType<double>().Order().ToList());
        var profile = provider ?? settings.Current.ActiveProvider;
        var summary = new BenchmarkSummary(profile?.Name ?? "?", profile?.Model ?? "?",
            runs.Count(r => r.Result.Outcome == GenerationOutcome.Completed), runs.Count(r => r.Result.Outcome != GenerationOutcome.Completed),
            S(t => t.ProviderConnectMs), S(t => t.FirstTokenMs), S(t => t.FirstSentenceMs), S(t => t.FirstMandarinMs), S(t => t.FirstAlignedPairMs),
            S(t => t.TotalMs), S(t => t.PinyinMs), profile?.Kind == LlmProviderKind.Mock);
        return (summary, runs);
    }
}
