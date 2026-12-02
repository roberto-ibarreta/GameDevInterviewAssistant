using InterviewAssistant.AI;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Language;
using InterviewAssistant.Storage;
using InterviewAssistant.Transcription;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>Full pipeline with real SQLite, real JSON settings, real Pinyin, and mock providers.</summary>
public class EndToEndPipelineTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-e2e-" + Guid.NewGuid().ToString("N"));

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private async Task<(InterviewSessionCoordinator, SqliteSessionRepository)> CreateAsync(JsonSettingsService settings, MockTranscriptionOptions transcription)
    {
        var repo = new SqliteSessionRepository(Path.Combine(_dir, "sessions.db"));
        await repo.InitializeAsync();
        var coordinator = new InterviewSessionCoordinator(settings, new IdleAudioStreamSource(),
            new TranscriptionProviderFactory(transcription),
            new LlmProviderFactory(new MockLlmOptions { ChunkDelay = TimeSpan.Zero, FirstTokenDelay = TimeSpan.Zero }),
            new PinyinService(), repo, TimeProvider.System, NullLogger<InterviewSessionCoordinator>.Instance);
        return (coordinator, repo);
    }

    [Fact]
    public async Task Scripted_bilingual_session_is_answered_persisted_and_searchable()
    {
        var settings = new JsonSettingsService(Path.Combine(_dir, "settings.json"));
        var (coordinator, repo) = await CreateAsync(settings, new MockTranscriptionOptions
        {
            GapScale = 0,
            PartialInterval = TimeSpan.Zero,
            Script =
            [
                new(AudioChannel.Interviewer, "Thanks for joining today.", TimeSpan.FromSeconds(1)),
                new(AudioChannel.Interviewer, "在 Godot 里面，signal 是怎么用的？", TimeSpan.FromSeconds(2)),
                new(AudioChannel.Candidate, "好的，我来讲一下。", TimeSpan.FromSeconds(3)),
            ],
        });

        var session = await coordinator.StartAsync(new SessionStartOptions("E2E", SessionKind.Practice, true, true, false));
        var events = new List<SessionEvent>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!events.OfType<AnswerFinishedEvent>().Any() || events.OfType<TranscriptEvent>().Count(t => t.Update.IsFinal) < 3)
            events.Add(await session.Events.ReadAsync(cts.Token));
        await coordinator.StopAsync();

        var question = Assert.Single(events.OfType<QuestionDetectedEvent>()).Question;
        Assert.Equal(DetectedLanguage.Mixed, question.Language);
        Assert.Equal(AnswerOutcome.Completed, events.OfType<AnswerFinishedEvent>().Single().Outcome);

        var stored = await repo.GetSessionAsync(session.SessionId);
        Assert.NotNull(stored!.EndedUtc);
        Assert.Contains("\"AnswerLanguage\"", stored.LanguageConfigJson);
        var segments = await repo.GetSegmentsAsync(session.SessionId);
        Assert.Equal(3, segments.Count);
        Assert.Contains(segments, s => s.Channel == AudioChannel.Candidate);

        var suggestion = Assert.Single(await repo.GetSuggestionsAsync(session.SessionId));
        Assert.Contains("signal", suggestion.EnglishText);
        Assert.Contains("signal", suggestion.MandarinText);
        Assert.Contains("jié diǎn", suggestion.PinyinText); // 节点 from the Mandarin answer
        Assert.NotNull(suggestion.Metrics.FirstUsefulSentenceMs);
        Assert.Single(await repo.SearchAsync("signal"));
    }

    [Fact]
    public async Task Privacy_settings_disable_transcript_and_suggestion_storage()
    {
        var settings = new JsonSettingsService(Path.Combine(_dir, "settings.json"));
        await settings.UpdateAsync(s => s with { Privacy = s.Privacy with { StoreTranscripts = false, StoreSuggestions = false } });
        var (coordinator, repo) = await CreateAsync(settings, new MockTranscriptionOptions
        {
            GapScale = 0,
            PartialInterval = TimeSpan.Zero,
            Script = [new(AudioChannel.Interviewer, "What is a ScriptableObject?", TimeSpan.Zero)],
        });

        var session = await coordinator.StartAsync(new SessionStartOptions("Private", SessionKind.Practice, true, true, false));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (await session.Events.ReadAsync(cts.Token) is not AnswerFinishedEvent) { }
        await coordinator.StopAsync();

        Assert.NotNull(await repo.GetSessionAsync(session.SessionId));
        Assert.Empty(await repo.GetSegmentsAsync(session.SessionId));
        Assert.Empty(await repo.GetSuggestionsAsync(session.SessionId));
    }
}
