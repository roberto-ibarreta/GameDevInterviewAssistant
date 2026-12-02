using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Profiles;
using InterviewAssistant.Storage;
using Microsoft.Data.Sqlite;

namespace UnitTests;

public class BackupTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-bak-" + Guid.NewGuid().ToString("N"));
    private string Db => Path.Combine(_dir, "sessions.db");
    private string Settings => Path.Combine(_dir, "settings.json");
    private SqliteSessionRepository _repo = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _repo = new SqliteSessionRepository(Db);
        await _repo.InitializeAsync();
        await _repo.CreateSessionAsync(new SessionRecord("s1", "Before backup", SessionKind.Live, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(5), "Mock", "m", "{}", ""));
        await _repo.AddSegmentAsync(new StoredTranscriptSegment(0, "s1", AudioChannel.Interviewer, "什么是客户端预测？", TimeSpan.Zero, TimeSpan.FromSeconds(2), DetectedLanguage.Mandarin, 0.9, "u"));
        await new SqliteCandidateProfileRepository(Db).UpsertAsync(new CandidateProfileRecord { Id = "p", Name = "Me" });
        await File.WriteAllTextAsync(Settings, """{"SchemaVersion":1,"Language":{"PinyinFormat":"ToneNumbers"}}""");
        Directory.CreateDirectory(Path.Combine(_dir, "secrets"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "secrets", "openai.bin"), "secret");
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private BackupManager Manager => new(Db, Settings);

    [Theory]
    [InlineData(null)]
    [InlineData("correct horse battery staple")]
    public async Task Backup_validates_and_previews_contents_without_credentials(string? password)
    {
        var path = Path.Combine(_dir, "b" + BackupManager.Extension);
        var manifest = await Manager.CreateAsync(path, "0.9.0-beta.1", password, null, default);
        Assert.Equal(BackupManager.FormatVersion, manifest.FormatVersion);
        Assert.False(manifest.ContainsCredentials);
        Assert.DoesNotContain(manifest.Entries, e => e.Name.Contains("secret", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(password is not null, BackupManager.IsEncrypted(path));
        var preview = await Manager.ValidateAsync(path, password, default);
        Assert.Equal("ok", preview.IntegrityCheck);
        Assert.Equal(1, preview.Counts["Sessions"]);
        Assert.Equal(1, preview.Counts["Candidate profiles"]);
        Assert.True(preview.HasSettings);
        Assert.DoesNotContain("secret", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Wrong_password_tampering_truncation_and_foreign_files_are_rejected()
    {
        var path = Path.Combine(_dir, "e" + BackupManager.Extension);
        await Manager.CreateAsync(path, "test", "pw", null, default);
        await Assert.ThrowsAsync<BackupException>(() => Manager.ValidateAsync(path, "wrong", default));
        await Assert.ThrowsAsync<BackupException>(() => Manager.ValidateAsync(path, null, default));

        var bytes = await File.ReadAllBytesAsync(path);
        var tampered = Path.Combine(_dir, "t" + BackupManager.Extension);
        bytes[bytes.Length / 2] ^= 0x5A;
        await File.WriteAllBytesAsync(tampered, bytes);
        await Assert.ThrowsAsync<BackupException>(() => Manager.ValidateAsync(tampered, "pw", default));

        var truncated = Path.Combine(_dir, "x" + BackupManager.Extension);
        await File.WriteAllBytesAsync(truncated, (await File.ReadAllBytesAsync(path))[..^100]);
        await Assert.ThrowsAsync<BackupException>(() => Manager.ValidateAsync(truncated, "pw", default));

        var foreign = Path.Combine(_dir, "f" + BackupManager.Extension);
        await File.WriteAllTextAsync(foreign, "hello");
        await Assert.ThrowsAsync<BackupException>(() => Manager.ValidateAsync(foreign, null, default));
    }

    [Fact]
    public async Task Unencrypted_backup_detects_a_damaged_entry()
    {
        var path = Path.Combine(_dir, "u" + BackupManager.Extension);
        await Manager.CreateAsync(path, "test", null, null, default);
        var bytes = await File.ReadAllBytesAsync(path);
        // Corrupt the compressed database payload (a fixed offset could land in a harmless zip header field
        // such as an entry's modification time, whose layout shifts with the manifest's timestamp).
        var offset = DbPayloadOffset(path);
        for (var i = 0; i < 16; i++) bytes[offset + i] ^= 0xFF;
        await File.WriteAllBytesAsync(path, bytes);
        await Assert.ThrowsAsync<BackupException>(() => Manager.ValidateAsync(path, null, default));
    }

    /// <summary>Offset of the middle of the sessions.db entry's compressed data inside an unencrypted backup file.</summary>
    private static long DbPayloadOffset(string backupPath)
    {
        var bytes = File.ReadAllBytes(backupPath);
        var name = System.Text.Encoding.ASCII.GetBytes("sessions.db");
        // Local file header: signature PK, name length at +26, extra length at +28, name at +30.
        for (var i = 0; i + 30 < bytes.Length; i++)
        {
            if (bytes[i] != 0x50 || bytes[i + 1] != 0x4B || bytes[i + 2] != 3 || bytes[i + 3] != 4) continue;
            int nameLen = BitConverter.ToUInt16(bytes, i + 26), extraLen = BitConverter.ToUInt16(bytes, i + 28);
            if (!bytes.AsSpan(i + 30, nameLen).SequenceEqual(name)) continue;
            var compressed = BitConverter.ToUInt32(bytes, i + 18);
            return i + 30 + nameLen + extraLen + compressed / 2;
        }
        throw new InvalidOperationException("sessions.db entry not found");
    }

    [Fact]
    public async Task Restore_replaces_data_writes_a_safety_copy_and_keeps_the_database_usable()
    {
        var backup = Path.Combine(_dir, "r" + BackupManager.Extension);
        await Manager.CreateAsync(backup, "test", "pw", null, default);
        // Change the live data after the backup.
        await _repo.CreateSessionAsync(new SessionRecord("s2", "After backup", SessionKind.Live, DateTimeOffset.UnixEpoch, null, "Mock", "m", "{}", ""));
        await File.WriteAllTextAsync(Settings, """{"SchemaVersion":1}""");

        var safety = Path.Combine(_dir, "safety" + BackupManager.Extension);
        await Manager.RestoreAsync(backup, "pw", safety, restoreSettings: true, default);

        var sessions = await new SqliteSessionRepository(Db).SearchAsync(null);
        Assert.Equal("Before backup", Assert.Single(sessions).Session.Name);
        Assert.Contains("ToneNumbers", await File.ReadAllTextAsync(Settings));
        var safetyPreview = await Manager.ValidateAsync(safety, null, default);
        Assert.Equal(2, safetyPreview.Counts["Sessions"]); // the pre-restore state is recoverable
    }

    [Fact]
    public async Task Backup_works_while_the_database_is_in_use_in_wal_mode()
    {
        await using var c = new SqliteConnection($"Data Source={Db}");
        await c.OpenAsync();
        await using (var tx = await c.BeginTransactionAsync())
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = "SELECT COUNT(*) FROM sessions;";
            await cmd.ExecuteScalarAsync();
            var path = Path.Combine(_dir, "w" + BackupManager.Extension);
            await Manager.CreateAsync(path, "test", null, null, default);
            Assert.Equal("ok", (await Manager.ValidateAsync(path, null, default)).IntegrityCheck);
        }
    }
}
