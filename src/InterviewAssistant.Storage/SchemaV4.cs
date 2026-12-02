namespace InterviewAssistant.Storage;

/// <summary>
/// Schema v4 (Milestone 4): candidate / job profiles, knowledge base with an FTS5 index, embeddings,
/// user terminology, answer sources, mock interviews and preparation reports. Additive only.
/// <para>
/// Deletion rules (enforced by foreign keys): deleting a collection or document removes its chunks, FTS
/// entries (triggers) and embeddings; deleting a candidate profile removes its facts, projects, documents
/// (resume / project files) and preparation reports; answer-source rows of a deleted document are removed.
/// </para>
/// </summary>
internal static class SchemaV4
{
    public const string Sql = """
        CREATE TABLE IF NOT EXISTS candidate_profiles(
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            title TEXT NOT NULL DEFAULT '',
            summary TEXT NOT NULL DEFAULT '',
            years INTEGER NULL,
            preferred_language TEXT NOT NULL DEFAULT 'English',
            created_utc TEXT NOT NULL,
            updated_utc TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS candidate_facts(
            id TEXT PRIMARY KEY,
            profile_id TEXT NOT NULL REFERENCES candidate_profiles(id) ON DELETE CASCADE,
            category INTEGER NOT NULL,
            value TEXT NOT NULL,
            details TEXT NOT NULL DEFAULT '',
            source TEXT NOT NULL DEFAULT 'manual',
            source_excerpt TEXT NOT NULL DEFAULT '',
            status INTEGER NOT NULL DEFAULT 0,
            correction TEXT NULL,
            updated_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_facts_profile ON candidate_facts(profile_id, category);
        CREATE TABLE IF NOT EXISTS project_records(
            id TEXT PRIMARY KEY,
            profile_id TEXT NOT NULL REFERENCES candidate_profiles(id) ON DELETE CASCADE,
            name TEXT NOT NULL,
            data TEXT NOT NULL,
            status INTEGER NOT NULL DEFAULT 0,
            updated_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_projects_profile ON project_records(profile_id);

        CREATE TABLE IF NOT EXISTS job_profiles(
            id TEXT PRIMARY KEY,
            company TEXT NOT NULL DEFAULT '',
            position TEXT NOT NULL,
            candidate_profile_id TEXT NULL REFERENCES candidate_profiles(id) ON DELETE SET NULL,
            data TEXT NOT NULL,
            created_utc TEXT NOT NULL,
            updated_utc TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS job_requirements(
            id TEXT PRIMARY KEY,
            job_id TEXT NOT NULL REFERENCES job_profiles(id) ON DELETE CASCADE,
            category INTEGER NOT NULL,
            text TEXT NOT NULL,
            status INTEGER NOT NULL DEFAULT 0,
            source TEXT NOT NULL DEFAULT 'manual',
            sequence INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_requirements_job ON job_requirements(job_id, sequence);

        CREATE TABLE IF NOT EXISTS knowledge_collections(
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            description TEXT NOT NULL DEFAULT '',
            built_in INTEGER NOT NULL DEFAULT 0,
            enabled INTEGER NOT NULL DEFAULT 1,
            owner INTEGER NOT NULL DEFAULT 0,
            default_trust INTEGER NOT NULL DEFAULT 2,
            engine TEXT NULL,
            framework TEXT NULL,
            created_utc TEXT NOT NULL,
            last_indexed_utc TEXT NULL
        );
        CREATE TABLE IF NOT EXISTS knowledge_documents(
            id TEXT PRIMARY KEY,
            collection_id TEXT NOT NULL REFERENCES knowledge_collections(id) ON DELETE CASCADE,
            profile_id TEXT NULL REFERENCES candidate_profiles(id) ON DELETE CASCADE,
            title TEXT NOT NULL,
            source_path TEXT NOT NULL DEFAULT '',
            source_url TEXT NULL,
            category TEXT NOT NULL DEFAULT '',
            content_hash TEXT NOT NULL DEFAULT '',
            file_size INTEGER NOT NULL DEFAULT 0,
            imported_utc TEXT NOT NULL,
            modified_utc TEXT NULL,
            version TEXT NULL,
            source_type TEXT NOT NULL DEFAULT '',
            language TEXT NOT NULL DEFAULT 'en',
            license TEXT NULL,
            status INTEGER NOT NULL DEFAULT 0,
            warnings TEXT NOT NULL DEFAULT '',
            owner INTEGER NOT NULL DEFAULT 0,
            trust INTEGER NOT NULL DEFAULT 3,
            engine TEXT NULL,
            framework TEXT NULL,
            chunk_count INTEGER NOT NULL DEFAULT 0,
            text_chars INTEGER NOT NULL DEFAULT 0,
            sections TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_documents_collection ON knowledge_documents(collection_id, content_hash);
        CREATE INDEX IF NOT EXISTS ix_documents_source ON knowledge_documents(collection_id, source_path);
        CREATE INDEX IF NOT EXISTS ix_documents_profile ON knowledge_documents(profile_id);
        CREATE TABLE IF NOT EXISTS knowledge_chunks(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            document_id TEXT NOT NULL REFERENCES knowledge_documents(id) ON DELETE CASCADE,
            sequence INTEGER NOT NULL,
            heading TEXT NOT NULL DEFAULT '',
            text TEXT NOT NULL,
            normalized TEXT NOT NULL,
            location TEXT NOT NULL DEFAULT '',
            token_estimate INTEGER NOT NULL DEFAULT 0,
            content_hash TEXT NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_chunks_document ON knowledge_chunks(document_id, sequence);
        CREATE VIRTUAL TABLE IF NOT EXISTS knowledge_fts USING fts5(normalized, content='knowledge_chunks', content_rowid='id', tokenize='unicode61 remove_diacritics 0');
        CREATE TRIGGER IF NOT EXISTS knowledge_chunks_ai AFTER INSERT ON knowledge_chunks BEGIN
            INSERT INTO knowledge_fts(rowid, normalized) VALUES (new.id, new.normalized);
        END;
        CREATE TRIGGER IF NOT EXISTS knowledge_chunks_ad AFTER DELETE ON knowledge_chunks BEGIN
            INSERT INTO knowledge_fts(knowledge_fts, rowid, normalized) VALUES ('delete', old.id, old.normalized);
        END;
        CREATE TABLE IF NOT EXISTS chunk_embeddings(
            chunk_id INTEGER NOT NULL REFERENCES knowledge_chunks(id) ON DELETE CASCADE,
            provider_key TEXT NOT NULL,
            dims INTEGER NOT NULL,
            vector BLOB NOT NULL,
            PRIMARY KEY(chunk_id, provider_key)
        );
        CREATE TABLE IF NOT EXISTS technical_terminology(
            id TEXT PRIMARY KEY,
            english TEXT NOT NULL,
            mandarin TEXT NOT NULL,
            synonyms TEXT NOT NULL DEFAULT '',
            domain TEXT NOT NULL DEFAULT '',
            updated_utc TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS suggestion_sources(
            suggestion_id INTEGER NOT NULL REFERENCES suggestions(id) ON DELETE CASCADE,
            citation TEXT NOT NULL,
            kind INTEGER NOT NULL DEFAULT 0,
            chunk_id INTEGER NULL,
            document_id TEXT NULL,
            title TEXT NOT NULL,
            collection TEXT NOT NULL DEFAULT '',
            location TEXT NOT NULL DEFAULT '',
            score REAL NOT NULL DEFAULT 0,
            trust INTEGER NOT NULL DEFAULT 3,
            PRIMARY KEY(suggestion_id, citation)
        );
        CREATE INDEX IF NOT EXISTS ix_sources_document ON suggestion_sources(document_id);
        CREATE TRIGGER IF NOT EXISTS knowledge_documents_ad AFTER DELETE ON knowledge_documents BEGIN
            DELETE FROM suggestion_sources WHERE document_id = old.id;
        END;

        CREATE TABLE IF NOT EXISTS mock_sessions(
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            role TEXT NOT NULL DEFAULT '',
            config TEXT NOT NULL,
            candidate_profile_id TEXT NULL REFERENCES candidate_profiles(id) ON DELETE SET NULL,
            job_profile_id TEXT NULL REFERENCES job_profiles(id) ON DELETE SET NULL,
            started_utc TEXT NOT NULL,
            ended_utc TEXT NULL,
            status INTEGER NOT NULL DEFAULT 0,
            overall_score REAL NULL,
            provider TEXT NOT NULL DEFAULT '',
            model TEXT NOT NULL DEFAULT '',
            report TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_mock_sessions_started ON mock_sessions(started_utc);
        CREATE TABLE IF NOT EXISTS mock_turns(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            session_id TEXT NOT NULL REFERENCES mock_sessions(id) ON DELETE CASCADE,
            sequence INTEGER NOT NULL,
            category TEXT NOT NULL DEFAULT '',
            question TEXT NOT NULL,
            answer TEXT NOT NULL DEFAULT '',
            answer_source TEXT NOT NULL DEFAULT 'typed',
            transcript_confidence REAL NULL,
            assistance TEXT NOT NULL DEFAULT '',
            skipped INTEGER NOT NULL DEFAULT 0,
            asked_utc TEXT NOT NULL,
            answered_utc TEXT NULL,
            overall REAL NULL,
            evaluation TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_mock_turns_session ON mock_turns(session_id, sequence);

        CREATE TABLE IF NOT EXISTS preparation_reports(
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            candidate_profile_id TEXT NULL REFERENCES candidate_profiles(id) ON DELETE CASCADE,
            job_profile_id TEXT NULL REFERENCES job_profiles(id) ON DELETE SET NULL,
            data TEXT NOT NULL,
            created_utc TEXT NOT NULL,
            updated_utc TEXT NOT NULL
        );
        PRAGMA user_version = 4;
        """;
}
