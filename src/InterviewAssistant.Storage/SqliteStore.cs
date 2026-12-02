using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace InterviewAssistant.Storage;

/// <summary>Shared plumbing for the M4 repositories (same database file; schema created by <see cref="SqliteSessionRepository.InitializeAsync"/>).</summary>
public abstract class SqliteStore(string databasePath)
{
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = true,
        ForeignKeys = true,
    }.ToString();

    protected static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    protected async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var c = new SqliteConnection(_connectionString);
        await c.OpenAsync(ct).ConfigureAwait(false);
        return c;
    }

    protected static string ToDb(DateTimeOffset v) => v.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
    protected static object ToDb(DateTimeOffset? v) => v is { } x ? ToDb(x) : DBNull.Value;
    protected static DateTimeOffset FromDb(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    protected static DateTimeOffset? FromDbNullable(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : FromDb(r.GetString(i));
    protected static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    protected static object Db(string? v) => v is null ? DBNull.Value : v;
    protected static object Db(double? v) => v is { } x ? x : DBNull.Value;
    protected static object Db(int? v) => v is { } x ? x : DBNull.Value;

    protected static async Task<int> ExecAsync(SqliteConnection c, string sql, CancellationToken ct, SqliteTransaction? tx = null, params (string Name, object? Value)[] p)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    protected async Task<int> ExecAsync(string sql, CancellationToken ct, params (string Name, object? Value)[] p)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return await ExecAsync(c, sql, ct, null, p).ConfigureAwait(false);
    }

    protected async Task<List<T>> QueryAsync<T>(string sql, Func<SqliteDataReader, T> read, CancellationToken ct, params (string Name, object? Value)[] p)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        return await QueryAsync(c, sql, read, ct, null, p).ConfigureAwait(false);
    }

    protected static async Task<List<T>> QueryAsync<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> read, CancellationToken ct, SqliteTransaction? tx, params (string Name, object? Value)[] p)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        var list = new List<T>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(read(r));
        return list;
    }

    /// <summary>"$p0,$p1,…" with parameters added to the list (for IN clauses).</summary>
    protected static string InList<T>(IEnumerable<T> values, List<(string, object?)> parameters, string prefix)
    {
        var names = new List<string>();
        foreach (var v in values)
        {
            var n = $"${prefix}{names.Count}";
            names.Add(n);
            parameters.Add((n, v));
        }
        return names.Count == 0 ? "NULL" : string.Join(",", names);
    }
}
