using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Prompting;

/// <summary>One Prompt Playground run. Null overrides fall back to the current settings.</summary>
public sealed record PlaygroundRequest(string Template, string SampleQuestion)
{
    public string AnswerId { get; init; } = PromptTester.PreviewAnswerId;
    public string? ProviderProfileId { get; init; }
    public string? ModelOverride { get; init; }
    /// <summary>"Unity", "Godot", "C#", "Multiplayer"… sets {{technical_domain}} / {{target_engine}}.</summary>
    public string? TechnicalDomain { get; init; }
    /// <summary>Replaces the verified experience for this test only (never saved).</summary>
    public string? CandidateExperience { get; init; }
    /// <summary>Earlier conversation, one turn per line: "Interviewer: …" / "Candidate: …".</summary>
    public string PreviousConversation { get; init; } = "";
    public AnswerLanguageMode? AnswerLanguage { get; init; }
    public BilingualOrder? DisplayOrder { get; init; }
    public ResponseStyle? Style { get; init; }
    public ResponseLength? Length { get; init; }
    public string? VariantLabel { get; init; }
}

/// <summary>
/// Prompt Playground: runs a sample question through a (possibly unsaved) template outside any
/// session, using the same context builder, composer, generation runner and parser as live answers.
/// Explicit user action only; nothing is recorded.
/// </summary>
public sealed class PromptTester(GenerationRunner runner, IPinyinService pinyin, ISettingsService settings)
{
    public const string PreviewAnswerId = "prompt-preview";

