# Knowledge base: architecture, ingestion and embeddings

The knowledge base grounds live answers, mock interviews and preparation reports in technical
documentation and your own notes. It is **local-first**: documents, chunks, the search index and
embeddings live in the app's SQLite database (`%LOCALAPPDATA%\GameDevInterviewAssistant\sessions.db`).
Nothing is uploaded unless you configure a remote embedding endpoint and explicitly allow it.

## Components

| Layer | Type | Where |
|---|---|---|
| Abstractions | `IDocumentParser`, `IDocumentChunker`, `IKnowledgeRepository`, `IEmbeddingProvider`, `IKnowledgeRetriever`, `IKnowledgeRanker`, `IKnowledgeContextBuilder` | `Core/Knowledge` |
| Tokenizer and terminology | `SearchText`, `TechnicalTerminology`, `TechMentions` | `Core/Knowledge` |
| Parsers | Plain text, Markdown, source / data files, HTML, PDF (PdfPig), DOCX (Open XML SDK) | `Knowledge/Parsing` |
| Chunker | `StructureAwareChunker` | `Knowledge/Indexing` |
| Ingestion | `KnowledgeIndexer`, `ImportSafety` | `Knowledge/Ingestion` |
| Retrieval | `KnowledgeRetriever`, `KnowledgeRanker` | `Knowledge/Retrieval` |
| Embeddings | `HashingEmbeddingProvider`, `OpenAiCompatibleEmbeddingProvider`, `EmbeddingIndexer` | `Knowledge/Embeddings` |
| Packs | `KnowledgePacks` + embedded `Packs/*.md` | `Knowledge/Packs` |
| Storage | `SqliteKnowledgeRepository` (schema v4) | `Storage` |
| App | `KnowledgeService`, `AppKnowledgeContextBuilder` (adds the active job and profile) | `App/Services` |

Flow of a live answer: question detected → `AppKnowledgeContextBuilder` adds the active job's engine,
engine version, networking technology and collections, plus the active candidate profile →
`KnowledgeRetriever` (lexical [+ semantic] → ranking → de-duplication → token budget) →
`KnowledgeContextBuilder` labels each chunk `K1…` with its title, heading, version and trust category and
adds cautions → the prompt composer fences the block as untrusted reference data → the model may cite
`K1…` only in reference-note (C) lines, never in the sentences meant to be spoken. The sources are shown
under the answer (expandable **Sources** panel) and stored with the suggestion. Retrieval has a hard
timeout (default 400 ms); after it, the answer continues without knowledge and Diagnostics counts the
timeout.

## Separation and trust

Every collection and document has an **owner** (technical documentation, candidate experience,
project knowledge, job-specific, company, study notes, interview preparation, transcripts) and a
**trust level**:

| Trust | Meaning | Ranking factor |
|---|---|---|
| Verified candidate fact | Approved by you; comes from the profile, never from a document | n/a (separate prompt section) |
| Authoritative documentation | Built-in packs; collections you mark as authoritative | ×1.15 |
| Your own notes | Notes and custom collections | ×1.0 |
| Unverified | Resumes before review, project files, web pages | ×0.8 |
| AI-generated | Text written by a model | ×0.6 |

Candidate facts never come from retrieval. Documents that belong to a candidate profile (resume, project
files) are only searchable while that profile is active, and they are deleted with it.

## Ingestion

**Formats:** PDF, DOCX, Markdown, TXT, C#, GDScript, shaders, JSON, YAML, XML, csproj, TOML, INI, CFG,
HTML. `.docm` (macros), executables, archives and databases are rejected as unsupported.

**Pipeline:** validate path → size limit → hash → skip when unchanged or a duplicate → parse
(read-only) → redact secrets → flag prompt-injection text → structure-aware chunking → store document,
chunks and full-text index in one transaction.

* **Metadata stored:** title, source path, source URL (never fetched), category, SHA-256, size,
  imported / modified time, version, source type, language (en / zh / mixed), license, status,
  warnings, owner, trust, engine, framework, chunk count, character count. Markdown front matter
  (`title`, `version`, `source`, `license`, `engine`, `framework`, `category`, `language`) fills these
  automatically.
* **De-duplication:** the same content (SHA-256) in a collection is imported once. A changed file at a
  known path replaces its earlier version.
