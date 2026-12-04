using System.Globalization;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using Microsoft.Data.Sqlite;

namespace InterviewAssistant.Storage;

/// <summary>
/// SQLite persistence for sessions, transcript segments and coaching suggestions.
/// One connection per operation (pooled by Microsoft.Data.Sqlite); WAL journal; FK cascade deletes.
/// Schema version tracked with <c>PRAGMA user_version</c>.
/// </summary>
public sealed class SqliteSessionRepository : ISessionRepository
{
    /// <summary>v1: sessions, transcript, suggestions. v2 (M3): prompt profiles + versions. v3: suggestion lifecycle. v4 (M4): knowledge, profiles, mock interviews. v5 (M5): session metadata, transcript edits, summaries.</summary>
    public const int SchemaVersion = 6;
    private readonly string _connectionString;
    private readonly string _databasePath;

    /// <summary>Set when <see cref="InitializeAsync"/> upgraded an older database (path of the pre-migration copy).</summary>
    public string? PreMigrationBackupPath { get; private set; }
    /// <summary>Sessions found unfinished at the last start-up (marked interrupted).</summary>
    public int InterruptedSessions { get; private set; }

    public SqliteSessionRepository(string databasePath)
    {
        _databasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            ForeignKeys = true,
        }.ToString();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var c = new SqliteConnection(_connectionString);
        await c.OpenAsync(ct).ConfigureAwait(false);
        return c;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await Exec(c, "PRAGMA journal_mode=WAL;", ct).ConfigureAwait(false);
        var version = Convert.ToInt32(await Scalar(c, "PRAGMA user_version;", ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
            throw new InvalidOperationException($"Database schema version {version} is newer than this application supports ({SchemaVersion}).");
        if (version is > 0 and < SchemaVersion)
        {
            // Consistent copy (SQLite backup API, WAL-safe) before upgrading. A failed migration rolls back
            // its transaction and leaves the database untouched; the copy is a second line of defence.
            PreMigrationBackupPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_databasePath))!,
                $"{Path.GetFileNameWithoutExtension(_databasePath)}.pre-v{SchemaVersion}-{DateTime.UtcNow:yyyyMMddHHmmss}.bak");
            await using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = PreMigrationBackupPath, Pooling = false }.ToString());
            await backup.OpenAsync(ct).ConfigureAwait(false);
            c.BackupDatabase(backup);
        }
        if (version < 1)
        {
            await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(c, """
                CREATE TABLE IF NOT EXISTS sessions(
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    kind INTEGER NOT NULL,
                    started_utc TEXT NOT NULL,
                    ended_utc TEXT NULL,
                    provider TEXT NOT NULL,
                    model TEXT NOT NULL,
                    language_config TEXT NOT NULL,
                    notes TEXT NOT NULL DEFAULT ''
                );
                CREATE TABLE IF NOT EXISTS transcript_segments(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    channel INTEGER NOT NULL,
                    text TEXT NOT NULL,
                    start_ms INTEGER NOT NULL,
                    end_ms INTEGER NOT NULL,
                    language INTEGER NOT NULL,
                    confidence REAL NULL,
                    utterance_id TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_segments_session ON transcript_segments(session_id, start_ms);
                CREATE TABLE IF NOT EXISTS suggestions(
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    question_id TEXT NOT NULL,
                    question TEXT NOT NULL,
                    category INTEGER NOT NULL,
                    english TEXT NOT NULL,
                    mandarin TEXT NOT NULL,
                    pinyin TEXT NOT NULL,
                    provider TEXT NOT NULL,
                    model TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    first_token_ms REAL NULL,
                    first_useful_ms REAL NULL,
                    complete_ms REAL NULL,
                    pinyin_ms REAL NULL
                );
                CREATE INDEX IF NOT EXISTS ix_suggestions_session ON suggestions(session_id, id);
                PRAGMA user_version = 1;
                """, ct, tx).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        if (version < 2)
        {
            await using var tx2 = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(c, """
                CREATE TABLE IF NOT EXISTS prompt_profiles(
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    updated_utc TEXT NOT NULL,
                    current_version INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS prompt_versions(
                    profile_id TEXT NOT NULL REFERENCES prompt_profiles(id) ON DELETE CASCADE,
                    version INTEGER NOT NULL,
                    template TEXT NOT NULL,
                    saved_utc TEXT NOT NULL,
                    note TEXT NOT NULL DEFAULT '',
                    PRIMARY KEY(profile_id, version)
                );
                PRAGMA user_version = 2;
                """, ct, tx2).ConfigureAwait(false);
            await tx2.CommitAsync(ct).ConfigureAwait(false);
        }
        if (version < 3)
        {
            // v3: suggestion lifecycle and provenance. Existing rows were only ever written on completion.
            await using var tx3 = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(c, """
                ALTER TABLE suggestions ADD COLUMN status INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE suggestions ADD COLUMN dialogue_type INTEGER NOT NULL DEFAULT 1;
                ALTER TABLE suggestions ADD COLUMN prompt_profile_id TEXT NULL;
                ALTER TABLE suggestions ADD COLUMN prompt_version INTEGER NULL;
                ALTER TABLE suggestions ADD COLUMN answer_language INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE suggestions ADD COLUMN variant TEXT NULL;
                ALTER TABLE suggestions ADD COLUMN requested_utc TEXT NULL;
                ALTER TABLE suggestions ADD COLUMN completed_utc TEXT NULL;
                ALTER TABLE suggestions ADD COLUMN input_tokens INTEGER NULL;
                ALTER TABLE suggestions ADD COLUMN output_tokens INTEGER NULL;
                ALTER TABLE suggestions ADD COLUMN cost_usd TEXT NULL;
                ALTER TABLE suggestions ADD COLUMN error TEXT NULL;
                PRAGMA user_version = 3;
                """, ct, tx3).ConfigureAwait(false);
            await tx3.CommitAsync(ct).ConfigureAwait(false);
        }
        if (version < 4)
        {
            await using var tx4 = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(c, SchemaV4.Sql, ct, tx4).ConfigureAwait(false);
            await tx4.CommitAsync(ct).ConfigureAwait(false);
        }
        if (version < 5)
        {
            await using var tx5 = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(c, SchemaV5.Sql, ct, tx5).ConfigureAwait(false);
            await tx5.CommitAsync(ct).ConfigureAwait(false);
        }
        if (version < 6)
        {
            // Live Coding: the suggested code is stored with its suggestion (additive, nullable).
            await using var tx6 = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
            // Idempotent: a database whose version number was rolled back may already have the columns.
            foreach (var column in new[] { "code", "code_language" })
            {
                await using var has = c.CreateCommand();
                has.Transaction = tx6;
                has.CommandText = "SELECT COUNT(*) FROM pragma_table_info('suggestions') WHERE name = $n;";
                has.Parameters.AddWithValue("$n", column);
                if (Convert.ToInt32(await has.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                    await Exec(c, $"ALTER TABLE suggestions ADD COLUMN {column} TEXT NULL;", ct, tx6).ConfigureAwait(false);
            }
            await Exec(c, "PRAGMA user_version = 6;", ct, tx6).ConfigureAwait(false);
            await tx6.CommitAsync(ct).ConfigureAwait(false);
        }
        // Crash recovery: a session that never ended was interrupted (the app runs as a single instance,
        // so no other process can own an open session at start-up). Recording is never resumed.
        // The end time stays empty (it is unknown); the status says why.
        var interrupted = (int)Core.Sessions.SessionStatus.Interrupted;
        InterruptedSessions = Convert.ToInt32(await Scalar(c, $"""
            SELECT COUNT(*) FROM sessions s WHERE s.ended_utc IS NULL
              AND NOT EXISTS (SELECT 1 FROM session_meta m WHERE m.session_id = s.id AND m.status = {interrupted});
            """, ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        await Exec(c, $"""
            INSERT INTO session_meta(session_id, status) SELECT id, {interrupted} FROM sessions WHERE ended_utc IS NULL
            ON CONFLICT(session_id) DO UPDATE SET status = {interrupted};
            """, ct).ConfigureAwait(false);
        // Anything still "in progress" was cut off by a crash or power loss: never report it as completed.
        await Exec(c, $"UPDATE suggestions SET status = {(int)SuggestionStatus.Interrupted} WHERE status = {(int)SuggestionStatus.InProgress};", ct).ConfigureAwait(false);
    }

    public async Task CreateSessionAsync(SessionRecord s, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO sessions(id, name, kind, started_utc, ended_utc, provider, model, language_config, notes)
            VALUES ($id, $name, $kind, $started, $ended, $provider, $model, $lang, $notes);
            """;
        cmd.Parameters.AddWithValue("$id", s.Id);
        cmd.Parameters.AddWithValue("$name", s.Name);
        cmd.Parameters.AddWithValue("$kind", (int)s.Kind);
        cmd.Parameters.AddWithValue("$started", ToDb(s.StartedUtc));
        cmd.Parameters.AddWithValue("$ended", s.EndedUtc is { } e ? ToDb(e) : DBNull.Value);
        cmd.Parameters.AddWithValue("$provider", s.ProviderName);
        cmd.Parameters.AddWithValue("$model", s.Model);
        cmd.Parameters.AddWithValue("$lang", s.LanguageConfigJson);
        cmd.Parameters.AddWithValue("$notes", s.Notes);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public Task EndSessionAsync(string sessionId, DateTimeOffset endedUtc, CancellationToken ct = default) =>
        ExecWith("UPDATE sessions SET ended_utc = $v WHERE id = $id;", sessionId, ToDb(endedUtc), ct);

    public Task RenameSessionAsync(string sessionId, string newName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newName)) throw new ArgumentException("Session name cannot be empty.", nameof(newName));
        return ExecWith("UPDATE sessions SET name = $v WHERE id = $id;", sessionId, newName.Trim(), ct);
    }

    public async Task AddSegmentAsync(StoredTranscriptSegment s, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO transcript_segments(session_id, channel, text, start_ms, end_ms, language, confidence, utterance_id)
            VALUES ($sid, $ch, $text, $start, $end, $lang, $conf, $uid);
            """;
        cmd.Parameters.AddWithValue("$sid", s.SessionId);
        cmd.Parameters.AddWithValue("$ch", (int)s.Channel);
        cmd.Parameters.AddWithValue("$text", s.Text);
        cmd.Parameters.AddWithValue("$start", (long)s.Start.TotalMilliseconds);
        cmd.Parameters.AddWithValue("$end", (long)s.End.TotalMilliseconds);
        cmd.Parameters.AddWithValue("$lang", (int)s.Language);
        cmd.Parameters.AddWithValue("$conf", s.Confidence is { } conf ? conf : DBNull.Value);
        cmd.Parameters.AddWithValue("$uid", s.UtteranceId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task AddSuggestionAsync(StoredSuggestion s, CancellationToken ct = default) => await InsertSuggestionAsync(s, ct).ConfigureAwait(false);

    public Task<long> BeginSuggestionAsync(StoredSuggestion s, CancellationToken ct = default) =>
        InsertSuggestionAsync(s with { Status = SuggestionStatus.InProgress }, ct);

    public async Task FinishSuggestionAsync(long id, StoredSuggestion s, CancellationToken ct = default)
    {
        if (id <= 0)
        {
            await InsertSuggestionAsync(s, ct).ConfigureAwait(false);
            return;
        }
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE suggestions SET english = $en, mandarin = $zh, pinyin = $py, provider = $provider, model = $model,
                first_token_ms = $ft, first_useful_ms = $fu, complete_ms = $cm, pinyin_ms = $pm, status = $status,
                completed_utc = $completed, input_tokens = $in, output_tokens = $out, cost_usd = $cost, error = $error,
                code = $code, code_language = $codelang
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        AddCommon(cmd, s);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<long> InsertSuggestionAsync(StoredSuggestion s, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO suggestions(session_id, question_id, question, category, english, mandarin, pinyin, provider, model,
                                    created_utc, first_token_ms, first_useful_ms, complete_ms, pinyin_ms,
                                    status, dialogue_type, prompt_profile_id, prompt_version, answer_language, variant,
                                    requested_utc, completed_utc, input_tokens, output_tokens, cost_usd, error, code, code_language)
            VALUES ($sid, $qid, $q, $cat, $en, $zh, $py, $provider, $model, $created, $ft, $fu, $cm, $pm,
                    $status, $dialogue, $profile, $pversion, $lang, $variant, $requested, $completed, $in, $out, $cost, $error, $code, $codelang);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$sid", s.SessionId);
        cmd.Parameters.AddWithValue("$qid", s.QuestionId);
        cmd.Parameters.AddWithValue("$q", s.Question);
        cmd.Parameters.AddWithValue("$cat", (int)s.Category);
        cmd.Parameters.AddWithValue("$created", ToDb(s.CreatedUtc));
        cmd.Parameters.AddWithValue("$dialogue", (int)s.DialogueType);
        cmd.Parameters.AddWithValue("$profile", (object?)s.PromptProfileId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pversion", (object?)s.PromptVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lang", (int)s.AnswerLanguage);
        cmd.Parameters.AddWithValue("$variant", (object?)s.Variant ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$requested", s.RequestedUtc is { } r ? ToDb(r) : DBNull.Value);
        AddCommon(cmd, s);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static void AddCommon(SqliteCommand cmd, StoredSuggestion s)
    {
        cmd.Parameters.AddWithValue("$en", s.EnglishText);
        cmd.Parameters.AddWithValue("$zh", s.MandarinText);
        cmd.Parameters.AddWithValue("$py", s.PinyinText);
        cmd.Parameters.AddWithValue("$provider", s.ProviderName);
        cmd.Parameters.AddWithValue("$model", s.Model);
        cmd.Parameters.AddWithValue("$ft", (object?)s.Metrics.FirstTokenMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fu", (object?)s.Metrics.FirstUsefulSentenceMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cm", (object?)s.Metrics.CompleteMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pm", (object?)s.Metrics.PinyinTotalMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$status", (int)s.Status);
        cmd.Parameters.AddWithValue("$completed", s.CompletedUtc is { } done ? ToDb(done) : DBNull.Value);
        cmd.Parameters.AddWithValue("$in", (object?)s.InputTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$out", (object?)s.OutputTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cost", s.EstimatedCostUsd is { } cost ? cost.ToString(CultureInfo.InvariantCulture) : DBNull.Value);
        cmd.Parameters.AddWithValue("$error", (object?)s.Error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$code", (object?)s.Code ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$codelang", (object?)s.CodeLanguage ?? DBNull.Value);
    }

    public async Task<SessionRecord?> GetSessionAsync(string sessionId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, name, kind, started_utc, ended_utc, provider, model, language_config, notes FROM sessions WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadSession(r) : null;
    }

    public async Task<IReadOnlyList<StoredTranscriptSegment>> GetSegmentsAsync(string sessionId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, session_id, channel, text, start_ms, end_ms, language, confidence, utterance_id
            FROM transcript_segments WHERE session_id = $id ORDER BY start_ms, id;
            """;
        cmd.Parameters.AddWithValue("$id", sessionId);
        var list = new List<StoredTranscriptSegment>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new StoredTranscriptSegment(r.GetInt64(0), r.GetString(1), (AudioChannel)r.GetInt32(2), r.GetString(3),
                TimeSpan.FromMilliseconds(r.GetInt64(4)), TimeSpan.FromMilliseconds(r.GetInt64(5)),
                (DetectedLanguage)r.GetInt32(6), r.IsDBNull(7) ? null : r.GetDouble(7), r.GetString(8)));
        }
        return list;
    }

    public async Task<IReadOnlyList<StoredSuggestion>> GetSuggestionsAsync(string sessionId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, session_id, question_id, question, category, english, mandarin, pinyin, provider, model, created_utc,
                   first_token_ms, first_useful_ms, complete_ms, pinyin_ms,
                   status, dialogue_type, prompt_profile_id, prompt_version, answer_language, variant,
                   requested_utc, completed_utc, input_tokens, output_tokens, cost_usd, error, code, code_language
            FROM suggestions WHERE session_id = $id ORDER BY id;
            """;
        cmd.Parameters.AddWithValue("$id", sessionId);
        var list = new List<StoredSuggestion>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            double? D(int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
            int? I(int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
            string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            list.Add(new StoredSuggestion(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), (QuestionCategory)r.GetInt32(4),
                r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9), FromDb(r.GetString(10)),
                new LatencyMetrics(D(11), D(12), D(13), D(14)))
            {
                Status = (SuggestionStatus)r.GetInt32(15),
                DialogueType = (InterviewAssistant.Core.Conversation.DialogueType)r.GetInt32(16),
                PromptProfileId = S(17),
                PromptVersion = I(18),
                AnswerLanguage = (AnswerLanguageMode)r.GetInt32(19),
                Variant = S(20),
                RequestedUtc = S(21) is { } req ? FromDb(req) : null,
                CompletedUtc = S(22) is { } done ? FromDb(done) : null,
                InputTokens = I(23),
                OutputTokens = I(24),
                EstimatedCostUsd = S(25) is { } cost ? decimal.Parse(cost, CultureInfo.InvariantCulture) : null,
                Error = S(26),
                Code = S(27),
                CodeLanguage = S(28),
            });
        }
        return list;
    }

    public async Task<IReadOnlyList<SessionSearchResult>> SearchAsync(string? query, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        var hasQuery = !string.IsNullOrWhiteSpace(query);
        cmd.CommandText = $"""
            SELECT s.id, s.name, s.kind, s.started_utc, s.ended_utc, s.provider, s.model, s.language_config, s.notes,
                   (SELECT COUNT(*) FROM transcript_segments t WHERE t.session_id = s.id),
                   (SELECT COUNT(*) FROM suggestions g WHERE g.session_id = s.id)
            FROM sessions s
            {(hasQuery ? """
            WHERE s.name LIKE $q ESCAPE '\'
               OR EXISTS (SELECT 1 FROM transcript_segments t WHERE t.session_id = s.id AND t.text LIKE $q ESCAPE '\')
               OR EXISTS (SELECT 1 FROM suggestions g WHERE g.session_id = s.id AND (g.question LIKE $q ESCAPE '\' OR g.english LIKE $q ESCAPE '\' OR g.mandarin LIKE $q ESCAPE '\'))
            """ : "")}
            ORDER BY s.started_utc DESC;
            """;
        if (hasQuery) cmd.Parameters.AddWithValue("$q", "%" + EscapeLike(query!.Trim()) + "%");
        var list = new List<SessionSearchResult>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new SessionSearchResult(ReadSession(r), r.GetInt32(9), r.GetInt32(10)));
        return list;
    }

    public async Task SaveSuggestionSourcesAsync(long suggestionId, IReadOnlyList<Core.Knowledge.KnowledgeSource> sources, CancellationToken ct = default)
    {
        if (suggestionId <= 0 || sources.Count == 0) return;
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (var src in sources)
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR REPLACE INTO suggestion_sources(suggestion_id, citation, kind, chunk_id, document_id, title, collection, location, score, trust)
                VALUES ($s, $c, 0, $chunk, $doc, $title, $coll, $loc, $score, $trust);
                """;
            cmd.Parameters.AddWithValue("$s", suggestionId);
            cmd.Parameters.AddWithValue("$c", src.Citation);
            cmd.Parameters.AddWithValue("$chunk", src.ChunkId);
            cmd.Parameters.AddWithValue("$doc", src.DocumentId);
            cmd.Parameters.AddWithValue("$title", string.IsNullOrEmpty(src.Heading) ? src.Title : $"{src.Title} › {src.Heading}");
            cmd.Parameters.AddWithValue("$coll", src.Collection);
            cmd.Parameters.AddWithValue("$loc", src.Location);
            cmd.Parameters.AddWithValue("$score", src.Score);
            cmd.Parameters.AddWithValue("$trust", (int)src.Trust);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StoredSuggestionSource>> GetSuggestionSourcesAsync(string sessionId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT s.suggestion_id, s.citation, s.chunk_id, s.document_id, s.title, s.collection, s.location, s.score, s.trust
            FROM suggestion_sources s JOIN suggestions g ON g.id = s.suggestion_id
            WHERE g.session_id = $sid ORDER BY s.suggestion_id, s.citation;
            """;
        cmd.Parameters.AddWithValue("$sid", sessionId);
        var list = new List<StoredSuggestionSource>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new StoredSuggestionSource(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.GetString(4), r.GetString(5), r.GetString(6), r.GetDouble(7), (Core.Knowledge.TrustLevel)r.GetInt32(8)));
        return list;
    }

    public async Task DeleteSessionAsync(string sessionId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM sessions WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", sessionId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM sessions WHERE started_utc < $cutoff;";
        cmd.Parameters.AddWithValue("$cutoff", ToDb(cutoffUtc));
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAllAsync(CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await Exec(c, "DELETE FROM suggestions; DELETE FROM transcript_segments; DELETE FROM sessions;", ct).ConfigureAwait(false);
        // Remove deleted content from free pages and the WAL so it is not recoverable from the file.
        await Exec(c, "PRAGMA wal_checkpoint(TRUNCATE); VACUUM;", ct).ConfigureAwait(false);
    }

    private static SessionRecord ReadSession(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), (SessionKind)r.GetInt32(2), FromDb(r.GetString(3)),
        r.IsDBNull(4) ? null : FromDb(r.GetString(4)), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8));

    // ISO-8601 UTC with fixed precision: sorts lexically and compares correctly in SQL.
    private static string ToDb(DateTimeOffset v) => v.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
    private static DateTimeOffset FromDb(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private async Task ExecWith(string sql, string id, object value, CancellationToken ct)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$v", value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task Exec(SqliteConnection c, string sql, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<object?> Scalar(SqliteConnection c, string sql, CancellationToken ct)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }
}
