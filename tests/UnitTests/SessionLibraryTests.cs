using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Storage;
using Microsoft.Data.Sqlite;

namespace UnitTests;

public class TranscriptEditorTests
{
    private static TranscriptLine L(long id, AudioChannel ch, string text, double s, double e) => new()
    {
        SourceSegmentId = id, Channel = ch, OriginalChannel = ch, OriginalText = text, Text = text, Start = TimeSpan.FromSeconds(s), End = TimeSpan.FromSeconds(e),
    };

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Edit_keeps_the_original_and_increments_the_revision()
    {
        var line = L(1, AudioChannel.Interviewer, "How does network culling work?", 1, 3);
        var e = TranscriptEditor.Edit("s", line, "How does interest management work?", AudioChannel.Interviewer, "ASR misheard", Now);
        Assert.Equal(1, e.SourceSegmentId);
        Assert.Equal(1, e.Revision);
        var composed = TranscriptEditor.Compose("s", [new StoredTranscriptSegment(1, "s", AudioChannel.Interviewer, line.Text, line.Start, line.End, DetectedLanguage.English, 0.9, "u")], [e with { Id = 7 }]);
        Assert.Equal("How does network culling work?", composed[0].OriginalText);
        Assert.Equal("How does interest management work?", composed[0].Text);
        Assert.True(composed[0].IsEdited);
        Assert.Equal("ASR misheard", composed[0].Note);
    }

    [Fact]
    public void Merge_joins_text_without_spaces_between_chinese_and_removes_the_second_line()
    {
        var (first, second) = TranscriptEditor.Merge("s", L(1, AudioChannel.Candidate, "我会用客户端", 1, 2), L(2, AudioChannel.Candidate, "预测。", 2, 3), Now);
        Assert.Equal("我会用客户端预测。", first.Text);
        Assert.Equal(TimeSpan.FromSeconds(3), first.End);
        Assert.True(second.Removed);
        Assert.Throws<InvalidOperationException>(() => TranscriptEditor.Merge("s", L(1, AudioChannel.Candidate, "a", 1, 2), L(2, AudioChannel.Interviewer, "b", 2, 3), Now));
    }

    [Fact]
    public void Split_creates_a_new_line_with_a_proportional_start()
    {
        var line = L(1, AudioChannel.Interviewer, "First question. Second question.", 0, 10);
        var (a, b) = TranscriptEditor.Split("s", line, 16, Now);
        Assert.Equal("First question.", a.Text);
        Assert.Equal("Second question.", b.Text);
        Assert.Null(b.SourceSegmentId);
        Assert.Equal(a.End, b.Start);
        Assert.InRange(b.Start.TotalSeconds, 4, 6);
        Assert.Throws<ArgumentOutOfRangeException>(() => TranscriptEditor.Split("s", line, 0, Now));
    }

    [Fact]
    public void Empty_corrections_are_rejected() =>
        Assert.Throws<ArgumentException>(() => TranscriptEditor.Edit("s", L(1, AudioChannel.Candidate, "x", 0, 1), "  ", AudioChannel.Candidate, "", Now));
}