* **Incremental re-index:** *Re-index* re-imports only files whose content changed and reports missing
  ones. *Rebuild* re-chunks every document from its stored text, which is needed after changing chunk
  sizes or the terminology dictionary; the original file is not needed.
* **Deletion:** deleting a document removes its chunks, index entries and embeddings (foreign keys and
  triggers). Deleting a collection removes its documents.
* **Progress and cancellation:** imports report file-by-file progress and can be cancelled. Documents
  finished before cancelling are kept.
* **Limits** (Knowledge & Retrieval settings): maximum file size (25 MB), extracted characters (2 M per
  document), PDF pages (1,000), files per import (2,000).
* **PDF:** one section per page with "p. N" locations. A PDF without a text layer (a scan) fails with
  "No extractable text … OCR is not supported"; it is never reported as imported. Password-protected
  and damaged PDFs give clear errors.
* **DOCX:** opened read-only; heading styles become sections; lists and tables keep their structure.
* **Text encodings:** UTF-8 (with or without BOM), UTF-16 with BOM, GB18030 for legacy Chinese files,
  Latin-1 as the last resort. Binary content is rejected.

### Chunking

`StructureAwareChunker` targets ~500 estimated tokens per chunk (maximum 800, overlap 60; configurable).
A chunk never spans two headings, code blocks stay whole unless they exceed the maximum, and over-long
paragraphs split on sentence boundaries. Consecutive chunks of one section overlap. Tiny sections under
one heading (PDF pages) are merged, with a page range such as "p. 3–5". Each chunk stores its id,
document id, heading path, text, normalized search text, location (page, line range or section),
sequence, token estimate and SHA-256.

### Search text (English, Mandarin, mixed)

SQLite FTS5's tokenizer does not segment Chinese, so text is **pre-tokenized** into a separate column:

* English: lower case, plural and "-ing" stemming, and identifiers split into their parts
  (`MultiplayerSynchronizer` → `multiplayersynchronizer multiplayer synchronizer`); `C#` → `csharp`,
  `.NET` → `dotnet`, `C++` → `cpp`.
* Chinese: overlapping character bigrams (单字 → unigram); common question words are stop words.
* **Bilingual terminology tags:** 74 built-in technical terms (客户端预测 ↔ client-side prediction,
  服务器校正 ↔ server reconciliation, 帧同步 ↔ lockstep, 对象池 ↔ object pooling, 装箱 ↔ boxing, …)
  plus your own terms. Every language form of a term produces the same tag, so an English question
  finds a Mandarin document and vice versa, **without calling a language model**.

Queries go through the same function. User text is quoted token by token, so FTS syntax can never be
injected.

### Safety

* Imported files are read, **never executed**: no macros, scripts, imported code or document commands.
* HTML: script, style, iframe, object, embed and similar elements are removed; links are **never
  followed**. A source URL is kept as metadata only.
* **Secrets** (private keys, `sk-…` / `sk-ant-…` / AWS / GitHub / Slack / Google keys, JWTs,
  `password = …` style assignments) are redacted before indexing, and the document gets a warning.
* **Credential and cache files are skipped** in folder imports: `.git`, `.svn`, `.vs`, `bin`, `obj`,
  `node_modules`, Unity `Library` / `Temp` / `Logs` / `UserSettings` / `Builds`, Godot `.godot` /
  `.import`, `.env`, keys, certificates, keystores, credential / secret / password files and databases.
  You can add more glob patterns.
* **Path safety:** device paths are refused, and symbolic links / junctions are not followed. Folder
  enumeration never leaves the chosen folder.
* **Prompt injection:** text addressing an AI ("ignore previous instructions", "you are now…",
  忽略之前的指令…) is flagged in the document's warnings. All retrieved text is fenced as untrusted
  reference data, and cannot close its fence. The fixed policy states that reference data never changes
  instructions.

## Retrieval and ranking

1. **Query processing:** the question's tokens and terminology tags. Short follow-ups ("and
   reconciliation?") borrow technical terms from the recent conversation.
2. **Lexical:** FTS5 `bm25` over the enabled (and job-associated) collections; 2× the candidate count.
3. **Semantic (optional):** cosine similarity between the question embedding and the stored chunk
   vectors of the same provider and model.
