using InterviewAssistant.AI;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;
using InterviewAssistant.Transcription;
using Microsoft.Extensions.Logging.Abstractions;

namespace UnitTests;

public class SessionCoordinatorTests
{
    private static readonly PinyinService Pinyin = new();

    private static readonly MockLlmOptions FastLlm = new() { ChunkDelay = TimeSpan.Zero, FirstTokenDelay = TimeSpan.Zero, ChunkSize = 5 };

    private static MockTranscriptionOptions Script(params ScriptedUtterance[] utterances) => new()
    {
        Script = utterances,
        PartialInterval = TimeSpan.Zero,
        GapScale = 0,
    };

    private static ScriptedUtterance Interviewer(string text) => new(AudioChannel.Interviewer, text, TimeSpan.FromSeconds(1));
    private static ScriptedUtterance Candidate(string text) => new(AudioChannel.Candidate, text, TimeSpan.FromSeconds(1));

    private static (InterviewSessionCoordinator Coordinator, InMemorySessionRepository Repo, InMemorySettingsService Settings) Create(
        MockTranscriptionOptions transcription, MockLlmOptions? llm = null, AppSettings? settings = null, ILlmProviderFactory? llmFactory = null)
    {
        var repo = new InMemorySessionRepository();
        var s = new InMemorySettingsService(settings);
        var c = new InterviewSessionCoordinator(s, new IdleAudioStreamSource(), new TranscriptionProviderFactory(transcription),
            llmFactory ?? new LlmProviderFactory(llm ?? FastLlm), Pinyin, repo, TimeProvider.System, NullLogger<InterviewSessionCoordinator>.Instance);
        return (c, repo, s);
    }

    private static SessionStartOptions Options(bool ai = true, bool txOnly = false) => new("Test", SessionKind.Practice, true, ai, txOnly);

    private static bool HasFinishedAnswers(List<SessionEvent> events, int count) =>
        events.OfType<AnswerFinishedEvent>().Count() >= count;