public class SessionLibraryTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-lib-" + Guid.NewGuid().ToString("N"));
    private string Db => Path.Combine(_dir, "sessions.db");
    private SqliteSessionRepository _repo = null!;
    private SqliteSessionLibrary _lib = null!;
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _repo = new SqliteSessionRepository(Db);
        await _repo.InitializeAsync();
        _lib = new SqliteSessionLibrary(Db);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private async Task Add(string id, string name, int dayOffset, int minutes, SessionKind kind = SessionKind.Live, string text = "hello", DetectedLanguage lang = DetectedLanguage.English)
    {
        await _repo.CreateSessionAsync(new SessionRecord(id, name, kind, T0.AddDays(dayOffset), T0.AddDays(dayOffset).AddMinutes(minutes), "Mock", "m", "{}", ""));
        await _repo.AddSegmentAsync(new StoredTranscriptSegment(0, id, AudioChannel.Interviewer, text, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), lang, 0.9, "u" + id));
    }

    [Fact]
    public async Task Query_filters_sorts_and_pages_without_loading_transcripts()
    {
        await Add("a", "Unity round", 0, 30, text: "Explain client-side prediction");
        await Add("b", "Godot practice", 1, 90, SessionKind.Practice, text: "信号怎么用", lang: DetectedLanguage.Mandarin);
        await Add("c", "C# drill", 2, 10);
        await _lib.SaveMetadataAsync(new SessionMetadata { SessionId = "a", Favorite = true, Tags = ["netcode", "final round"], Company = "Example Games", Role = "Network Engineer", CandidateProfileId = "p1", JobProfileId = "j1" });

        Assert.Equal(["c", "b", "a"], (await _lib.QueryAsync(new SessionQuery())).Items.Select(i => i.Session.Id));
        Assert.Equal(["b", "a", "c"], (await _lib.QueryAsync(new SessionQuery { Sort = SessionSort.Longest })).Items.Select(i => i.Session.Id));
        Assert.Equal("a", (await _lib.QueryAsync(new SessionQuery { Text = "prediction" })).Items.Single().Session.Id);
        Assert.Equal("a", (await _lib.QueryAsync(new SessionQuery { Text = "Example Games" })).Items.Single().Session.Id);
        Assert.Equal("a", (await _lib.QueryAsync(new SessionQuery { FavoritesOnly = true })).Items.Single().Session.Id);
        Assert.Equal("a", (await _lib.QueryAsync(new SessionQuery { Tag = "final round" })).Items.Single().Session.Id);
        Assert.Empty((await _lib.QueryAsync(new SessionQuery { Tag = "final" })).Items);
        Assert.Equal("a", (await _lib.QueryAsync(new SessionQuery { CandidateProfileId = "p1" })).Items.Single().Session.Id);
        Assert.Equal("b", (await _lib.QueryAsync(new SessionQuery { Language = DetectedLanguage.Mandarin })).Items.Single().Session.Id);
        Assert.Equal("b", (await _lib.QueryAsync(new SessionQuery { Kind = SessionKind.Practice })).Items.Single().Session.Id);
        Assert.Equal(["b", "c"], (await _lib.QueryAsync(new SessionQuery { FromUtc = T0.AddDays(1) })).Items.Select(i => i.Session.Id).Order());
        var page = await _lib.QueryAsync(new SessionQuery { Take = 2, Skip = 2 });
        Assert.Equal(3, page.Total);
        Assert.Single(page.Items);
        Assert.Equal(["final round", "netcode"], await _lib.AllTagsAsync());
        Assert.Equal(1, page.Items[0].SegmentCount);
    }

    [Fact]
    public async Task Edits_overlay_the_original_and_cascade_with_the_session()
    {
        await Add("a", "Unity round", 0, 30, text: "network culling question");
        var line = (await _lib.GetTranscriptAsync("a")).Single();
        var id = await _lib.SaveEditAsync(TranscriptEditor.Edit("a", line, "interest management question", AudioChannel.Interviewer, "", DateTimeOffset.UtcNow));
        var (first, second) = TranscriptEditor.Split("a", (await _lib.GetTranscriptAsync("a")).Single(), 20, DateTimeOffset.UtcNow);
        await _lib.SaveEditAsync(first);
        await _lib.SaveEditAsync(second);
        var lines = await _lib.GetTranscriptAsync("a");
        Assert.Equal(2, lines.Count);
        Assert.Equal("network culling question", lines[0].OriginalText);
        Assert.Equal("interest management", lines[0].Text);
        Assert.Equal(2, lines[0].Revision);
        Assert.Equal("question", lines[1].Text);
        Assert.Equal("network culling question", (await _repo.GetSegmentsAsync("a")).Single().Text); // original row untouched

        await _lib.ResetEditsAsync("a");
        Assert.Equal("network culling question", (await _lib.GetTranscriptAsync("a")).Single().Text);

        await _lib.SaveEditAsync(TranscriptEditor.Edit("a", (await _lib.GetTranscriptAsync("a")).Single(), "x", AudioChannel.Candidate, "", DateTimeOffset.UtcNow));
        await _lib.SaveSummaryAsync(new SessionSummary { SessionId = "a", Generated = new SummaryContent { Overview = new("ok", "好") }, CreatedUtc = T0, UpdatedUtc = T0 });
        await _repo.DeleteSessionAsync("a");
        await using var c = new SqliteConnection($"Data Source={Db}");
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT (SELECT COUNT(*) FROM transcript_edits) + (SELECT COUNT(*) FROM session_summaries) + (SELECT COUNT(*) FROM session_meta);";
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);
        _ = id;
    }

    [Fact]
    public async Task Summaries_keep_generated_and_edited_text_separately()
    {
        await Add("a", "Unity round", 0, 30);
        var s = new SessionSummary { SessionId = "a", Generated = new SummaryContent { Overview = new("Discussed prediction.", "讨论了预测。"), Topics = [new("Netcode", "网络同步")] }, Provider = "Mock", CreatedUtc = T0, UpdatedUtc = T0 };
        await _lib.SaveSummaryAsync(s);
        await _lib.SaveSummaryAsync(s with { EditedText = "My edited summary", UpdatedUtc = T0.AddHours(1) });
        var stored = (await _lib.GetSummaryAsync("a"))!;
        Assert.Equal("Discussed prediction.", stored.Generated.Overview.English);
        Assert.Equal("网络同步", stored.Generated.Topics[0].Mandarin);
        Assert.Equal("My edited summary", stored.EditedText);
    }

    [Fact]
    public async Task Unfinished_sessions_are_marked_interrupted_at_startup_and_never_resumed()
    {
        await _repo.CreateSessionAsync(new SessionRecord("crashed", "Crashed", SessionKind.Live, T0, null, "Mock", "m", "{}", ""));
        await _repo.AddSegmentAsync(new StoredTranscriptSegment(0, "crashed", AudioChannel.Interviewer, "saved before the crash", TimeSpan.Zero, TimeSpan.FromSeconds(1), DetectedLanguage.English, 1, "u1"));
        SqliteConnection.ClearAllPools();

        var restarted = new SqliteSessionRepository(Db);
        await restarted.InitializeAsync();
        Assert.Equal(1, restarted.InterruptedSessions);
        Assert.Equal(SessionStatus.Interrupted, (await _lib.GetMetadataAsync("crashed")).Status);
        Assert.Equal("saved before the crash", (await restarted.GetSegmentsAsync("crashed")).Single().Text);

        var again = new SqliteSessionRepository(Db);
        await again.InitializeAsync();
        Assert.Equal(0, again.InterruptedSessions); // reported once
    }
}

