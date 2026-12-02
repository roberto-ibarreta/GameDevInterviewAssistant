using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;

namespace IntegrationTests;

public class LiveSessionStateTests
{
    private static readonly PinyinService Pinyin = new();
    private static readonly DetectedQuestion Q = new("q1", "How do you sync movement?", QuestionCategory.MultiplayerNetworking, DetectedLanguage.English, false, TimeSpan.Zero);

    private static LiveSessionState NewState() =>
        new(new DisplayState(new InMemorySettings()), Pinyin);

    private sealed class InMemorySettings : ISettingsService
    {
        public AppSettings Current { get; private set; } = new AppSettings().Normalize();
        public event EventHandler<SettingsChangedEventArgs>? Changed;
        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken ct = default)
        {
            var prev = Current;
            Current = update(Current).Normalize();
            Changed?.Invoke(this, new SettingsChangedEventArgs(prev, Current));
            return Task.FromResult(Current);
        }
    }

    [Fact]
    public void Coalescing_keeps_completed_lines_and_the_last_partial_only()
    {
        var batch = new List<SessionEvent>
        {
            new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.English, 1, "I", false, null),
            new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.English, 1, "I would", false, null),
            new TranscriptEvent(new TranscriptUpdate("u1", AudioChannel.Interviewer, "How", false, TimeSpan.Zero, TimeSpan.Zero, DetectedLanguage.English, null, "t")),
            new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.English, 1, "I would use", false, null),
            new TranscriptEvent(new TranscriptUpdate("u1", AudioChannel.Interviewer, "How do", false, TimeSpan.Zero, TimeSpan.Zero, DetectedLanguage.English, null, "t")),
            new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.English, 1, "I would use RPCs.", true, null),
            new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.English, 2, "Then", false, null),
        };
        var kept = SessionRunner.Coalesce(batch).ToList();
        Assert.Equal(3, kept.Count);
        Assert.Equal("How do", Assert.IsType<TranscriptEvent>(kept[0]).Update.Text);
        Assert.True(Assert.IsType<AnswerLineEvent>(kept[1]).IsComplete);
        Assert.Equal("Then", Assert.IsType<AnswerLineEvent>(kept[2]).Text);
    }

    [Fact]
    public void Generation_status_follows_the_session_and_is_shared_by_page_and_overlay()
    {
        var s = NewState();
        Assert.Equal(GenerationStatus.Idle, s.Generation);
        s.Apply(new SessionStartedEvent("s", "n", DateTimeOffset.UtcNow, AiAuthorized: true, TranscriptionOnly: false));
        Assert.Equal(GenerationStatus.Listening, s.Generation);
        s.Apply(new TranscriptEvent(new TranscriptUpdate("u1", AudioChannel.Interviewer, "How do", false, TimeSpan.Zero, TimeSpan.Zero, DetectedLanguage.English, null, "t")));
        Assert.Equal(GenerationStatus.Transcribing, s.Generation);
        s.Apply(new QuestionDetectedEvent(Q));
        Assert.Equal(GenerationStatus.ProcessingConversation, s.Generation);
        s.Apply(new AnswerStartedEvent("a", Q, "Claude", "m", AnswerLanguageMode.Both));
        Assert.Equal(GenerationStatus.Generating, s.Generation);
        s.Apply(new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.English, 1, "I'd", false, null));
        Assert.Equal(GenerationStatus.Streaming, s.Generation);
        s.Apply(new AnswerFinishedEvent("a", AnswerOutcome.Failed, new LatencyMetrics(null, null, null, null), "rate limited"));
        Assert.Equal(GenerationStatus.ProviderUnavailable, s.Generation);
        Assert.Equal("Provider unavailable", s.GenerationText);
        s.Apply(new SessionModeChangedEvent(AiAuthorized: true, TranscriptionOnly: true, Paused: false));
        Assert.Equal(GenerationStatus.TranscriptionOnly, s.Generation);
    }

    [Fact]
    public void Missing_translation_is_flagged_only_in_bilingual_mode()
    {
        var s = NewState();
        s.Apply(new SessionStartedEvent("s", "n", DateTimeOffset.UtcNow, true, false));
        s.Apply(new AnswerStartedEvent("a", Q, "Claude", "m", AnswerLanguageMode.Both));
        s.Apply(new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.English, 1, "One.", true, null));
        s.Apply(new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.Mandarin, 1, "一。", true, Pinyin.Convert("一。")));
        s.Apply(new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.English, 2, "Two.", true, null));
        s.Apply(new AnswerFinishedEvent("a", AnswerOutcome.Completed, new LatencyMetrics(1, 2, 3, 0), null));
        var answer = Assert.Single(s.Answers);
        Assert.False(answer.Sentences[0].MissingTranslation);
        Assert.True(answer.Sentences[1].MissingTranslation);

        s.Apply(new AnswerStartedEvent("b", Q, "Claude", "m", AnswerLanguageMode.EnglishOnly));
        s.Apply(new AnswerLineEvent("b", AnswerPartKind.Answer, AnswerLang.English, 1, "Only English.", true, null));
        s.Apply(new AnswerFinishedEvent("b", AnswerOutcome.Completed, new LatencyMetrics(1, 2, 3, 0), null));
        Assert.False(s.Answers[0].Sentences[0].MissingTranslation);
    }

    [Fact]
    public void Corrected_language_moves_streamed_text_to_the_right_slot()
    {
        var s = NewState();
        s.Apply(new AnswerStartedEvent("a", Q, "Claude", "m", AnswerLanguageMode.Both));
        s.Apply(new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.Mandarin, 1, "I would", false, null));
        s.Apply(new AnswerLineEvent("a", AnswerPartKind.Answer, AnswerLang.English, 1, "I would use RPCs.", true, null) { LanguageCorrected = true });
        var pair = s.Answers[0].Sentences[0];
        Assert.Equal("", pair.Mandarin);
        Assert.Equal("I would use RPCs.", pair.English);
        Assert.NotNull(s.LastUiLatencyMs);
    }
}