    /// <summary>Builds exactly the prompt a run would send (for "Show composed prompt").</summary>
    public (ComposedPrompt Prompt, ContextStats Stats, DetectedQuestion Question, AppSettings Settings) Compose(PlaygroundRequest r)
    {
        var s = settings.Current;
        s = s with
        {
            Language = s.Language with
            {
                AnswerLanguage = r.AnswerLanguage ?? s.Language.AnswerLanguage,
                DisplayOrder = r.DisplayOrder ?? s.Language.DisplayOrder,
                ResponseStyle = r.Style ?? s.Language.ResponseStyle,
                ResponseLength = r.Length ?? s.Language.ResponseLength,
            },
            Candidate = r.CandidateExperience is { } exp ? s.Candidate with { VerifiedExperience = exp } : s.Candidate,
        };

        // Previous conversation goes through the same conversation memory as a live session.
        var conversation = new ConversationState(settings: s.Conversation);
        var t = TimeSpan.Zero;
        var n = 0;
        foreach (var raw in (r.PreviousConversation ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = raw.StartsWith("Candidate:", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("Me:", StringComparison.OrdinalIgnoreCase);
            var text = raw.Contains(':') && raw.IndexOf(':') < 14 ? raw[(raw.IndexOf(':') + 1)..].Trim() : raw;
            if (text.Length == 0) continue;
            t += TimeSpan.FromSeconds(10);
            var update = new TranscriptUpdate($"pg{++n}", candidate ? AudioChannel.Candidate : AudioChannel.Interviewer, text, true, t, t + TimeSpan.FromSeconds(3),
                ScriptDetector.Detect(text), null, "playground");
            conversation.AddFinal(update);
            if (!candidate) conversation.TryRegisterQuestion(update);
        }
        var questionText = r.SampleQuestion.Trim();
        var question = conversation.RegisterQuestion(questionText, t + TimeSpan.FromSeconds(10), ScriptDetector.Detect(questionText),
            DialogueAnalyzer.Analyze(questionText, conversation.Questions.Count > 0, conversation.CandidateStatements().Count > 0).Type);

        var (context, stats) = ContextBuilder.Build(question, conversation, s);
        if (!string.IsNullOrWhiteSpace(r.TechnicalDomain))
        {
            var domain = r.TechnicalDomain.Trim();
            context = context with
            {
                TechnicalDomain = domain,
                TargetEngine = domain is "Unity" or "Godot" ? domain : context.TargetEngine,
            };
        }
        var prompt = PromptComposer.Compose(r.Template, context);
        stats = stats with { EstimatedPromptTokens = TokenEstimator.Estimate(prompt.SystemPrompt) + TokenEstimator.Estimate(prompt.UserMessage) };
        return (prompt, stats, question, s);
    }

    public IAsyncEnumerable<SessionEvent> RunAsync(string template, string sampleQuestion, CancellationToken ct) =>
        RunAsync(new PlaygroundRequest(template, sampleQuestion), ct);

    public async IAsyncEnumerable<SessionEvent> RunAsync(PlaygroundRequest r, [EnumeratorCancellation] CancellationToken ct)
    {
        var (prompt, stats, question, s) = Compose(r);
        var answerId = r.AnswerId;

        var profile = r.ProviderProfileId is { } pid ? s.Providers.FirstOrDefault(p => p.Id == pid) : s.ActiveProvider;
        if (profile is null)
        {
            yield return new AnswerFinishedEvent(answerId, AnswerOutcome.Failed, new LatencyMetrics(null, null, null, null), "No AI provider is configured.");
            yield break;
        }
        if (!string.IsNullOrWhiteSpace(r.ModelOverride)) profile = profile with { Model = r.ModelOverride.Trim() };

        yield return new StatusEvent("Playground", true,
            $"~{stats.EstimatedPromptTokens:N0} prompt tokens (estimate) · {stats.HistoryTurnsIncluded} history turn(s)" +
            (stats.Truncated.Count > 0 ? $" · trimmed: {string.Join(", ", stats.Truncated)}" : ""));

        // Run the shared pipeline on a worker and relay its events, so failures arrive as events.
        var events = Channel.CreateUnbounded<SessionEvent>();
        var worker = Task.Run(async () =>
        {
            var parser = new AnswerStreamParser();
            double? firstUseful = null;
            double pinyinMs = 0;
            void Relay(IReadOnlyList<AnswerParseEvent> parsed, double elapsed)
            {
                foreach (var e in parsed)
                {
                    var complete = e is AnswerLineCompleted;
                    PinyinResult? py = null;
                    if (complete && e.Kind == AnswerPartKind.Answer) firstUseful ??= elapsed;
                    if (complete && e.Lang == AnswerLang.Mandarin)
                    {
                        var p0 = Stopwatch.GetTimestamp();
                        py = pinyin.Convert(e.Text);
                        pinyinMs += Stopwatch.GetElapsedTime(p0).TotalMilliseconds;
                    }
                    events.Writer.TryWrite(new AnswerLineEvent(answerId, e.Kind, e.Lang, e.Index, e.Text, complete, py)
                    {
                        LanguageCorrected = e is AnswerLineCompleted { LanguageCorrected: true },
                    });
                }
            }

            try
            {
                var request = new GenerationRequest(LlmTask.AnswerGeneration, prompt.SystemPrompt, [new LlmMessage(LlmRole.User, prompt.UserMessage)])
                {
                    Attempts = [profile],
                };
                var result = await runner.RunAsync(s, request, p =>
                {
                    switch (p)
                    {
                        case GenerationAttemptStarted a:
                            parser = new AnswerStreamParser();
                            events.Writer.TryWrite(new AnswerStartedEvent(answerId, question, a.Profile.Name, a.Profile.Model, s.Language.AnswerLanguage, r.VariantLabel ?? "Prompt test"));
                            break;
                        case GenerationResponseStarted c:
                            events.Writer.TryWrite(new StatusEvent("Playground", true, $"Connected in {c.ConnectMs:F0} ms (measured)"));
                            break;
                        case GenerationTextDelta d:
                            Relay(parser.Push(d.Text), d.ElapsedMs);
                            break;
                    }
                    return ValueTask.CompletedTask;
                }, ct).ConfigureAwait(false);

                if (result.Outcome == GenerationOutcome.Completed) Relay(parser.Complete(), result.TotalMs);
                var outcome = result.Outcome switch
                {
                    GenerationOutcome.Completed => AnswerOutcome.Completed,
                    GenerationOutcome.Cancelled => AnswerOutcome.Cancelled,
                    _ => AnswerOutcome.Failed,
                };
                var error = result.ErrorKind is { } k ? $"{result.Error} {LlmProviderException.Advice(k)}" : result.Error;
                events.Writer.TryWrite(new AnswerFinishedEvent(answerId, outcome,
                    new LatencyMetrics(result.FirstTokenMs, firstUseful, outcome == AnswerOutcome.Completed ? result.TotalMs : null, pinyinMs),
                    outcome == AnswerOutcome.Completed ? null : error, result.Usage));
            }
            catch (Exception ex)
            {
                events.Writer.TryWrite(new AnswerFinishedEvent(answerId, AnswerOutcome.Failed, new LatencyMetrics(null, firstUseful, null, pinyinMs), ex.Message));
            }
            finally
            {
                events.Writer.TryComplete();
            }
        }, CancellationToken.None);

        await foreach (var e in events.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            yield return e;
        await worker.ConfigureAwait(false);
    }

    /// <summary>Sample questions covering the app's domains (Playground picker).</summary>
    public static readonly IReadOnlyList<(string Domain, string Question)> SampleQuestions =
    [
        ("Unity", "Walk me through the MonoBehaviour lifecycle and where you'd put physics code."),
        ("Unity", "When would you use a ScriptableObject instead of a MonoBehaviour?"),
        ("Unity", "How do Burst and the Job System speed things up, and what can't you do inside a job?"),
        ("Unity", "How would you track down GC spikes in a Unity mobile game?"),
        ("Unity", "What's the difference between URP and HDRP, and how do you pick?"),
        ("Godot", "How do signals work in Godot 4 with C#?"),
        ("Godot", "What's the difference between _Process and _PhysicsProcess?"),
        ("Godot", "How would you replicate player state with MultiplayerSynchronizer?"),
        ("Godot", "Why do Resources share state between instances and how do you avoid it?"),
        ("C#", "How does async/await differ from using threads?"),
        ("C#", "How do you make a cache thread-safe in C#?"),
        ("C#", "When would you use Span<T>?"),
        ("C#", "Explain dependency inversion with an example."),
        ("Multiplayer", "How would you implement client-side prediction and server reconciliation?"),
        ("Multiplayer", "How do you hide latency for other players' movement?"),
        ("Multiplayer", "How does lag compensation work for hit detection?"),
        ("Multiplayer", "Would you use TCP or UDP for a fast-paced shooter, and why?"),
        ("Multiplayer", "What's the difference between Mirror and FishNet?"),
        ("Debugging", "Players report desync after about 20 minutes of play. How would you debug it?"),
        ("Architecture", "How would you design the backend for matchmaking and dedicated servers?"),
        ("Behavioral", "Tell me about a time you disagreed with a teammate on a technical decision."),
        ("Behavioral", "Tell me about yourself."),
        ("Conversation", "Do you have any questions for us?"),
        ("Mandarin", "你在项目里是怎么做状态同步的？"),
        ("Mandarin", "说说帧同步和状态同步的区别"),
        ("Mixed", "在 Unity 里面，ScriptableObject 一般用来做什么？"),
        ("Mixed", "你会怎么用 RPC 做 Godot 的多人同步？"),
    ];
}
