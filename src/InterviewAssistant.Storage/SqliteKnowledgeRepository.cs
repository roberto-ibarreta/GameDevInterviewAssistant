using System.Runtime.InteropServices;
using InterviewAssistant.Core.Knowledge;
using Microsoft.Data.Sqlite;

namespace InterviewAssistant.Storage;

/// <summary>
/// Knowledge base persistence: collections, documents, chunks, the FTS5 lexical index (kept in sync by
/// triggers) and embedding vectors (float32 BLOBs, one row per chunk and embedding provider/model key).
/// </summary>
public sealed class SqliteKnowledgeRepository(string databasePath) : SqliteStore(databasePath), IKnowledgeRepository
{
    public async Task<IReadOnlyList<KnowledgeCollection>> ListCollectionsAsync(CancellationToken ct = default) =>
        await QueryAsync("SELECT id, name, description, built_in, enabled, owner, default_trust, engine, framework, created_utc, last_indexed_utc FROM knowledge_collections ORDER BY built_in DESC, name COLLATE NOCASE;",
            r => new KnowledgeCollection
            {
                Id = r.GetString(0), Name = r.GetString(1), Description = r.GetString(2), BuiltIn = r.GetInt64(3) != 0, Enabled = r.GetInt64(4) != 0,
                Owner = (KnowledgeOwner)r.GetInt32(5), DefaultTrust = (TrustLevel)r.GetInt32(6), Engine = Str(r, 7), Framework = Str(r, 8),
                CreatedUtc = FromDb(r.GetString(9)), LastIndexedUtc = FromDbNullable(r, 10),
            }, ct).ConfigureAwait(false);

