using Microsoft.Data.Sqlite;

namespace InterviewAssistant.Storage;

/// <summary>Whole-database maintenance for Milestone 4 data (explicit user actions on the Privacy page).</summary>
public sealed class SqliteDataMaintenance(string databasePath) : SqliteStore(databasePath)
{
    /// <summary>
    /// Deletes every candidate profile (with facts, projects, resume / project documents and preparation
    /// reports), job profiles, mock interviews, preparation reports, user-imported documents and custom
    /// collections, embeddings and custom terminology; then compacts the file so deleted text is not
    /// recoverable. Built-in pack documents are kept (they contain no personal data). Returns rows deleted.
    /// </summary>
    public async Task<int> DeletePersonalKnowledgeDataAsync(CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        var n = 0;
        foreach (var sql in new[]
        {
            "DELETE FROM mock_sessions;",
            "DELETE FROM preparation_reports;",
            "DELETE FROM job_profiles;",
            "DELETE FROM candidate_profiles;",
            "DELETE FROM knowledge_documents WHERE source_path NOT LIKE 'pack:%' OR collection_id IN (SELECT id FROM knowledge_collections WHERE built_in = 0);",
            "DELETE FROM knowledge_collections WHERE built_in = 0;",
            "DELETE FROM chunk_embeddings;",
            "DELETE FROM technical_terminology;",
        })
            n += await ExecAsync(c, sql, ct, tx).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        await ExecAsync(c, "PRAGMA wal_checkpoint(TRUNCATE);", ct).ConfigureAwait(false);
        await ExecAsync(c, "VACUUM;", ct).ConfigureAwait(false);
        return n;
    }

    /// <summary>Runs SQLite's integrity check (read-only). Returns "ok" or the problems found.</summary>
    public async Task<string> IntegrityCheckAsync(CancellationToken ct = default)
    {
        var rows = await QueryAsync("PRAGMA integrity_check;", r => r.GetString(0), ct).ConfigureAwait(false);
        return string.Join("; ", rows.Take(20));
    }

    /// <summary>Database file size and row counts of the main tables (Diagnostics).</summary>
    public async Task<IReadOnlyList<(string Table, long Rows)>> TableSizesAsync(CancellationToken ct = default)
    {
        var tables = await QueryAsync("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE 'knowledge_fts%' ORDER BY name;", r => r.GetString(0), ct).ConfigureAwait(false);
        var list = new List<(string, long)>();
        foreach (var t in tables)
            list.Add((t, (await QueryAsync($"SELECT COUNT(*) FROM \"{t.Replace("\"", "")}\";", r => r.GetInt64(0), ct).ConfigureAwait(false))[0]));
        return list;
    }
}
