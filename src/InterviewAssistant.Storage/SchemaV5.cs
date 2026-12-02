namespace InterviewAssistant.Storage;

/// <summary>
/// Schema v5 (Milestone 5): session metadata (favorites, tags, profiles, company, role, status, topics),
/// a transcript-correction overlay (originals stay untouched) and stored post-interview summaries.
/// Additive only; everything cascades with the session.
/// </summary>
internal static class SchemaV5
{
    public const string Sql = """
        CREATE TABLE IF NOT EXISTS session_meta(
            session_id TEXT PRIMARY KEY REFERENCES sessions(id) ON DELETE CASCADE,
            favorite INTEGER NOT NULL DEFAULT 0,
            tags TEXT NOT NULL DEFAULT '',
            candidate_profile_id TEXT NULL,
            job_profile_id TEXT NULL,
            company TEXT NOT NULL DEFAULT '',
            role TEXT NOT NULL DEFAULT '',
            status INTEGER NOT NULL DEFAULT 0,
            topics TEXT NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_session_meta_profile ON session_meta(candidate_profile_id);
        CREATE INDEX IF NOT EXISTS ix_session_meta_job ON session_meta(job_profile_id);
        CREATE INDEX IF NOT EXISTS ix_sessions_started ON sessions(started_utc);
        CREATE TABLE IF NOT EXISTS transcript_edits(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
            source_segment_id INTEGER NULL REFERENCES transcript_segments(id) ON DELETE CASCADE,
            channel INTEGER NOT NULL,
            text TEXT NOT NULL,
            start_ms INTEGER NOT NULL,
            end_ms INTEGER NOT NULL,
            language INTEGER NOT NULL,
            removed INTEGER NOT NULL DEFAULT 0,
            note TEXT NOT NULL DEFAULT '',
            revision INTEGER NOT NULL DEFAULT 1,
            edited_utc TEXT NOT NULL,
            origin TEXT NOT NULL DEFAULT 'edit'
        );
        CREATE INDEX IF NOT EXISTS ix_edits_session ON transcript_edits(session_id, start_ms);
        CREATE UNIQUE INDEX IF NOT EXISTS ux_edits_source ON transcript_edits(source_segment_id) WHERE source_segment_id IS NOT NULL;
        CREATE TABLE IF NOT EXISTS session_summaries(
            session_id TEXT PRIMARY KEY REFERENCES sessions(id) ON DELETE CASCADE,
            data TEXT NOT NULL,
            edited_text TEXT NULL,
            language TEXT NOT NULL DEFAULT 'English',
            provider TEXT NOT NULL DEFAULT '',
            model TEXT NOT NULL DEFAULT '',
            method TEXT NOT NULL DEFAULT '',
            created_utc TEXT NOT NULL,
            updated_utc TEXT NOT NULL
        );
        PRAGMA user_version = 5;
        """;
}
