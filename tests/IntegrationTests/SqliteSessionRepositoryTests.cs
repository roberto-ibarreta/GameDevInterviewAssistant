using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Storage;
using Microsoft.Data.Sqlite;

namespace IntegrationTests;

public class SqliteSessionRepositoryTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-it-" + Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_dir, "sessions.db");
    private SqliteSessionRepository _repo = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _repo = new SqliteSessionRepository(DbPath);
        await _repo.InitializeAsync();
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private static SessionRecord Session(string id, string name, DateTimeOffset started) =>
        new(id, name, SessionKind.Practice, started, null, "Mock", "mock-1", "{}", "");

    private static StoredTranscriptSegment Seg(string sid, string text, AudioChannel ch = AudioChannel.Interviewer, int startMs = 0) =>
        new(0, sid, ch, text, TimeSpan.FromMilliseconds(startMs), TimeSpan.FromMilliseconds(startMs + 900), DetectedLanguage.English, 0.9, Guid.NewGuid().ToString());

    [Fact]
    public async Task Initialize_is_idempotent_and_sets_schema_version()
    {
        await _repo.InitializeAsync();
        await using var c = new SqliteConnection($"Data Source={DbPath}");
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(SqliteSessionRepository.SchemaVersion, Convert.ToInt32(await cmd.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task Stores_and_reads_back_session_transcript_and_suggestions()
    {
        var started = new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);
        await _repo.CreateSessionAsync(Session("s1", "Unity mock", started));
        await _repo.AddSegmentAsync(Seg("s1", "What is a ScriptableObject?", startMs: 1000));
        await _repo.AddSegmentAsync(Seg("s1", "我觉得可以用对象池。", AudioChannel.Candidate, 3000) with { Language = DetectedLanguage.Mandarin, Confidence = null });
        await _repo.AddSuggestionAsync(new StoredSuggestion(0, "s1", "q1", "What is a ScriptableObject?", QuestionCategory.Technical,
            "A data asset.", "一种数据资源。", "yì zhǒng shù jù zī yuán.", "Mock", "mock-1", started.AddSeconds(5), new LatencyMetrics(120, 400, 900, 3.5)));
        await _repo.EndSessionAsync("s1", started.AddMinutes(30));

        var s = await _repo.GetSessionAsync("s1");
        Assert.NotNull(s);
        Assert.Equal("Unity mock", s!.Name);
        Assert.Equal(started, s.StartedUtc);
        Assert.Equal(TimeSpan.FromMinutes(30), s.Duration);

        var segs = await _repo.GetSegmentsAsync("s1");
        Assert.Equal(2, segs.Count);
        Assert.Equal(AudioChannel.Interviewer, segs[0].Channel);
        Assert.Equal(AudioChannel.Candidate, segs[1].Channel);
        Assert.Equal(DetectedLanguage.Mandarin, segs[1].Language);
        Assert.Null(segs[1].Confidence);
        Assert.Equal("我觉得可以用对象池。", segs[1].Text);

        var sug = Assert.Single(await _repo.GetSuggestionsAsync("s1"));
        Assert.Equal("一种数据资源。", sug.MandarinText);
        Assert.Equal(new LatencyMetrics(120, 400, 900, 3.5), sug.Metrics);
        Assert.Equal(QuestionCategory.Technical, sug.Category);
    }

    [Fact]
    public async Task Search_matches_name_transcript_and_suggestions_and_escapes_wildcards()
    {
        var t = DateTimeOffset.UtcNow;
        await _repo.CreateSessionAsync(Session("a", "Godot interview", t.AddHours(-2)));
        await _repo.CreateSessionAsync(Session("b", "Practice 100%", t.AddHours(-1)));
        await _repo.CreateSessionAsync(Session("c", "Networking", t));
        await _repo.AddSegmentAsync(Seg("c", "Explain lag compensation"));

        Assert.Equal(["c", "b", "a"], (await _repo.SearchAsync(null)).Select(r => r.Session.Id)); // newest first
        Assert.Equal("a", Assert.Single(await _repo.SearchAsync("godot")).Session.Id);
        Assert.Equal("c", Assert.Single(await _repo.SearchAsync("lag comp")).Session.Id);
        Assert.Equal("b", Assert.Single(await _repo.SearchAsync("100%")).Session.Id);
        Assert.Empty(await _repo.SearchAsync("%_%x"));
        Assert.Equal(1, (await _repo.SearchAsync("Networking")).Single().SegmentCount);
    }

    [Fact]
    public async Task Rename_validates_and_updates()
    {
        await _repo.CreateSessionAsync(Session("r", "old", DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<ArgumentException>(() => _repo.RenameSessionAsync("r", "  "));
        await _repo.RenameSessionAsync("r", "  New name ");
        Assert.Equal("New name", (await _repo.GetSessionAsync("r"))!.Name);
    }

    [Fact]
    public async Task Delete_cascades_to_segments_and_suggestions()
    {
        await _repo.CreateSessionAsync(Session("d", "x", DateTimeOffset.UtcNow));
        await _repo.AddSegmentAsync(Seg("d", "hello"));
        await _repo.DeleteSessionAsync("d");
        Assert.Null(await _repo.GetSessionAsync("d"));
        Assert.Empty(await _repo.GetSegmentsAsync("d"));
    }

    [Fact]
    public async Task Retention_purge_removes_only_old_sessions()
    {
        var now = DateTimeOffset.UtcNow;
        await _repo.CreateSessionAsync(Session("old", "old", now.AddDays(-40)));
        await _repo.CreateSessionAsync(Session("new", "new", now.AddDays(-1)));
        Assert.Equal(1, await _repo.PurgeOlderThanAsync(now.AddDays(-30)));
        Assert.Null(await _repo.GetSessionAsync("old"));
        Assert.NotNull(await _repo.GetSessionAsync("new"));
    }

    [Fact]
    public async Task Delete_all_removes_content_from_database_files()
    {
        const string marker = "UNIQUE-SENSITIVE-MARKER-7731";
        await _repo.CreateSessionAsync(Session("z", "z", DateTimeOffset.UtcNow));
        for (var i = 0; i < 50; i++) await _repo.AddSegmentAsync(Seg("z", $"{marker} {i}"));
        await _repo.DeleteAllAsync();

        Assert.Empty(await _repo.SearchAsync(null));
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(_dir, "sessions.db*"))
        {
            var bytes = await File.ReadAllBytesAsync(file);
            Assert.DoesNotContain(marker, System.Text.Encoding.UTF8.GetString(bytes));
        }
    }

    [Fact]
    public async Task Newer_schema_version_is_rejected()
    {
        await using (var c = new SqliteConnection($"Data Source={DbPath}"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 99;";
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repo.InitializeAsync());
    }
}