    [Fact]
    public async Task Start_requires_recording_consent()
    {
        var (c, _, _) = Create(Script());
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.StartAsync(new SessionStartOptions("x", SessionKind.Live, false, true, false)));
        Assert.False(c.IsRunning);
    }

    [Fact]
    public async Task Interviewer_question_produces_bilingual_streamed_answer_with_pinyin()
    {
        var (c, repo, _) = Create(Script(Interviewer("How would you implement client-side prediction?")));
        var session = await c.StartAsync(Options());
        var events = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 1));
        await c.StopAsync();

        var q = Assert.Single(events.OfType<QuestionDetectedEvent>());
        Assert.Equal(QuestionCategory.MultiplayerNetworking, q.Question.Category);
        var finished = Assert.Single(events.OfType<AnswerFinishedEvent>());
        Assert.Equal(AnswerOutcome.Completed, finished.Outcome);
        Assert.NotNull(finished.Metrics.FirstTokenMs);
        Assert.NotNull(finished.Metrics.FirstUsefulSentenceMs);

        var lines = events.OfType<AnswerLineEvent>().Where(l => l.IsComplete && l.Kind == AnswerPartKind.Answer).ToList();
        Assert.Contains(lines, l => l.Lang == AnswerLang.English);
        var zh = lines.Where(l => l.Lang == AnswerLang.Mandarin).ToList();
        Assert.NotEmpty(zh);
        Assert.All(zh, l => Assert.NotNull(l.Pinyin));
        Assert.All(lines.Where(l => l.Lang == AnswerLang.English), l => Assert.Null(l.Pinyin));
        // Mandarin-first default: the first completed answer line is Mandarin.
        Assert.Equal(AnswerLang.Mandarin, lines[0].Lang);
        // Partial lines streamed before completion.
        Assert.Contains(events.OfType<AnswerLineEvent>(), l => !l.IsComplete);

        var suggestion = Assert.Single(repo.Suggestions);
        Assert.Contains("prediction", suggestion.EnglishText);
        Assert.Contains("预测", suggestion.MandarinText);
        Assert.Contains("yù cè", suggestion.PinyinText);
        Assert.NotNull(repo.Sessions[session.SessionId].EndedUtc);
    }

    [Fact]
    public async Task Transcription_only_mode_never_generates_answers()
    {
        var calls = new CountingLlmFactory(new LlmProviderFactory(FastLlm));
        var (c, repo, _) = Create(Script(Interviewer("How would you implement client-side prediction?"), Candidate("Let me think.")), llmFactory: calls);
        var session = await c.StartAsync(Options(ai: true, txOnly: true));
        var events = await EventCollector.CollectUntilAsync(session.Events,
            e => e.OfType<TranscriptEvent>().Count(t => t.Update.IsFinal) >= 2, TimeSpan.FromSeconds(5));
        await Task.Delay(200);
        await c.StopAsync();
        events.AddRange(await EventCollector.DrainAsync(session.Events));

        Assert.Single(events.OfType<QuestionDetectedEvent>());
        Assert.Empty(events.OfType<AnswerStartedEvent>());
        Assert.Equal(0, calls.Created);
        Assert.Equal(2, repo.Segments.Count);
        Assert.Empty(repo.Suggestions);
    }

    [Fact]
    public async Task Unauthorized_session_never_generates_answers()
    {
        var calls = new CountingLlmFactory(new LlmProviderFactory(FastLlm));
        var (c, _, _) = Create(Script(Interviewer("What is a ScriptableObject?")), llmFactory: calls);
        var session = await c.StartAsync(Options(ai: false));
        var events = await EventCollector.CollectUntilAsync(session.Events, e => e.OfType<QuestionDetectedEvent>().Any());
        await Task.Delay(200);
        await c.StopAsync();
        Assert.Equal(0, calls.Created);
    }

    [Fact]
    public async Task Both_channels_are_transcribed_separately_and_candidate_is_not_answered()
    {
        var (c, repo, _) = Create(Script(Candidate("What do you mean by authoritative?"), Interviewer("Okay great, thanks.")));
        var session = await c.StartAsync(Options());
        var events = await EventCollector.CollectUntilAsync(session.Events,
            e => e.OfType<TranscriptEvent>().Count(t => t.Update.IsFinal) >= 2, TimeSpan.FromSeconds(5));
        await c.StopAsync();

        var finals = events.OfType<TranscriptEvent>().Where(t => t.Update.IsFinal).Select(t => t.Update).ToList();
        Assert.Contains(finals, f => f.Channel == AudioChannel.Candidate);
        Assert.Contains(finals, f => f.Channel == AudioChannel.Interviewer);
        Assert.Empty(events.OfType<QuestionDetectedEvent>());
        Assert.Equal(2, repo.Segments.Select(s => s.Channel).Distinct().Count());
    }

    [Fact]
    public async Task Stopping_right_after_a_final_still_stores_every_transcribed_line()
    {
        var (c, repo, _) = Create(Script(Interviewer("Okay, thanks for that."), Candidate("Sure, happy to explain."), Interviewer("Great, let's move on.")));
        repo.SegmentDelay = TimeSpan.FromMilliseconds(300);
        var session = await c.StartAsync(Options(ai: false));
        var events = await EventCollector.CollectUntilAsync(session.Events,
            e => e.OfType<TranscriptEvent>().Count(t => t.Update.IsFinal) >= 1, TimeSpan.FromSeconds(5));
        await Task.Delay(50); // the other channel's final is queued while the first write is in flight
        await c.StopAsync();

        Assert.Equal(3, repo.Segments.Count);
        Assert.Equal(repo.Segments.Count, repo.Segments.Select(s => s.Text).Distinct().Count());
    }

    [Fact]
    public async Task Duplicate_finals_are_not_persisted_twice()
    {
        var opts = Script(Interviewer("Okay, thanks for that."));
        opts = new MockTranscriptionOptions { Script = opts.Script, GapScale = 0, PartialInterval = TimeSpan.Zero, EmitDuplicateFinals = true };
        var (c, repo, _) = Create(opts);
        var session = await c.StartAsync(Options());
        await EventCollector.CollectUntilAsync(session.Events, e => e.OfType<TranscriptEvent>().Any(t => t.Update.IsFinal));
        await Task.Delay(200);
        await c.StopAsync();
        Assert.Single(repo.Segments);
    }

    [Fact]
    public async Task New_question_cancels_stale_answer()
    {
        var slow = new MockLlmOptions { ChunkDelay = TimeSpan.FromMilliseconds(30), FirstTokenDelay = TimeSpan.Zero, ChunkSize = 3 };
        var (c, _, _) = Create(Script(), slow);
        var session = await c.StartAsync(Options());
        await c.AskAsync("How would you implement client-side prediction?");
        await Task.Delay(150);
        await c.AskAsync("What is a ScriptableObject?");
        var events = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 2), TimeSpan.FromSeconds(20));
        await c.StopAsync();

        var outcomes = events.OfType<AnswerFinishedEvent>().Select(f => f.Outcome).ToList();
        Assert.Equal([AnswerOutcome.Cancelled, AnswerOutcome.Completed], outcomes);
    }

    [Fact]
    public async Task Disabling_ai_mid_answer_cancels_it()
    {
        var slow = new MockLlmOptions { ChunkDelay = TimeSpan.FromMilliseconds(30), FirstTokenDelay = TimeSpan.Zero, ChunkSize = 3 };
        var (c, _, _) = Create(Script(), slow);
        var session = await c.StartAsync(Options());
        await c.AskAsync("How would you implement client-side prediction?");
        await Task.Delay(100);
        c.SetAiAuthorized(false);
        var events = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 1));
        await c.StopAsync();
        events.AddRange(await EventCollector.DrainAsync(session.Events));
        Assert.Equal(AnswerOutcome.Cancelled, events.OfType<AnswerFinishedEvent>().Single().Outcome);
        Assert.Contains(events.OfType<SessionModeChangedEvent>(), m => !m.AiAuthorized);
    }

    [Theory]
    [InlineData(AnswerLanguageMode.EnglishOnly, false, true)]
    [InlineData(AnswerLanguageMode.MandarinOnly, true, false)]
    public async Task Single_language_modes_only_produce_that_language(AnswerLanguageMode mode, bool expectZh, bool expectEn)
    {
        var settings = new AppSettings();
        settings = settings with { Language = settings.Language with { AnswerLanguage = mode } };
        var (c, _, _) = Create(Script(), settings: settings);
        var session = await c.StartAsync(Options());
        await c.AskAsync("What is a ScriptableObject?");
        var events = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 1));
        await c.StopAsync();
        var lines = events.OfType<AnswerLineEvent>().Where(l => l.IsComplete).ToList();
        Assert.NotEmpty(lines);
        Assert.Equal(expectZh, lines.Any(l => l.Lang == AnswerLang.Mandarin));
        Assert.Equal(expectEn, lines.Any(l => l.Lang == AnswerLang.English));
    }

    [Fact]
    public async Task Runtime_language_switch_applies_to_next_answer_without_restart()
    {
        var (c, _, settings) = Create(Script());
        var session = await c.StartAsync(Options());
        await c.AskAsync("What is a ScriptableObject?");
        var first = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 1));
        await settings.UpdateAsync(s => s with { Language = s.Language with { AnswerLanguage = AnswerLanguageMode.EnglishOnly } });
        await c.AskAsync("How do Godot signals work?");
        var second = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 1));
        await c.StopAsync();

        Assert.Contains(first.OfType<AnswerLineEvent>(), l => l.Lang == AnswerLang.Mandarin);
        Assert.DoesNotContain(second.OfType<AnswerLineEvent>(), l => l.Lang == AnswerLang.Mandarin);
    }

    [Fact]
    public async Task Provider_failure_before_first_token_falls_back()
    {
        var settings = new AppSettings();
        var broken = new ProviderProfile { Id = "broken", Name = "Broken", Kind = LlmProviderKind.Mock, AuthMethod = ProviderAuthMethod.None, FallbackProviderId = ProviderProfile.MockProfileId };
        settings = settings with { Providers = [.. settings.Providers, broken], ActiveProviderId = "broken" };
        var factory = new SwitchingLlmFactory(p => p.Id == "broken"
            ? new MockLlmProvider(FastLlm with { FailWith = "connection refused", FailAfterChunks = 0 })
            : new MockLlmProvider(FastLlm));
        var (c, repo, _) = Create(Script(), settings: settings, llmFactory: factory);
        var session = await c.StartAsync(Options());
        await c.AskAsync("What is a ScriptableObject?");
        var events = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 1));
        await c.StopAsync();

        Assert.Equal(AnswerOutcome.Completed, events.OfType<AnswerFinishedEvent>().Single().Outcome);
        Assert.Contains(events.OfType<StatusEvent>(), s => !s.Healthy && s.Message.Contains("connection refused"));
        // Broken provider: first attempt + one bounded transient retry, then the fallback provider.
        Assert.Equal(3, events.OfType<AnswerStartedEvent>().Count());
        Assert.Contains(events.OfType<StatusEvent>(), s => s.Message.Contains("retrying"));
        Assert.Equal("Mock (offline, deterministic)", repo.Suggestions.Single().ProviderName);
    }

    [Fact]
    public async Task Provider_failure_mid_stream_fails_without_splicing_fallback()
    {
        var settings = new AppSettings();
        settings = settings with { Providers = [settings.Providers[0] with { FallbackProviderId = "other" }, new ProviderProfile { Id = "other", Name = "Other", Kind = LlmProviderKind.Mock }] };
        var factory = new SwitchingLlmFactory(_ => new MockLlmProvider(FastLlm with { FailWith = "network reset", FailAfterChunks = 5 }));
        var (c, repo, _) = Create(Script(), settings: settings, llmFactory: factory);
        var session = await c.StartAsync(Options());
        await c.AskAsync("What is a ScriptableObject?");
        var events = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 1));
        await c.StopAsync();

        var finished = events.OfType<AnswerFinishedEvent>().Single();
        Assert.Equal(AnswerOutcome.Failed, finished.Outcome);
        Assert.Contains("network reset", finished.Error);
        Assert.Single(events.OfType<AnswerStartedEvent>());
        Assert.Empty(repo.Suggestions);
    }

    [Fact]
    public async Task Unsupported_provider_reports_failure_instead_of_crashing()
    {
        var settings = new AppSettings();
        var openai = new ProviderProfile { Id = "oa", Name = "OpenAI", Kind = LlmProviderKind.OpenAI, Endpoint = "https://api.openai.com/v1", Model = "x" };
        settings = settings with { Providers = [.. settings.Providers, openai], ActiveProviderId = "oa" };
        var (c, _, _) = Create(Script(), settings: settings);
        var session = await c.StartAsync(Options());
        await c.AskAsync("What is a ScriptableObject?");
        var events = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 1));
        await c.StopAsync();
        Assert.Equal(AnswerOutcome.Failed, events.OfType<AnswerFinishedEvent>().Single().Outcome);
    }

    [Fact]
    public async Task Transcription_provider_failure_is_reported_and_session_survives()
    {
        var opts = new MockTranscriptionOptions
        {
            Script = [Interviewer("Okay, thanks for that."), Interviewer("Another statement here.")],
            GapScale = 0, PartialInterval = TimeSpan.Zero, FailAfterFinals = 1,
        };
        var (c, _, _) = Create(opts);
        var session = await c.StartAsync(Options());
        var events = await EventCollector.CollectUntilAsync(session.Events, e => e.OfType<StatusEvent>().Any(s => !s.Healthy));
        Assert.True(c.IsRunning);
        await c.AskAsync("What is a ScriptableObject?");
        var more = await EventCollector.CollectUntilAsync(session.Events, e => HasFinishedAnswers(e, 1));
        await c.StopAsync();
        Assert.Contains(events.OfType<StatusEvent>(), s => !s.Healthy && s.Component.Contains("Interviewer"));
        Assert.Equal(AnswerOutcome.Completed, more.OfType<AnswerFinishedEvent>().Single().Outcome);
    }

    [Fact]
    public async Task Stop_completes_event_stream_and_allows_restart()
    {
        var (c, _, _) = Create(Script());
        var s1 = await c.StartAsync(Options());
        await c.StopAsync();
        var all = await EventCollector.CollectUntilAsync(s1.Events, _ => false, TimeSpan.FromSeconds(2));
        Assert.IsType<SessionStoppedEvent>(all[^1]);
        Assert.True(s1.Events.Completion.IsCompleted);

        var s2 = await c.StartAsync(Options());
        Assert.NotEqual(s1.SessionId, s2.SessionId);
        await c.StopAsync();
    }

    private sealed class CountingLlmFactory(ILlmProviderFactory inner) : ILlmProviderFactory
    {
        public int Created;
        public bool IsSupported(LlmProviderKind kind) => inner.IsSupported(kind);
        public ILlmProvider Create(ProviderProfile profile) { Interlocked.Increment(ref Created); return inner.Create(profile); }
    }

    private sealed class SwitchingLlmFactory(Func<ProviderProfile, ILlmProvider> create) : ILlmProviderFactory
    {
        public bool IsSupported(LlmProviderKind kind) => true;
        public ILlmProvider Create(ProviderProfile profile) => create(profile);
    }
}
