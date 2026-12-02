using InterviewAssistant.App.Services;
using InterviewAssistant.App.ViewModels;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Storage;
using Microsoft.Data.Sqlite;

namespace IntegrationTests;

public class SuggestionPersistenceTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-sp-" + Guid.NewGuid().ToString("N"));
    private string Db => Path.Combine(_dir, "sessions.db");

    public ValueTask InitializeAsync() { Directory.CreateDirectory(_dir); return ValueTask.CompletedTask; }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private static StoredSuggestion Row(string session, string text = "") =>
        new(0, session, "q1", "How do you sync movement?", QuestionCategory.MultiplayerNetworking, text, "", "", "Claude", "claude-opus-5-5", T0,
            new LatencyMetrics(null, null, null, null));

    [Fact]
    public async Task Version_2_database_is_migrated_and_existing_suggestions_stay_completed()
    {
        // Build a database exactly as schema v2 left it, with one suggestion written by the old code.
        await using (var c = new SqliteConnection($"Data Source={Db};Pooling=False"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE sessions(id TEXT PRIMARY KEY, name TEXT NOT NULL, kind INTEGER NOT NULL, started_utc TEXT NOT NULL, ended_utc TEXT NULL,
                    provider TEXT NOT NULL, model TEXT NOT NULL, language_config TEXT NOT NULL, notes TEXT NOT NULL DEFAULT '');
                CREATE TABLE transcript_segments(id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    channel INTEGER NOT NULL, text TEXT NOT NULL, start_ms INTEGER NOT NULL, end_ms INTEGER NOT NULL, language INTEGER NOT NULL,
                    confidence REAL NULL, utterance_id TEXT NOT NULL);
                CREATE TABLE suggestions(id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    question_id TEXT NOT NULL, question TEXT NOT NULL, category INTEGER NOT NULL, english TEXT NOT NULL, mandarin TEXT NOT NULL,
                    pinyin TEXT NOT NULL, provider TEXT NOT NULL, model TEXT NOT NULL, created_utc TEXT NOT NULL, first_token_ms REAL NULL,
                    first_useful_ms REAL NULL, complete_ms REAL NULL, pinyin_ms REAL NULL);
                CREATE TABLE prompt_profiles(id TEXT PRIMARY KEY, name TEXT NOT NULL, created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL, current_version INTEGER NOT NULL);
                CREATE TABLE prompt_versions(profile_id TEXT NOT NULL, version INTEGER NOT NULL, template TEXT NOT NULL, saved_utc TEXT NOT NULL,
                    note TEXT NOT NULL DEFAULT '', PRIMARY KEY(profile_id, version));
                INSERT INTO sessions VALUES ('s1', 'Old session', 1, '2026-11-30T10:00:00.0000000Z', NULL, 'Mock', 'm', '{}', '');
                INSERT INTO suggestions(session_id, question_id, question, category, english, mandarin, pinyin, provider, model, created_utc, complete_ms)
                    VALUES ('s1', 'q1', 'Old question?', 1, 'Old answer.', '旧答案。', 'jiù dá àn', 'Mock', 'm', '2026-11-30T10:01:00.0000000Z', 1234);
                PRAGMA user_version = 2;
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var repo = new SqliteSessionRepository(Db);
        await repo.InitializeAsync();
        var old = Assert.Single(await repo.GetSuggestionsAsync("s1"));
        Assert.Equal(SuggestionStatus.Completed, old.Status);
        Assert.Equal("Old answer.", old.EnglishText);
        Assert.Equal(1234, old.Metrics.CompleteMs);
        Assert.Null(old.PromptProfileId);

        await using var check = new SqliteConnection($"Data Source={Db};Pooling=False");
        await check.OpenAsync();
        await using var v = check.CreateCommand();
        v.CommandText = "PRAGMA user_version;";
        Assert.Equal(SqliteSessionRepository.SchemaVersion, Convert.ToInt32(await v.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task Suggestion_lifecycle_is_stored_and_a_crash_leaves_it_interrupted_not_completed()
    {
        var repo = new SqliteSessionRepository(Db);
        await repo.InitializeAsync();
        await repo.CreateSessionAsync(new SessionRecord("s1", "Live", SessionKind.Practice, T0, null, "Claude", "m", "{}", ""));

        var start = Row("s1") with
        {
            DialogueType = DialogueType.Comparison, PromptProfileId = "builtin-default", PromptVersion = 3,
            AnswerLanguage = AnswerLanguageMode.MandarinOnly, Variant = "Shorter version", RequestedUtc = T0,
        };
        var id = await repo.BeginSuggestionAsync(start);
        Assert.True(id > 0);
        Assert.Equal(SuggestionStatus.InProgress, Assert.Single(await repo.GetSuggestionsAsync("s1")).Status);

        await repo.FinishSuggestionAsync(id, start with
        {
            EnglishText = "Done.", Status = SuggestionStatus.Completed, CompletedUtc = T0.AddSeconds(3),
            InputTokens = 1200, OutputTokens = 180, EstimatedCostUsd = 0.0123m, Metrics = new LatencyMetrics(400, 900, 2500, 2),
        });
        var done = Assert.Single(await repo.GetSuggestionsAsync("s1"));
        Assert.Equal(SuggestionStatus.Completed, done.Status);
        Assert.Equal(DialogueType.Comparison, done.DialogueType);
        Assert.Equal(("builtin-default", 3), (done.PromptProfileId, done.PromptVersion));
        Assert.Equal(AnswerLanguageMode.MandarinOnly, done.AnswerLanguage);
        Assert.Equal("Shorter version", done.Variant);
        Assert.Equal(T0.AddSeconds(3), done.CompletedUtc);
        Assert.Equal((1200, 180, 0.0123m), (done.InputTokens!.Value, done.OutputTokens!.Value, done.EstimatedCostUsd!.Value));

        // A second answer is started, then the app "crashes" before it finishes.
        await repo.BeginSuggestionAsync(Row("s1", "partial…") with { RequestedUtc = T0.AddMinutes(1) });
        SqliteConnection.ClearAllPools();
        var reopened = new SqliteSessionRepository(Db);
        await reopened.InitializeAsync();
        var all = await reopened.GetSuggestionsAsync("s1");
        Assert.Equal([SuggestionStatus.Completed, SuggestionStatus.Interrupted], all.Select(s => s.Status));

        // Deleting the session still removes everything (retention / delete-all keep working).
        await reopened.DeleteSessionAsync("s1");
        Assert.Empty(await reopened.GetSuggestionsAsync("s1"));
    }

    [Fact]
    public async Task Session_history_shows_the_stored_sources_of_each_suggestion()
    {
        var repo = new SqliteSessionRepository(Db);
        await repo.InitializeAsync();
        await repo.CreateSessionAsync(new SessionRecord("s1", "Grounded", SessionKind.Practice, T0, T0.AddMinutes(5), "Mock", "m", "{}", ""));
        var withSources = await repo.BeginSuggestionAsync(Row("s1"));
        await repo.FinishSuggestionAsync(withSources, Row("s1", "Predict and reconcile.") with { Status = SuggestionStatus.Completed });
        await repo.SaveSuggestionSourcesAsync(withSources,
        [
            new KnowledgeSource("K1", 7, "d1", "Multiplayer concepts", "Multiplayer Networking", "Server reconciliation", "lines 20–24", 0.91, TrustLevel.AuthoritativeDocumentation, null, null, "", []),
            new KnowledgeSource("K2", 8, "d2", "My notes", "Custom Knowledge", "", "lines 1–3", 0.42, TrustLevel.UserNotes, null, null, "", []),
        ]);
        var without = await repo.BeginSuggestionAsync(Row("s1"));
        await repo.FinishSuggestionAsync(without, Row("s1", "No knowledge used.") with { Status = SuggestionStatus.Completed });

        var library = new SqliteSessionLibrary(Db);
        var vm = new SessionHistoryViewModel(repo, library, new DialogService(), new InterviewAssistant.Language.PinyinService(), new InMemorySettings());
        vm.Selected = (await library.QueryAsync(new InterviewAssistant.Core.Sessions.SessionQuery())).Items.Single();
        for (var i = 0; i < 200 && vm.Suggestions.Count < 2; i++) await Task.Delay(10);

        Assert.Equal(2, vm.Suggestions.Count);
        var grounded = vm.Suggestions.Single(x => x.EnglishText == "Predict and reconcile.");
        Assert.True(grounded.HasSources);
        Assert.Equal(["K1", "K2"], grounded.Sources.Select(x => x.Citation));
        Assert.Equal("Multiplayer concepts › Server reconciliation", grounded.Sources[0].Title);
        Assert.Equal("My notes", grounded.Sources[1].Title);
        Assert.False(vm.Suggestions.Single(x => x.EnglishText == "No knowledge used.").HasSources);
    }
}

internal sealed class InMemorySettings : InterviewAssistant.Core.Settings.ISettingsService
{
    public InterviewAssistant.Core.Settings.AppSettings Current { get; private set; } = new InterviewAssistant.Core.Settings.AppSettings().Normalize();
    public event EventHandler<InterviewAssistant.Core.Settings.SettingsChangedEventArgs>? Changed;
    public Task<InterviewAssistant.Core.Settings.AppSettings> UpdateAsync(Func<InterviewAssistant.Core.Settings.AppSettings, InterviewAssistant.Core.Settings.AppSettings> update, CancellationToken ct = default)
    {
        var previous = Current;
        Current = update(previous).Normalize();
        Changed?.Invoke(this, new(previous, Current));
        return Task.FromResult(Current);
    }
}
