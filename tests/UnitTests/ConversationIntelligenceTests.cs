using System.Runtime.CompilerServices;
using InterviewAssistant.AI;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;
using InterviewAssistant.Transcription;
using Microsoft.Extensions.Logging.Abstractions;

namespace UnitTests;

public class DialogueAnalyzerTests
{
    [Theory]
    [InlineData("How would you implement client-side prediction?", DialogueType.TechnicalQuestion, DialogueConfidence.High)]
    [InlineData("Walk me through how you'd structure a save system", DialogueType.ExplanationRequest, DialogueConfidence.High)]
    [InlineData("I'd love to hear your approach to networking in Godot.", DialogueType.TechnicalQuestion, DialogueConfidence.Medium)]
    [InlineData("Tell me about yourself.", DialogueType.Introduction, DialogueConfidence.High)]
    [InlineData("Do you have any questions for us?", DialogueType.Closing, DialogueConfidence.High)]
    [InlineData("What's the difference between Mirror and FishNet?", DialogueType.Comparison, DialogueConfidence.High)]
    [InlineData("Can you give me an example of when you'd use a ScriptableObject?", DialogueType.ExampleRequest, DialogueConfidence.High)]
    [InlineData("Have you ever shipped a game with dedicated servers?", DialogueType.ExperienceQuestion, DialogueConfidence.High)]
    [InlineData("Tell me about a time you disagreed with a teammate.", DialogueType.Behavioral, DialogueConfidence.High)]
    [InlineData("How would you debug a memory leak in a Unity build?", DialogueType.Debugging, DialogueConfidence.High)]
    [InlineData("How would you design the backend for a battle royale?", DialogueType.ArchitectureDesign, DialogueConfidence.High)]
    [InlineData("说说帧同步和状态同步的区别", DialogueType.Comparison, DialogueConfidence.High)]
    [InlineData("说说你对帧同步的理解", DialogueType.ExplanationRequest, DialogueConfidence.High)]
    [InlineData("你有什么问题想问我们吗？", DialogueType.Closing, DialogueConfidence.High)]
    [InlineData("先做个自我介绍吧", DialogueType.Introduction, DialogueConfidence.High)]
    [InlineData("在 Godot 里面 signal 是怎么用的？", DialogueType.ExplanationRequest, DialogueConfidence.High)]
    public void Recognises_dialogue_situations(string text, DialogueType expected, DialogueConfidence confidence)
    {
        var s = DialogueAnalyzer.Analyze(text);
        Assert.True(s.InvitesResponse, s.Reason);
        Assert.Equal(expected, s.Type);
        Assert.Equal(confidence, s.Confidence);
    }

    [Theory]
    [InlineData("Okay.")]
    [InlineData("Great, makes sense.")]
    [InlineData("Thanks.")]
    [InlineData("好的")]
    [InlineData("明白了。")]
    [InlineData("Let me pull up my notes.")]
    public void Minor_statements_never_trigger_a_suggestion(string text) =>
        Assert.False(DialogueAnalyzer.Analyze(text).InvitesResponse);

    [Fact]
    public void Clarification_request_needs_a_preceding_candidate_turn_or_question_form()
    {
        Assert.Equal(DialogueType.ClarificationRequest, DialogueAnalyzer.Analyze("What do you mean by authoritative?", candidateSpokeRecently: true).Type);
        Assert.Equal(DialogueType.ClarificationRequest, DialogueAnalyzer.Analyze("Can you elaborate on the rollback part", candidateSpokeRecently: true).Type);
    }

    [Fact]
    public void Ambiguous_remarks_are_low_confidence_and_not_answered_by_default()
    {
        var s = DialogueAnalyzer.Analyze("So you've used Photon on your last project.");
        Assert.False(s.InvitesResponse);
        Assert.Equal(DialogueConfidence.Low, s.Confidence);
    }

    [Fact]
    public void Concepts_engines_and_frameworks_are_detected_without_false_matches()
    {
        Assert.Contains("client-side prediction", TechConcepts.Find("How does 客户端预测 work with reconciliation?"));
        Assert.Contains("server reconciliation", TechConcepts.Find("How does 客户端预测 work with reconciliation?"));
        Assert.DoesNotContain("thread safety", TechConcepts.Find("The block is placed in the scene"));
        Assert.DoesNotContain("Job System", TechConcepts.Find("In my previous jobs I used Unity"));
        Assert.Equal("Godot", TechConcepts.DetectEngine("How do signals work in Godot 4?"));
        Assert.Null(TechConcepts.DetectEngine("Compare Unity and Godot"));
        Assert.Equal("FishNet", TechConcepts.DetectNetworkingFramework("Would you pick FishNet here?"));
    }
}