public class SchemaMigrationV5Tests
{
    [Fact]
    public async Task V4_database_migrates_to_v5_with_a_consistent_backup_and_keeps_data()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gdia-mig5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var db = Path.Combine(dir, "sessions.db");
        try
        {
            await new SqliteSessionRepository(db).InitializeAsync();
            await using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
            {
                await c.OpenAsync();
                await using var cmd = c.CreateCommand();
                cmd.CommandText = """
                    DROP TABLE session_meta; DROP TABLE transcript_edits; DROP TABLE session_summaries;
                    INSERT INTO sessions(id, name, kind, started_utc, ended_utc, provider, model, language_config) VALUES ('s1', 'old', 0, '2026-01-01T00:00:00Z', '2026-01-01T00:30:00Z', 'Mock', 'm', '{}');
                    INSERT INTO candidate_profiles(id, name, created_utc, updated_utc) VALUES ('p', 'Me', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                    PRAGMA user_version = 4;
                    """;
                await cmd.ExecuteNonQueryAsync();
            }
            SqliteConnection.ClearAllPools();

            var repo = new SqliteSessionRepository(db);
            await repo.InitializeAsync();
            Assert.NotNull(repo.PreMigrationBackupPath);
            Assert.True(File.Exists(repo.PreMigrationBackupPath));
            await using (var b = new SqliteConnection($"Data Source={repo.PreMigrationBackupPath};Mode=ReadOnly;Pooling=False"))
            {
                await b.OpenAsync();
                await using var cmd = b.CreateCommand();
                cmd.CommandText = "SELECT (SELECT user_version FROM pragma_user_version), (SELECT COUNT(*) FROM sessions);";
                await using var r = await cmd.ExecuteReaderAsync();
                await r.ReadAsync();
                Assert.Equal(4, r.GetInt32(0));
                Assert.Equal(1, r.GetInt32(1));
            }
            Assert.Single(await repo.SearchAsync(null));
            Assert.Single(await new SqliteCandidateProfileRepository(db).ListAsync());
            Assert.Equal(SessionStatus.Completed, (await new SqliteSessionLibrary(db).GetMetadataAsync("s1")).Status);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