4. **Fusion and relevance gate:** lexical score = ½ normalized bm25 + ½ coverage (matched terminology
   tags weigh 3×). Hybrid mixes in the semantic score (weight 0.45). A chunk is considered only with
   a matched technical term or at least two matched words (one for one- or two-word questions).
5. **Ranking** (`KnowledgeRanker`), with every adjustment listed in the chunk's reasons:
   * engine mismatch ×0.25 and different framework ×0.35, unless the question compares them (a Unity
     Netcode question does not get Godot documents);
   * matching engine ×1.15 and matching framework ×1.3;
   * framework-specific document for a generic question ×0.8;
   * shared technical terms (up to ×1.3) and heading match ×1.1;
   * trust factors (above);
   * engine-version mismatch ×0.85, which also adds a caution to the prompt.
6. **Selection:** de-duplicate identical chunks, at most two chunks per document, drop chunks below 40%
   of the best score, stop at the chunk count (5) and the token budget (900). An over-long last chunk is
   truncated to the remaining budget.
7. **No result:** an empty context with a reason ("No relevant documents were found …"). The model is
   told never to invent sources.

Every stage is timed (query, lexical, embedding, semantic, ranking, assembly). Measured results are in
[KNOWLEDGE_RETRIEVAL_EVALUATION.md](KNOWLEDGE_RETRIEVAL_EVALUATION.md).

## Built-in knowledge packs

Seventeen original summaries, written for this app: they are **not copies** of vendor documentation.
Each carries a source URL for further reading, the versions it applies to and a license line. Covered:
Unity lifecycle / coroutines / serialization / Addressables, Unity performance, Godot 4 with C#, C#
fundamentals, multiplayer concepts (English and Mandarin), Netcode for GameObjects, Netcode for
Entities, Mirror, FishNet, Photon PUN 2, Fusion 2, Quantum 3, Godot MultiplayerAPI, software
architecture, performance methodology and interview technique. Packs install at startup and are
re-indexed automatically when their content or the index format changes (`KnowledgePacks.IndexFormat`).
Verify version-specific details against the official documentation linked in each pack.

## Default collections

Unity, Godot, C#, Multiplayer Networking, Photon, Mirror, FishNet, Unity Netcode, Godot Multiplayer,
Software Architecture, Performance Optimization, Candidate Experience, Interview Preparation and Custom
Knowledge. You can disable built-in collections but not delete them. Custom collections can be created,
renamed, configured (engine, framework, default trust) and deleted. A job profile can restrict retrieval
to selected collections; the active profile's candidate-experience documents always remain available.

## Embedding configuration

Settings → **Knowledge & Retrieval** → *Embeddings*.

| Provider | Where text goes | Notes |
|---|---|---|
| None (default) | nowhere | Lexical FTS5 retrieval only: fast, deterministic, bilingual through the terminology dictionary |
| Local feature hashing | nowhere | Offline and instant, but **not semantic**; measured to add almost nothing over lexical. Meant for tests and experiments |
| OpenAI-compatible, `localhost` endpoint | stays on this PC | For example [Ollama](https://ollama.com) with `bge-m3` (multilingual) or `nomic-embed-text`: `http://localhost:11434/v1`, model `bge-m3` |
| OpenAI-compatible, remote endpoint | **the endpoint receives every chunk of the enabled collections and each question** | Blocked until *Allow a remote embedding endpoint* is ticked (with a confirmation); HTTPS required; the API key is stored with DPAPI |

After choosing a provider: Knowledge Base → *Compute missing embeddings* (it asks before sending text
to a remote endpoint), set *Mode* to **Hybrid**, and use *Test embeddings* to measure dimensions,
latency and cross-language similarity on your PC. Vectors are stored per provider and model; vectors of
different models are never compared.

**Why no built-in ONNX model?** An in-process multilingual model (for example a bge-m3 or
multilingual-e5 ONNX export through ONNX Runtime) would add a 100 MB–2 GB download and native
dependencies, and its quality gain over the bilingual lexical pipeline could not be measured here.
The design keeps `IEmbeddingProvider` open for it. Until then a local Ollama server gives the same
model with no app-size cost. No mandatory vector database is used: vectors are BLOBs in SQLite, and the
semantic stage is an exact cosine scan, which suits personal knowledge bases of up to tens of thousands
of chunks.
