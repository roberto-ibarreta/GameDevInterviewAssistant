# Privacy and data handling (Milestone 4)

This page covers profiles, documents, the knowledge base, mock interviews and preparation reports. For
sessions, transcripts and API keys see README → *Data locations* and the Privacy page.

## What is stored, and where

Everything lives in `%LOCALAPPDATA%\GameDevInterviewAssistant\`:

| Data | Storage |
|---|---|
| Candidate profiles, facts, projects | `sessions.db` (`candidate_profiles`, `candidate_facts`, `project_records`) |
| Imported documents: text, chunks, full-text index, embeddings | `sessions.db` (`knowledge_documents` incl. the extracted text, `knowledge_chunks`, `knowledge_fts`, `chunk_embeddings`) |
| Custom terminology | `sessions.db` (`technical_terminology`) |
| Job profiles and requirements | `sessions.db` (`job_profiles`, `job_requirements`) |
| Which knowledge chunks each suggestion used (title, location, score; no text) | `sessions.db` (`suggestion_sources`) |
| Mock interviews (questions, answers, evaluations, reports) | `sessions.db` (`mock_sessions`, `mock_turns`) |
| Preparation reports | `sessions.db` (`preparation_reports`) |
| The active profile's approved facts, mirrored for prompts | `settings.json` (`Candidate`) |
| Embedding API key (only for a remote endpoint) | `secrets\` (Windows DPAPI) |

The original files you import are not copied; their extracted text is stored. Nothing above is written
to log files.

## What leaves this computer, and when

| Data | Receiver | When |
|---|---|---|
| Retrieved snippets (at most the knowledge token budget, default 900 tokens), the active job's role / description, your approved facts | your AI provider | with each live answer, mock-interview call or preparation section, as part of the prompt |
| Your answer to a mock-interview question | your AI provider | when you submit it (evaluation) |
| One resume or job description, up to 12,000 characters | the AI provider named in the confirmation dialog | only when you start *Extract with AI…*, which requires *Allow AI extraction* |
| Chunk text of the enabled collections, and each question | the embedding endpoint | only with an OpenAI-compatible embedding provider; a non-localhost endpoint additionally requires *Allow a remote embedding endpoint* |
| Microphone audio (voice answers) | your transcription provider | only in voice mode, with recording consent |
| Live Coding: screenshots of the active window you captured (PNG, at most 10, long edge ≤ 1568 px), window titles, recent conversation and the previous suggested code | the AI provider named on the Live Coding page (Claude, or an OpenAI-compatible provider with *Model accepts images* on) | only when you capture with the hotkey or press *Suggest now* / when the interviewer asks a question, in a Live Coding session with AI assistance authorized. Screenshots are held in memory and never written to disk |

Not sent: whole document collections (only the selected snippets), whole private repositories, or
unverified or rejected facts as experience. Retrieval itself runs locally, and links inside imported
documents are never opened.

## Deletion

* **Document:** its chunks, index entries, embeddings and answer-source records are deleted.
* **Collection:** all its documents, as above.
* **Candidate profile:** its facts, projects, resume and project documents (with their chunks and
  embeddings) and its preparation reports are deleted. Mock interviews keep their history but lose the
  link to the profile (their questions and answers remain until you delete them).
* **Job profile:** its requirements are deleted; mock interviews and reports lose the link.
* **Privacy → Delete profiles & knowledge data…** deletes every profile, job, mock interview,
  preparation report, user-imported document, custom collection, embedding and custom term, then
  compacts the database (`VACUUM`) so the text is not recoverable from free pages. Built-in packs are
  kept: they contain no personal data.
* **Privacy → Delete all sessions…** deletes sessions, transcripts, suggestions and their source
  records.

## Security protections for imported documents

| Risk | Protection |
|---|---|
| Prompt injection / malicious document instructions | Retrieved text is fenced as untrusted reference data and cannot close its fence; the fixed policy (restated after the data) says reference text never changes instructions; text addressing an AI is flagged in the document's warnings |
| Oversized files | Configurable file-size, page, character and file-count limits; checked while reading |
| Unsupported formats | Allow-list of parsers; `.docm`, executables, binaries rejected and reported |
| Path traversal | Full-path normalization, device paths refused, enumeration confined to the chosen folder, symbolic links / junctions not followed |
| Untrusted external links | Never followed; HTML links reduced to their text; source URLs are metadata only |
| Secret leakage / accidental credential indexing | Credential, key, certificate and `.env` files skipped; private keys, API tokens and password assignments redacted before indexing |
| Unbounded extraction / resource use | Character and page caps per document, file count cap per import, cancellable imports, retrieval timeout, bounded context budget |
| Code execution | Nothing imported is executed: no macros, scripts, imported source code or document commands; coding exercises are not run |

The presentation privacy mode is unchanged. No mechanism was added to hide the app from screen capture
or assessment monitoring.