public class ConversationMemoryTests
{
    private static TranscriptUpdate F(string id, AudioChannel ch, string text, double start) =>
        new(id, ch, text, true, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(start + 2), ScriptDetector.Detect(text), 0.9, "t");

    [Fact]
    public void Two_hour_interview_keeps_memory_and_summary_bounded()
    {
        var state = new ConversationState();
        var t = 0.0;
        for (var i = 0; i < 1500; i++) // ~2 hours of turns at one every ~5 s
        {
            t += 5;
            var interviewer = i % 2 == 0;
            var text = interviewer
                ? $"Question {i}: how would you handle lag compensation and interpolation for {i} players?"
                : $"I would rewind the server state for hit detection and interpolate remote entities, iteration {i}.";
            state.AddFinal(F($"u{i}", interviewer ? AudioChannel.Interviewer : AudioChannel.Candidate, text, t));
            if (interviewer)
            {
                var q = state.TryRegisterQuestion(F($"u{i}", AudioChannel.Interviewer, text, t));
                if (q is not null) state.RecordSuggestion(q.Id, $"Suggestion for {q.Id}: rewind and replay.");
            }
        }
        var f = state.Footprint;
        Assert.True(f.Turns <= 40);
        Assert.True(f.Questions <= ConversationState.MaxQuestions);
        Assert.True(f.Suggestions <= ConversationState.MaxSuggestionSummaries);
        Assert.True(f.Concepts <= ConversationState.MaxConcepts);
        Assert.True(f.SummaryLines <= ConversationState.MaxOlderSummaryLines);
        var summary = state.BuildSessionSummary();
        Assert.True(summary.Length <= ConversationState.MaxSummaryChars + ConversationState.MaxOlderSummaryChars + 200, $"summary {summary.Length} chars");
        Assert.Contains("Questions asked so far (750)", summary);
        Assert.Contains("Earlier conversation (condensed)", summary);
    }

    [Fact]
    public void The_same_utterance_is_never_answered_twice()
    {
        var state = new ConversationState();
        var u = F("same-id", AudioChannel.Interviewer, "How do you use ScriptableObjects?", 10);
        Assert.NotNull(state.TryRegisterQuestion(u));
        Assert.Null(state.TryRegisterQuestion(u with { End = TimeSpan.FromSeconds(13) }));
    }

    [Fact]
    public void Suggestions_never_become_candidate_statements()
    {
        var state = new ConversationState();
        var q = state.TryRegisterQuestion(F("1", AudioChannel.Interviewer, "Have you used Netcode for GameObjects?", 1))!;
        state.RecordSuggestion(q.Id, "I shipped three NGO titles at a large studio.");   // what the AI suggested
        state.AddFinal(F("2", AudioChannel.Candidate, "Yes, I used it for a small co-op prototype last year with four players.", 5));
        var said = state.CandidateStatements();
        Assert.Single(said);
        Assert.DoesNotContain("shipped three", said[0]);
        Assert.Contains("I shipped three NGO titles", state.PreviousSuggestions().Single());
    }

    [Fact]
    public void Unresolved_topics_are_tracked_until_answered_or_replied()
    {
        var state = new ConversationState();
        state.TryRegisterQuestion(F("1", AudioChannel.Interviewer, "How does the Burst compiler speed up jobs?", 1));
        state.TryRegisterQuestion(F("2", AudioChannel.Interviewer, "What about Addressables memory management?", 20));
        Assert.Equal(2, state.UnresolvedTopics().Count);
        state.AddFinal(F("3", AudioChannel.Candidate, "Addressables load assets by key and you release handles to free the memory again.", 25));
        Assert.Single(state.UnresolvedTopics());
        Assert.Contains("Burst", state.UnresolvedTopics()[0]);
    }
}

