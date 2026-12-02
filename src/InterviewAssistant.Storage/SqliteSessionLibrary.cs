using System.Text.Json;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using Microsoft.Data.Sqlite;

namespace InterviewAssistant.Storage;

/// <summary>
/// Session list queries (paged; only session-level columns and counts are loaded), metadata, transcript
/// corrections and summaries (schema v5). Original transcript rows are never updated here.
/// </summary>
public sealed class SqliteSessionLibrary(string databasePath) : SqliteStore(databasePath), ISessionLibrary
{
    private static string Esc(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static SessionMetadata ReadMeta(SqliteDataReader r, int o, string sessionId) => new()
    {
        SessionId = sessionId,
        Favorite = !r.IsDBNull(o) && r.GetInt64(o) != 0,
        Tags = SplitList(Str(r, o + 1)),
        CandidateProfileId = Str(r, o + 2),
        JobProfileId = Str(r, o + 3),
        Company = Str(r, o + 4) ?? "",
        Role = Str(r, o + 5) ?? "",
        Status = r.IsDBNull(o + 6) ? SessionStatus.Completed : (SessionStatus)r.GetInt32(o + 6),
        Topics = SplitList(Str(r, o + 7)),
    };

    private static IReadOnlyList<string> SplitList(string? s) =>
        string.IsNullOrWhiteSpace(s) ? [] : s.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string JoinList(IEnumerable<string> items) =>
        string.Join("|", items.Select(i => i.Replace("|", "/").Trim()).Where(i => i.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));

    public async Task<SessionPage> QueryAsync(SessionQuery q, CancellationToken ct = default)
    {
        var where = new List<string>();
        var p = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(q.Text))
        {
            where.Add("""
                (s.name LIKE $q ESCAPE '\' OR m.company LIKE $q ESCAPE '\' OR m.role LIKE $q ESCAPE '\' OR m.topics LIKE $q ESCAPE '\' OR m.tags LIKE $q ESCAPE '\'
                 OR EXISTS (SELECT 1 FROM transcript_segments t WHERE t.session_id = s.id AND t.text LIKE $q ESCAPE '\')
                 OR EXISTS (SELECT 1 FROM transcript_edits e WHERE e.session_id = s.id AND e.text LIKE $q ESCAPE '\')
                 OR EXISTS (SELECT 1 FROM suggestions g WHERE g.session_id = s.id AND (g.question LIKE $q ESCAPE '\' OR g.english LIKE $q ESCAPE '\' OR g.mandarin LIKE $q ESCAPE '\')))
                """);
            p.Add(("$q", "%" + Esc(q.Text.Trim()) + "%"));
        }
        if (q.CandidateProfileId is not null) { where.Add("m.candidate_profile_id = $cand"); p.Add(("$cand", q.CandidateProfileId)); }
        if (q.JobProfileId is not null) { where.Add("m.job_profile_id = $job"); p.Add(("$job", q.JobProfileId)); }
        if (q.Language is { } lang) { where.Add("EXISTS (SELECT 1 FROM transcript_segments t WHERE t.session_id = s.id AND t.language = $lang)"); p.Add(("$lang", (int)lang)); }
        if (q.FromUtc is { } from) { where.Add("s.started_utc >= $from"); p.Add(("$from", ToDb(from))); }
        if (q.ToUtc is { } to) { where.Add("s.started_utc <= $to"); p.Add(("$to", ToDb(to))); }
        if (q.Kind is { } kind) { where.Add("s.kind = $kind"); p.Add(("$kind", (int)kind)); }
        if (q.FavoritesOnly) where.Add("m.favorite = 1");
        if (!string.IsNullOrWhiteSpace(q.Tag)) { where.Add("('|' || m.tags || '|') LIKE $tag ESCAPE '\\'"); p.Add(("$tag", "%|" + Esc(q.Tag.Trim()) + "|%")); }
        var filter = where.Count == 0 ? "" : "WHERE " + string.Join(" AND ", where);
        // Duration ordering uses julianday on the ISO timestamps; unfinished sessions sort as 0.
        var order = q.Sort switch
        {
            SessionSort.Oldest => "s.started_utc ASC",
            SessionSort.Longest => "COALESCE(julianday(s.ended_utc) - julianday(s.started_utc), 0) DESC, s.started_utc DESC",
            SessionSort.Shortest => "COALESCE(julianday(s.ended_utc) - julianday(s.started_utc), 0) ASC, s.started_utc DESC",
            _ => "s.started_utc DESC",
        };
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var total = (await QueryAsync(c, $"SELECT COUNT(*) FROM sessions s LEFT JOIN session_meta m ON m.session_id = s.id {filter};", r => r.GetInt32(0), ct, null, [.. p]).ConfigureAwait(false))[0];
        p.Add(("$take", Math.Clamp(q.Take, 1, 500)));
        p.Add(("$skip", Math.Max(0, q.Skip)));
        var items = await QueryAsync(c, $"""
            SELECT s.id, s.name, s.kind, s.started_utc, s.ended_utc, s.provider, s.model, s.language_config, s.notes,
                   m.favorite, m.tags, m.candidate_profile_id, m.job_profile_id, m.company, m.role, m.status, m.topics,
                   (SELECT COUNT(*) FROM transcript_segments t WHERE t.session_id = s.id),
                   (SELECT COUNT(*) FROM suggestions g WHERE g.session_id = s.id)
            FROM sessions s LEFT JOIN session_meta m ON m.session_id = s.id
            {filter} ORDER BY {order} LIMIT $take OFFSET $skip;
            """, r =>
            {
                var session = new SessionRecord(r.GetString(0), r.GetString(1), (SessionKind)r.GetInt32(2), FromDb(r.GetString(3)), FromDbNullable(r, 4),
                    r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8));
                return new SessionListItem(session, ReadMeta(r, 9, session.Id), r.GetInt32(17), r.GetInt32(18));
            }, ct, null, [.. p]).ConfigureAwait(false);
        return new SessionPage(items, total);
    }

    public async Task<SessionMetadata> GetMetadataAsync(string sessionId, CancellationToken ct = default)
    {
        var rows = await QueryAsync("SELECT favorite, tags, candidate_profile_id, job_profile_id, company, role, status, topics FROM session_meta WHERE session_id = $id;",
            r => ReadMeta(r, 0, sessionId), ct, ("$id", sessionId)).ConfigureAwait(false);
        return rows.FirstOrDefault() ?? new SessionMetadata { SessionId = sessionId };
    }

    public Task SaveMetadataAsync(SessionMetadata m, CancellationToken ct = default) =>
        ExecAsync("""
            INSERT INTO session_meta(session_id, favorite, tags, candidate_profile_id, job_profile_id, company, role, status, topics)
            VALUES ($id, $fav, $tags, $cand, $job, $company, $role, $status, $topics)
            ON CONFLICT(session_id) DO UPDATE SET favorite = $fav, tags = $tags, candidate_profile_id = $cand, job_profile_id = $job,
                company = $company, role = $role, status = $status, topics = $topics;
            """, ct, ("$id", m.SessionId), ("$fav", m.Favorite ? 1 : 0), ("$tags", JoinList(m.Tags)), ("$cand", m.CandidateProfileId), ("$job", m.JobProfileId),
            ("$company", m.Company.Trim()), ("$role", m.Role.Trim()), ("$status", (int)m.Status), ("$topics", JoinList(m.Topics)));

    public async Task<IReadOnlyList<string>> AllTagsAsync(CancellationToken ct = default) =>
        (await QueryAsync("SELECT tags FROM session_meta WHERE tags <> '';", r => r.GetString(0), ct).ConfigureAwait(false))
        .SelectMany(SplitList).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public async Task<IReadOnlyList<TranscriptLine>> GetTranscriptAsync(string sessionId, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var originals = await QueryAsync(c, """
            SELECT id, session_id, channel, text, start_ms, end_ms, language, confidence, utterance_id FROM transcript_segments WHERE session_id = $s ORDER BY start_ms, id;
            """, r => new StoredTranscriptSegment(r.GetInt64(0), r.GetString(1), (AudioChannel)r.GetInt32(2), r.GetString(3), TimeSpan.FromMilliseconds(r.GetInt64(4)),
                TimeSpan.FromMilliseconds(r.GetInt64(5)), (DetectedLanguage)r.GetInt32(6), r.IsDBNull(7) ? null : r.GetDouble(7), r.GetString(8)), ct, null, ("$s", sessionId)).ConfigureAwait(false);
        var edits = await QueryAsync(c, """
            SELECT id, session_id, source_segment_id, channel, text, start_ms, end_ms, language, removed, note, revision, edited_utc, origin FROM transcript_edits WHERE session_id = $s;
            """, r => new TranscriptEdit
            {
                Id = r.GetInt64(0), SessionId = r.GetString(1), SourceSegmentId = r.IsDBNull(2) ? null : r.GetInt64(2), Channel = (AudioChannel)r.GetInt32(3),
                Text = r.GetString(4), Start = TimeSpan.FromMilliseconds(r.GetInt64(5)), End = TimeSpan.FromMilliseconds(r.GetInt64(6)), Language = (DetectedLanguage)r.GetInt32(7),
                Removed = r.GetInt64(8) != 0, Note = r.GetString(9), Revision = r.GetInt32(10), EditedUtc = FromDb(r.GetString(11)), Origin = r.GetString(12),
            }, ct, null, ("$s", sessionId)).ConfigureAwait(false);
        return TranscriptEditor.Compose(sessionId, originals, edits);
    }

    public async Task<long> SaveEditAsync(TranscriptEdit e, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        (string, object?)[] p =
        [
            ("$s", e.SessionId), ("$src", e.SourceSegmentId), ("$ch", (int)e.Channel), ("$t", e.Text), ("$st", (long)e.Start.TotalMilliseconds), ("$en", (long)e.End.TotalMilliseconds),
            ("$lang", (int)e.Language), ("$rm", e.Removed ? 1 : 0), ("$note", e.Note), ("$rev", e.Revision), ("$u", ToDb(e.EditedUtc)), ("$o", e.Origin), ("$id", e.Id),
        ];
        if (e.Id > 0)
        {
            await ExecAsync(c, """
                UPDATE transcript_edits SET channel = $ch, text = $t, start_ms = $st, end_ms = $en, language = $lang, removed = $rm, note = $note,
                    revision = $rev, edited_utc = $u, origin = $o WHERE id = $id;
                """, ct, null, p).ConfigureAwait(false);
            return e.Id;
        }
        var rows = await QueryAsync(c, """
            INSERT INTO transcript_edits(session_id, source_segment_id, channel, text, start_ms, end_ms, language, removed, note, revision, edited_utc, origin)
            VALUES ($s, $src, $ch, $t, $st, $en, $lang, $rm, $note, $rev, $u, $o)
            ON CONFLICT(source_segment_id) WHERE source_segment_id IS NOT NULL DO UPDATE SET channel = $ch, text = $t, start_ms = $st, end_ms = $en, language = $lang,
                removed = $rm, note = $note, revision = $rev, edited_utc = $u, origin = $o
            RETURNING id;
            """, r => r.GetInt64(0), ct, null, p).ConfigureAwait(false);
        return rows[0];
    }

    public Task DeleteEditAsync(long editId, CancellationToken ct = default) => ExecAsync("DELETE FROM transcript_edits WHERE id = $id;", ct, ("$id", editId));

    public Task ResetEditsAsync(string sessionId, CancellationToken ct = default) => ExecAsync("DELETE FROM transcript_edits WHERE session_id = $s;", ct, ("$s", sessionId));

    public async Task<SessionSummary?> GetSummaryAsync(string sessionId, CancellationToken ct = default) =>
        (await QueryAsync("SELECT data, edited_text, language, provider, model, method, created_utc, updated_utc FROM session_summaries WHERE session_id = $s;",
            r => new SessionSummary
            {
                SessionId = sessionId, Generated = JsonSerializer.Deserialize<SummaryContent>(r.GetString(0), Json) ?? new(), EditedText = Str(r, 1),
                Language = r.GetString(2), Provider = r.GetString(3), Model = r.GetString(4), Method = r.GetString(5),
                CreatedUtc = FromDb(r.GetString(6)), UpdatedUtc = FromDb(r.GetString(7)),
            }, ct, ("$s", sessionId)).ConfigureAwait(false)).FirstOrDefault();

    public Task SaveSummaryAsync(SessionSummary s, CancellationToken ct = default) =>
        ExecAsync("""
            INSERT INTO session_summaries(session_id, data, edited_text, language, provider, model, method, created_utc, updated_utc)
            VALUES ($s, $d, $e, $l, $p, $m, $me, $c, $u)
            ON CONFLICT(session_id) DO UPDATE SET data = $d, edited_text = $e, language = $l, provider = $p, model = $m, method = $me, updated_utc = $u;
            """, ct, ("$s", s.SessionId), ("$d", JsonSerializer.Serialize(s.Generated, Json)), ("$e", s.EditedText), ("$l", s.Language), ("$p", s.Provider),
            ("$m", s.Model), ("$me", s.Method), ("$c", ToDb(s.CreatedUtc)), ("$u", ToDb(s.UpdatedUtc)));

    public Task DeleteSummaryAsync(string sessionId, CancellationToken ct = default) => ExecAsync("DELETE FROM session_summaries WHERE session_id = $s;", ct, ("$s", sessionId));
}
