using System.Globalization;
using InterviewAssistant.Core.Prompting;
using Microsoft.Data.Sqlite;

namespace InterviewAssistant.Storage;

/// <summary>
/// Prompt profiles in the sessions database (schema v2; tables created by
/// <see cref="SqliteSessionRepository.InitializeAsync"/>). Versions are append-only.
/// </summary>
public sealed class SqlitePromptProfileRepository(string databasePath, TimeProvider? time = null) : IPromptProfileRepository
{
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = true,
        ForeignKeys = true,
    }.ToString();

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var c = new SqliteConnection(_connectionString);
        await c.OpenAsync(ct).ConfigureAwait(false);
        return c;
    }

    private static string ToDb(DateTimeOffset v) => v.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
    private static DateTimeOffset FromDb(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private const string SelectProfile = """
        SELECT p.id, p.name, p.created_utc, p.updated_utc, p.current_version, v.template
        FROM prompt_profiles p JOIN prompt_versions v ON v.profile_id = p.id AND v.version = p.current_version
        """;

    private static PromptProfile Read(SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), FromDb(r.GetString(2)), FromDb(r.GetString(3)), r.GetInt32(4), r.GetString(5));

    public async Task<IReadOnlyList<PromptProfile>> ListAsync(CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = SelectProfile + " ORDER BY p.name COLLATE NOCASE;";
        var list = new List<PromptProfile>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    public async Task<PromptProfile?> GetAsync(string id, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return await GetAsync(c, id, ct).ConfigureAwait(false);
    }

    private static async Task<PromptProfile?> GetAsync(SqliteConnection c, string id, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = SelectProfile + " WHERE p.id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    public Task<PromptProfile> CreateAsync(string name, string template, string note, CancellationToken ct = default) =>
        CreateCoreAsync(Guid.NewGuid().ToString("N"), name, template, note, ct);

    public async Task<PromptProfile?> CreateWithIdAsync(string id, string name, string template, string note, CancellationToken ct = default)
    {
        if (await GetAsync(id, ct).ConfigureAwait(false) is not null) return null; // never overwrite (it may have been edited)
        return await CreateCoreAsync(id, name, template, note, ct).ConfigureAwait(false);
    }

    private async Task<PromptProfile> CreateCoreAsync(string id, string name, string template, string note, CancellationToken ct)
    {
        name = PromptProfileExchange.ValidateName(name);
        template = PromptProfileExchange.ValidateTemplate(template);
        var now = ToDb(_time.GetUtcNow());
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO prompt_profiles(id, name, created_utc, updated_utc, current_version) VALUES ($id, $name, $now, $now, 1);
                INSERT INTO prompt_versions(profile_id, version, template, saved_utc, note) VALUES ($id, 1, $t, $now, $note);
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$t", template);
            cmd.Parameters.AddWithValue("$note", note ?? "");
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return (await GetAsync(c, id, ct).ConfigureAwait(false))!;
    }

    public async Task<PromptProfile> SaveVersionAsync(string id, string template, string note, CancellationToken ct = default)
    {
        template = PromptProfileExchange.ValidateTemplate(template);
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        var current = await GetAsync(c, id, ct, tx).ConfigureAwait(false) ?? throw new KeyNotFoundException($"Prompt profile {id} not found.");
        if (current.Template == template)
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            return current;
        }
        var next = current.CurrentVersion + 1;
        var now = ToDb(_time.GetUtcNow());
        await using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO prompt_versions(profile_id, version, template, saved_utc, note) VALUES ($id, $v, $t, $now, $note);
                UPDATE prompt_profiles SET current_version = $v, updated_utc = $now WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$v", next);
            cmd.Parameters.AddWithValue("$t", template);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$note", note ?? "");
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return (await GetAsync(c, id, ct).ConfigureAwait(false))!;
    }

    public async Task RenameAsync(string id, string newName, CancellationToken ct = default)
    {
        newName = PromptProfileExchange.ValidateName(newName);
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE prompt_profiles SET name = $n, updated_utc = $now WHERE id = $id;";
        cmd.Parameters.AddWithValue("$n", newName);
        cmd.Parameters.AddWithValue("$now", ToDb(_time.GetUtcNow()));
        cmd.Parameters.AddWithValue("$id", id);
        if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0) throw new KeyNotFoundException($"Prompt profile {id} not found.");
    }

    public async Task<PromptProfile> DuplicateAsync(string id, string newName, CancellationToken ct = default)
    {
        var source = await GetAsync(id, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException($"Prompt profile {id} not found.");
        return await CreateAsync(newName, source.Template, $"Duplicated from '{source.Name}' v{source.CurrentVersion}", ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM prompt_profiles WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PromptVersion>> GetVersionsAsync(string id, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT profile_id, version, template, saved_utc, note FROM prompt_versions WHERE profile_id = $id ORDER BY version DESC;";
        cmd.Parameters.AddWithValue("$id", id);
        var list = new List<PromptVersion>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new PromptVersion(r.GetString(0), r.GetInt32(1), r.GetString(2), FromDb(r.GetString(3)), r.GetString(4)));
        return list;
    }

    public async Task<PromptProfile> RestoreVersionAsync(string id, int version, CancellationToken ct = default)
    {
        var versions = await GetVersionsAsync(id, ct).ConfigureAwait(false);
        var old = versions.FirstOrDefault(v => v.Version == version) ?? throw new KeyNotFoundException($"Version {version} not found.");
        return await SaveVersionAsync(id, old.Template, $"Restored from v{version}", ct).ConfigureAwait(false);
    }
}