public class ContextBudgetTests
{
    [Fact]
    public void Context_respects_the_budget_prefers_recent_turns_and_reports_truncation()
    {
        var settings = new AppSettings
        {
            Conversation = new ConversationSettings { ContextBudgetTokens = 1200 },
            Prompt = new PromptSettings { JobDescription = string.Join(' ', Enumerable.Repeat("Build multiplayer systems in Unity.", 400)) },
        }.Normalize();
        var state = new ConversationState(maxTurns: 200);
        for (var i = 0; i < 150; i++)
            state.AddFinal(new TranscriptUpdate($"u{i}", i % 2 == 0 ? AudioChannel.Interviewer : AudioChannel.Candidate,
                $"Turn {i}: a fairly long sentence about netcode tick rates, snapshots and interpolation buffers.", true,
                TimeSpan.FromSeconds(i * 5), TimeSpan.FromSeconds(i * 5 + 2), DetectedLanguage.English, 0.9, "t"));
        var q = state.RegisterQuestion("How would you pick a tick rate?", TimeSpan.FromSeconds(800));

        var (ctx, stats) = ContextBuilder.Build(q, state, settings);
        Assert.True(stats.EstimatedVariableTokens <= 1200 * 1.05, $"{stats.EstimatedVariableTokens} tokens");
        Assert.True(stats.HistoryTurnsIncluded < stats.HistoryTurnsAvailable);
        Assert.EndsWith("Turn 149: a fairly long sentence about netcode tick rates, snapshots and interpolation buffers.", ctx.History[^1].Text);
        Assert.Contains("job description", stats.Truncated);
        Assert.True(TokenEstimator.Estimate(ctx.JobDescription) <= 1200 * 0.12 + 2);
    }

    [Fact]
    public void Composed_prompt_labels_facts_statements_and_suggestions_distinctly()
    {
        var state = new ConversationState();
        var q1 = state.RegisterQuestion("Have you worked with FishNet?", TimeSpan.FromSeconds(1), dialogue: DialogueType.ExperienceQuestion);
        state.RecordSuggestion(q1.Id, "Mention the FishNet prototype.");
        state.AddFinal(new TranscriptUpdate("c1", AudioChannel.Candidate, "Only in a weekend prototype, mostly the client prediction part.", true,
            TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6), DetectedLanguage.English, 0.9, "t"));
        var q2 = state.RegisterQuestion("Can you elaborate on that prototype?", TimeSpan.FromSeconds(10), dialogue: DialogueType.ClarificationRequest);
        var settings = new AppSettings().Normalize();
        var (ctx, _) = ContextBuilder.Build(q2, state, settings);
        var p = PromptComposer.Compose(settings.Prompt.UserTemplate, ctx);

        Assert.Contains("never verified facts", p.SystemPrompt);
        Assert.Contains("What the candidate actually said recently", p.UserMessage);
        Assert.Contains("weekend prototype", p.UserMessage);
        Assert.Contains("AI suggestions already shown earlier in this session (not verified facts", p.UserMessage);
        Assert.Contains("clarify or expand what they just said", p.UserMessage);
    }
}

public class ConversationCoordinatorTests
{
    private static readonly PinyinService Pinyin = new();

    private static MockTranscriptionOptions Script(params ScriptedUtterance[] u) => new() { Script = u, PartialInterval = TimeSpan.Zero, GapScale = 0 };
    private static ScriptedUtterance I(string text) => new(AudioChannel.Interviewer, text, TimeSpan.FromSeconds(1));

    /// <summary>Mock-like provider that answers the YES/NO classifier and streams a protocol answer otherwise.</summary>
    private sealed class ClassifierAwareFactory(string classifierReply) : ILlmProviderFactory
    {
        public int ClassificationCalls;
        public List<string> UserMessages { get; } = [];
        public bool IsSupported(LlmProviderKind kind) => true;
        public ILlmProvider Create(ProviderProfile profile) => new P(this, classifierReply);