    public async Task UpsertCollectionAsync(KnowledgeCollection k, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(k.Name)) throw new ArgumentException("Collection name cannot be empty.");
        await ExecAsync("""
            INSERT INTO knowledge_collections(id, name, description, built_in, enabled, owner, default_trust, engine, framework, created_utc, last_indexed_utc)
            VALUES ($id, $name, $desc, $builtin, $enabled, $owner, $trust, $engine, $fw, $created, $indexed)
            ON CONFLICT(id) DO UPDATE SET name = $name, description = $desc, enabled = $enabled, owner = $owner, default_trust = $trust,
                engine = $engine, framework = $fw, last_indexed_utc = COALESCE($indexed, last_indexed_utc);
            """, ct, ("$id", k.Id), ("$name", k.Name.Trim()), ("$desc", k.Description), ("$builtin", k.BuiltIn ? 1 : 0), ("$enabled", k.Enabled ? 1 : 0),
            ("$owner", (int)k.Owner), ("$trust", (int)k.DefaultTrust), ("$engine", k.Engine), ("$fw", k.Framework), ("$created", ToDb(k.CreatedUtc)),
            ("$indexed", ToDb(k.LastIndexedUtc))).ConfigureAwait(false);
    }

    public Task DeleteCollectionAsync(string collectionId, CancellationToken ct = default) =>
        ExecAsync("DELETE FROM knowledge_collections WHERE id = $id;", ct, ("$id", collectionId));

    public async Task<CollectionStats> GetStatsAsync(string collectionId, CancellationToken ct = default)
    {
        var rows = await QueryAsync("""
            SELECT COUNT(*), COALESCE(SUM(chunk_count), 0), COALESCE(SUM(text_chars), 0), COALESCE(SUM(CASE WHEN status IN (2, 3) THEN 1 ELSE 0 END), 0), MAX(imported_utc),
                (SELECT COUNT(DISTINCT e.chunk_id) FROM chunk_embeddings e JOIN knowledge_chunks c ON c.id = e.chunk_id JOIN knowledge_documents d2 ON d2.id = c.document_id WHERE d2.collection_id = $id)
            FROM knowledge_documents WHERE collection_id = $id;
            """, r => new CollectionStats(r.GetInt32(0), r.GetInt32(1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(5), FromDbNullable(r, 4)), ct, ("$id", collectionId)).ConfigureAwait(false);
        return rows[0];
    }

    private const string DocumentColumns = """
        id, collection_id, title, source_path, source_url, category, content_hash, file_size, imported_utc, modified_utc, version, source_type,
        language, license, status, warnings, owner, trust, engine, framework, chunk_count, text_chars, profile_id
        """;

    private static KnowledgeDocument ReadDocument(SqliteDataReader r) => new()
    {
        Id = r.GetString(0), CollectionId = r.GetString(1), Title = r.GetString(2), SourcePath = r.GetString(3), SourceUrl = Str(r, 4),
        Category = r.GetString(5), ContentHash = r.GetString(6), FileSize = r.GetInt64(7), ImportedUtc = FromDb(r.GetString(8)), ModifiedUtc = FromDbNullable(r, 9),
        Version = Str(r, 10), SourceType = r.GetString(11), Language = r.GetString(12), License = Str(r, 13), Status = (DocumentStatus)r.GetInt32(14),
        Warnings = r.GetString(15), Owner = (KnowledgeOwner)r.GetInt32(16), Trust = (TrustLevel)r.GetInt32(17), Engine = Str(r, 18), Framework = Str(r, 19),
        ChunkCount = r.GetInt32(20), TextChars = r.GetInt64(21), ProfileId = Str(r, 22),
    };

    public async Task<IReadOnlyList<KnowledgeDocument>> ListDocumentsAsync(string collectionId, CancellationToken ct = default) =>
        await QueryAsync($"SELECT {DocumentColumns} FROM knowledge_documents WHERE collection_id = $c ORDER BY title COLLATE NOCASE;", ReadDocument, ct, ("$c", collectionId)).ConfigureAwait(false);

    /// <summary>Documents owned by a candidate profile (resume, project files).</summary>
    public async Task<IReadOnlyList<KnowledgeDocument>> ListProfileDocumentsAsync(string profileId, CancellationToken ct = default) =>
        await QueryAsync($"SELECT {DocumentColumns} FROM knowledge_documents WHERE profile_id = $p ORDER BY imported_utc DESC;", ReadDocument, ct, ("$p", profileId)).ConfigureAwait(false);

    public async Task<KnowledgeDocument?> GetDocumentAsync(string documentId, CancellationToken ct = default) =>
        (await QueryAsync($"SELECT {DocumentColumns} FROM knowledge_documents WHERE id = $id;", ReadDocument, ct, ("$id", documentId)).ConfigureAwait(false)).FirstOrDefault();

    public async Task<KnowledgeDocument?> FindByHashAsync(string collectionId, string contentHash, CancellationToken ct = default) =>
        (await QueryAsync($"SELECT {DocumentColumns} FROM knowledge_documents WHERE collection_id = $c AND content_hash = $h AND status = 1 LIMIT 1;", ReadDocument, ct,
            ("$c", collectionId), ("$h", contentHash)).ConfigureAwait(false)).FirstOrDefault();

    public async Task<KnowledgeDocument?> FindBySourcePathAsync(string collectionId, string sourcePath, CancellationToken ct = default) =>
        sourcePath.Length == 0 ? null :
        (await QueryAsync($"SELECT {DocumentColumns} FROM knowledge_documents WHERE collection_id = $c AND source_path = $p COLLATE NOCASE LIMIT 1;", ReadDocument, ct,
            ("$c", collectionId), ("$p", sourcePath)).ConfigureAwait(false)).FirstOrDefault();

    public async Task SaveDocumentAsync(KnowledgeDocument d, IReadOnlyList<KnowledgeChunk> chunks, string? sectionsJson = null, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        await ExecAsync(c, $"""
            INSERT INTO knowledge_documents({DocumentColumns}, sections)
            VALUES ($id, $c, $title, $path, $url, $cat, $hash, $size, $imported, $modified, $ver, $type, $lang, $lic, $status, $warn, $owner, $trust, $engine, $fw, $chunks, $chars, $profile, $sections)
            ON CONFLICT(id) DO UPDATE SET title = $title, source_path = $path, source_url = $url, category = $cat, content_hash = $hash, file_size = $size,
                imported_utc = $imported, modified_utc = $modified, version = $ver, source_type = $type, language = $lang, license = $lic, status = $status,
                warnings = $warn, owner = $owner, trust = $trust, engine = $engine, framework = $fw, chunk_count = $chunks, text_chars = $chars,
                profile_id = $profile, sections = COALESCE($sections, sections);
            """, ct, tx,
            ("$id", d.Id), ("$c", d.CollectionId), ("$title", d.Title), ("$path", d.SourcePath), ("$url", d.SourceUrl), ("$cat", d.Category), ("$hash", d.ContentHash),
            ("$size", d.FileSize), ("$imported", ToDb(d.ImportedUtc)), ("$modified", ToDb(d.ModifiedUtc)), ("$ver", d.Version), ("$type", d.SourceType),
            ("$lang", d.Language), ("$lic", d.License), ("$status", (int)d.Status), ("$warn", d.Warnings), ("$owner", (int)d.Owner), ("$trust", (int)d.Trust),
            ("$engine", d.Engine), ("$fw", d.Framework), ("$chunks", chunks.Count), ("$chars", d.TextChars), ("$profile", d.ProfileId), ("$sections", sectionsJson)).ConfigureAwait(false);

        // Old chunks go first: the delete trigger removes their FTS rows; embeddings cascade.
        await ExecAsync(c, "DELETE FROM knowledge_chunks WHERE document_id = $id;", ct, tx, ("$id", d.Id)).ConfigureAwait(false);
        await using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO knowledge_chunks(document_id, sequence, heading, text, normalized, location, token_estimate, content_hash)
                VALUES ($d, $seq, $heading, $text, $norm, $loc, $tokens, $hash);
                """;
            var pd = cmd.Parameters.Add("$d", SqliteType.Text);
            var pseq = cmd.Parameters.Add("$seq", SqliteType.Integer);
            var ph = cmd.Parameters.Add("$heading", SqliteType.Text);
            var pt = cmd.Parameters.Add("$text", SqliteType.Text);
            var pn = cmd.Parameters.Add("$norm", SqliteType.Text);
            var pl = cmd.Parameters.Add("$loc", SqliteType.Text);
            var ptok = cmd.Parameters.Add("$tokens", SqliteType.Integer);
            var phash = cmd.Parameters.Add("$hash", SqliteType.Text);
            foreach (var ch in chunks)
            {
                pd.Value = d.Id; pseq.Value = ch.Sequence; ph.Value = ch.Heading; pt.Value = ch.Text; pn.Value = ch.Normalized;
                pl.Value = ch.Location; ptok.Value = ch.TokenEstimate; phash.Value = ch.ContentHash;
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
        await ExecAsync(c, "UPDATE knowledge_collections SET last_indexed_utc = $t WHERE id = $c;", ct, tx, ("$t", ToDb(DateTimeOffset.UtcNow)), ("$c", d.CollectionId)).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<string?> GetDocumentSectionsAsync(string documentId, CancellationToken ct = default) =>
        (await QueryAsync("SELECT sections FROM knowledge_documents WHERE id = $id;", r => Str(r, 0), ct, ("$id", documentId)).ConfigureAwait(false)).FirstOrDefault();

    public Task UpdateDocumentStatusAsync(string documentId, DocumentStatus status, string warnings, CancellationToken ct = default) =>
        ExecAsync("UPDATE knowledge_documents SET status = $s, warnings = $w WHERE id = $id;", ct, ("$s", (int)status), ("$w", warnings), ("$id", documentId));

    public Task DeleteDocumentAsync(string documentId, CancellationToken ct = default) =>
        ExecAsync("DELETE FROM knowledge_documents WHERE id = $id;", ct, ("$id", documentId));

    private const string ChunkColumns = "id, document_id, sequence, heading, text, normalized, location, token_estimate, content_hash";

    private static KnowledgeChunk ReadChunk(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0), DocumentId = r.GetString(1), Sequence = r.GetInt32(2), Heading = r.GetString(3), Text = r.GetString(4),
        Normalized = r.GetString(5), Location = r.GetString(6), TokenEstimate = r.GetInt32(7), ContentHash = r.GetString(8),
    };

    public async Task<IReadOnlyList<KnowledgeChunk>> GetChunksAsync(string documentId, CancellationToken ct = default) =>
        await QueryAsync($"SELECT {ChunkColumns} FROM knowledge_chunks WHERE document_id = $d ORDER BY sequence;", ReadChunk, ct, ("$d", documentId)).ConfigureAwait(false);

    public async Task<IReadOnlyList<KnowledgeChunk>> GetChunksByIdAsync(IReadOnlyCollection<long> chunkIds, CancellationToken ct = default)
    {
        if (chunkIds.Count == 0) return [];
        var p = new List<(string, object?)>();
        var list = InList(chunkIds, p, "c");
        return await QueryAsync($"SELECT {ChunkColumns} FROM knowledge_chunks WHERE id IN ({list});", ReadChunk, ct, [.. p]).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LexicalHit>> SearchLexicalAsync(string ftsQuery, IReadOnlyCollection<string> collectionIds, int limit, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ftsQuery) || collectionIds.Count == 0) return [];
        var p = new List<(string, object?)> { ("$q", ftsQuery), ("$n", limit) };
        var list = InList(collectionIds, p, "k");
        // bm25() is lower-is-better; negate so higher = better.
        return await QueryAsync($"""
            SELECT f.rowid, -bm25(knowledge_fts) AS score
            FROM knowledge_fts f
            JOIN knowledge_chunks c ON c.id = f.rowid
            JOIN knowledge_documents d ON d.id = c.document_id
            JOIN knowledge_collections k ON k.id = d.collection_id
            WHERE knowledge_fts MATCH $q AND k.enabled = 1 AND d.status = 1 AND d.collection_id IN ({list})
            ORDER BY score DESC LIMIT $n;
            """, r => new LexicalHit(r.GetInt64(0), r.GetDouble(1)), ct, [.. p]).ConfigureAwait(false);
    }

    public async Task SaveEmbeddingsAsync(string providerKey, IReadOnlyList<(long ChunkId, float[] Vector)> vectors, CancellationToken ct = default)
    {
        if (vectors.Count == 0) return;
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO chunk_embeddings(chunk_id, provider_key, dims, vector) VALUES ($c, $k, $d, $v);";
        var pc = cmd.Parameters.Add("$c", SqliteType.Integer);
        cmd.Parameters.AddWithValue("$k", providerKey);
        var pd = cmd.Parameters.Add("$d", SqliteType.Integer);
        var pv = cmd.Parameters.Add("$v", SqliteType.Blob);
        foreach (var (id, vector) in vectors)
        {
            pc.Value = id;
            pd.Value = vector.Length;
            pv.Value = MemoryMarshal.AsBytes(vector.AsSpan()).ToArray();
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(long ChunkId, float[] Vector)>> GetEmbeddingsAsync(string providerKey, IReadOnlyCollection<string> collectionIds, CancellationToken ct = default)
    {
        if (collectionIds.Count == 0) return [];
        var p = new List<(string, object?)> { ("$k", providerKey) };
        var list = InList(collectionIds, p, "k");
        return await QueryAsync($"""
            SELECT e.chunk_id, e.vector FROM chunk_embeddings e
            JOIN knowledge_chunks c ON c.id = e.chunk_id
            JOIN knowledge_documents d ON d.id = c.document_id
            JOIN knowledge_collections k ON k.id = d.collection_id
            WHERE e.provider_key = $k AND k.enabled = 1 AND d.status = 1 AND d.collection_id IN ({list});
            """, r => (r.GetInt64(0), MemoryMarshal.Cast<byte, float>((byte[])r.GetValue(1)).ToArray()), ct, [.. p]).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<long>> GetChunkIdsWithoutEmbeddingAsync(string providerKey, IReadOnlyCollection<string> collectionIds, int limit, CancellationToken ct = default)
    {
        if (collectionIds.Count == 0) return [];
        var p = new List<(string, object?)> { ("$k", providerKey), ("$n", limit) };
        var list = InList(collectionIds, p, "k");
        return await QueryAsync($"""
            SELECT c.id FROM knowledge_chunks c
            JOIN knowledge_documents d ON d.id = c.document_id
            WHERE d.collection_id IN ({list}) AND d.status = 1
              AND NOT EXISTS (SELECT 1 FROM chunk_embeddings e WHERE e.chunk_id = c.id AND e.provider_key = $k)
            ORDER BY c.id LIMIT $n;
            """, r => r.GetInt64(0), ct, [.. p]).ConfigureAwait(false);
    }

    public Task ClearEmbeddingsAsync(CancellationToken ct = default) => ExecAsync("DELETE FROM chunk_embeddings;", ct);

    public async Task<(int Documents, int Chunks, long Bytes, int Failed, int Embeddings)> GetTotalsAsync(CancellationToken ct = default)
    {
        var rows = await QueryAsync("""
            SELECT (SELECT COUNT(*) FROM knowledge_documents), (SELECT COUNT(*) FROM knowledge_chunks), (SELECT COALESCE(SUM(file_size), 0) FROM knowledge_documents),
                   (SELECT COUNT(*) FROM knowledge_documents WHERE status IN (2, 3)), (SELECT COUNT(*) FROM chunk_embeddings);
            """, r => (r.GetInt32(0), r.GetInt32(1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(4)), ct).ConfigureAwait(false);
        return rows[0];
    }

    /// <summary>User terminology entries (built-ins live in code).</summary>
    public async Task<IReadOnlyList<TermEntry>> GetUserTermsAsync(CancellationToken ct = default) =>
        await QueryAsync("SELECT english, mandarin, synonyms, domain FROM technical_terminology ORDER BY english COLLATE NOCASE;",
            r => new TermEntry(r.GetString(0), r.GetString(1), r.GetString(2).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), r.GetString(3), BuiltIn: false), ct).ConfigureAwait(false);

    public async Task ReplaceUserTermsAsync(IReadOnlyList<TermEntry> terms, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        await ExecAsync(c, "DELETE FROM technical_terminology;", ct, tx).ConfigureAwait(false);
        foreach (var t in terms.Where(t => !string.IsNullOrWhiteSpace(t.English)))
            await ExecAsync(c, "INSERT INTO technical_terminology(id, english, mandarin, synonyms, domain, updated_utc) VALUES ($id, $e, $m, $s, $d, $u);", ct, tx,
                ("$id", Guid.NewGuid().ToString("N")), ("$e", t.English.Trim()), ("$m", t.Mandarin.Trim()), ("$s", string.Join("|", t.Synonyms)), ("$d", t.Domain),
                ("$u", ToDb(DateTimeOffset.UtcNow))).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }
}