        private sealed class P(ClassifierAwareFactory f, string reply) : ILlmProvider
        {
            public string Name => "Scripted";
            public LlmProviderKind Kind => LlmProviderKind.Mock;
            public Task<ProviderHealth> TestConnectionAsync(CancellationToken ct) => Task.FromResult(new ProviderHealth(true, "", null));
            public async IAsyncEnumerable<LlmStreamItem> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct)
            {
                await Task.Yield();
                if (request.SystemPrompt.Contains("You classify one remark"))
                {
                    Interlocked.Increment(ref f.ClassificationCalls);
                    yield return new LlmTextDelta(reply);
                    yield break;
                }
                lock (f.UserMessages) f.UserMessages.Add(request.Messages[^1].Content);
                yield return new LlmTextDelta("A|EN|1: Here is a suggestion.\nA|ZH|1: 这是一个建议。\n");
            }
        }
    }

    private static (InterviewSessionCoordinator C, InMemorySettingsService S) Create(MockTranscriptionOptions tx, ILlmProviderFactory llm, Func<AppSettings, AppSettings>? configure = null)
    {
        var s = new InMemorySettingsService((configure ?? (x => x))(new AppSettings().Normalize()));
        var c = new InterviewSessionCoordinator(s, new IdleAudioStreamSource(), new TranscriptionProviderFactory(tx), llm, Pinyin,
            new InMemorySessionRepository(), TimeProvider.System, NullLogger<InterviewSessionCoordinator>.Instance);
        return (c, s);
    }

    private static SessionStartOptions Options() => new("t", SessionKind.Practice, true, true, false);

    [Fact(Timeout = 20000)]
    public async Task Trailing_fragment_within_the_answer_delay_is_merged_into_one_answer()
    {
        var llm = new ClassifierAwareFactory("NO");
        var (c, _) = Create(Script(I("How would you sync player movement?"), I("assuming sixty players on one server.")), llm,
            s => s with { Conversation = s.Conversation with { AnswerDelayMs = 1500 } });
        var session = await c.StartAsync(Options());
        var events = await EventCollector.CollectUntilAsync(session.Events, e => e.OfType<AnswerFinishedEvent>().Any(a => a.Outcome == AnswerOutcome.Completed));
        await c.StopAsync();

        var completed = events.OfType<AnswerFinishedEvent>().Where(a => a.Outcome == AnswerOutcome.Completed).ToList();
        Assert.Single(completed);
        var asked = events.OfType<QuestionDetectedEvent>().Select(q => q.Question.Text).ToList();
        Assert.Contains("How would you sync player movement? assuming sixty players on one server.", asked);
        Assert.Contains("assuming sixty players", Assert.Single(llm.UserMessages));
    }

    [Theory(Timeout = 20000)]
    [InlineData(true, "YES", 1)]
    [InlineData(true, "NO", 0)]
    [InlineData(false, "YES", 0)]
    public async Task Ambiguous_remarks_use_the_llm_classifier_only_when_enabled(bool enabled, string reply, int answers)
    {
        var llm = new ClassifierAwareFactory(reply);
        var (c, _) = Create(Script(I("So you've used Photon on your last project."), I("Okay.")), llm,
            s => s with { Conversation = s.Conversation with { LlmAssistedClassification = enabled } });
        var session = await c.StartAsync(Options());
        var events = await EventCollector.CollectUntilAsync(session.Events, _ => false, TimeSpan.FromSeconds(2));
        await c.StopAsync();
        Assert.Equal(enabled ? 1 : 0, llm.ClassificationCalls);
        Assert.Equal(answers, events.OfType<AnswerFinishedEvent>().Count(a => a.Outcome == AnswerOutcome.Completed));
    }

    [Fact(Timeout = 20000)]
    public async Task Variants_add_instructions_and_cancel_stops_generation()
    {
        var llm = new ClassifierAwareFactory("NO");
        var (c, _) = Create(Script(I("What is a ScriptableObject?")), llm);
        var session = await c.StartAsync(Options());
        var events = await EventCollector.CollectUntilAsync(session.Events, e => e.OfType<AnswerFinishedEvent>().Any());
        var q = events.OfType<QuestionDetectedEvent>().Single().Question;

        Assert.True(await c.RegenerateAsync(q.Id, AnswerVariant.Alternative));
        Assert.True(await c.RegenerateAsync(q.Id, AnswerVariant.Clarification));
        events.AddRange(await EventCollector.CollectUntilAsync(session.Events, e => e.OfType<AnswerStartedEvent>().Count(a => a.Variant is not null) >= 2 && e.OfType<AnswerFinishedEvent>().Any()));
        Assert.True(c.CancelGeneration());
        await c.StopAsync();

        Assert.Contains(events.OfType<AnswerStartedEvent>(), a => a.Variant == "Alternative explanation");
        Assert.Contains(events.OfType<AnswerStartedEvent>(), a => a.Variant == "Clarifying questions");
        lock (llm.UserMessages)
        {
            Assert.Contains(llm.UserMessages, m => m.Contains("Explain it from a different angle"));
        }
    }
}
