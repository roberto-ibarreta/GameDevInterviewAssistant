# Knowledge Base guide

The knowledge base holds technical documentation and your own notes. It lets live answers, mock interviews
and preparation reports quote real reference material instead of relying only on the model's memory.
Everything is stored in the app's local database. Text leaves your PC in only two cases: retrieved
snippets are sent to your AI provider as part of a prompt, and chunk text goes to a remote embedding
endpoint if you set one up and allow it.

This guide covers the **Knowledge Base** page (Configure → Knowledge Base) and the **Knowledge &
Retrieval** settings page. For the architecture (parsers, chunker, ranking formula, storage schema), see
[Knowledge base: architecture, ingestion and embeddings](KNOWLEDGE_BASE.md).

Related: [User guide](USER_GUIDE.md) · [Privacy and security](PRIVACY_AND_SECURITY.md) ·
[Language and Pinyin](LANGUAGE_AND_PINYIN_GUIDE.md) · [Troubleshooting](TROUBLESHOOTING.md)

---

## Quick start

1. Open **Knowledge Base**. The built-in packs are already installed and indexed.
2. In the **Collections** list, leave on the collections you want searched. Only enabled collections are
   searched.
3. To add your own material, select a collection (or create one) and click **Import files** or
   **Import folder**.
4. Open the **Search test** tab and type a question to see what would be retrieved.
5. In **Knowledge & Retrieval** settings, check that **Use the knowledge base** and **Ground live answers
   in retrieved knowledge** are ticked.

---

## Built-in packs and collections

### Built-in knowledge packs

The app ships 17 original summaries written for this app. They are not copies of vendor documentation.
They cover Unity, Godot 4 with C#, C#, multiplayer concepts (English and Mandarin), Netcode for
GameObjects, Netcode for Entities, Mirror, FishNet, Photon PUN 2 / Fusion 2 / Quantum 3, Godot
MultiplayerAPI, software architecture, performance and interview technique. Each pack carries a source URL
for further reading, the versions it applies to and a license line. Before an interview, check
version-specific details against the official documentation linked in the pack.

Packs install at startup and are re-indexed automatically when their content or the index format changes.
In a document's details they show **Source: built-in pack**.

### Collections

The left panel lists every collection with its kind (**Built-in** or **Custom**) and a summary such as
`12 docs · 80 chunks · 1 failed · 80 embedded`. The toggle next to each collection turns retrieval on or
off for it. The line at the bottom shows totals for the whole knowledge base.

| Task | How |
|---|---|
| Create a collection | Type a name in **New collection name** and click **+** (*Create collection*) |
| Rename / describe | **Collection settings** tab → **Name**, **Description** → **Save collection** |
| Steer retrieval | **Engine** (Unity / Godot / none), **Framework**, **Default trust of new documents** |
| Disable a collection | Use its toggle. Built-in collections can be disabled but not renamed or deleted |
| Delete a collection | **Collection settings** → **Delete collection** (custom collections only, asks first) |

**Engine** and **Framework** apply to documents imported afterwards. Ranking uses them: a Unity question
ranks Godot documents down, unless the question compares the engines. **Default trust of new documents**
can be *AuthoritativeDocumentation*, *UserNotes* (default for new collections), *Unverified* or
*AiGenerated*. Trust affects ranking, and it is shown to the model with every snippet. See the trust table
in [KNOWLEDGE_BASE.md](KNOWLEDGE_BASE.md#separation-and-trust).

A job profile can limit retrieval to selected collections. See
[Candidate and job profiles](CANDIDATE_AND_JOB_PROFILES.md).

---

## Importing documents

All imports go into the collection selected on the left.

| Button | What it does |
|---|---|
| **Import files** | Pick one or more files. The file dialog filters to supported formats |
| **Import folder** | Pick a folder. Subfolders are scanned; build, cache and secret files are skipped |
| **Re-index** | Re-imports files that changed on disk. Unchanged files are skipped, and files that no longer exist keep their indexed copy |
| **Rebuild** | Re-chunks every document from its stored text. Use it after changing chunk sizes or the terminology list. The original files are not needed |
| **Collection settings → Paste notes** | Paste text, give it a **Title** (optional) and click **Add to collection**. It is indexed as Markdown |

While an import runs, a progress bar shows `done/total · current file`. **Cancel** stops the import, and
documents finished before cancelling are kept. When it finishes, the message area shows a summary such as
`5 imported, 2 unchanged, 1 duplicate(s), 0 failed, 3 skipped · 1.2 s`, followed by any failures,
redaction or injection warnings, and skipped files (up to 12 lines).

### Metadata for the next import

On the **Collection settings** tab you can set **Version (e.g. Unity 6, Godot 4.3)**, **License** and
**Source URL (not fetched)**. These values are applied to every file in the next import. Markdown front matter
(`title`, `version`, `source`, `license`, `engine`, `framework`, `category`, `language`) can also set
them per file. The source URL is stored as metadata only. The app never opens it.

### Supported formats

| Type | Extensions |
|---|---|
| Plain text | `.txt` `.text` `.log` |
| Markdown | `.md` `.markdown` |
| Source and data | `.cs` `.gd` `.shader` `.hlsl` `.cginc` `.json` `.yaml` `.yml` `.xml` `.csproj` `.toml` `.ini` `.cfg` |
| HTML | `.html` `.htm` |
| PDF | `.pdf` |
| Word | `.docx` |

Any other extension (for example `.docm`, executables, archives) is reported as *unsupported* and not
imported. The **Collection settings** tab lists the supported extensions under **Supported formats**.

Format notes:

* **PDF:** text is located by page ("p. N"). A scanned PDF without a text layer fails, because OCR is not
  supported. Password-protected and damaged PDFs fail with an error.
* **DOCX:** opened read-only. Headings become sections.
* **Text encodings:** UTF-8, UTF-16 with BOM and GB18030 (legacy Chinese) are recognised. Binary content is
  rejected.

### Limits

Defaults come from `ImportLimits`. You can change most of them under **Knowledge & Retrieval →
Chunking and import limits**.

| Limit | Default | Setting (allowed range) |
|---|---|---|
| File size | 25 MB | **Maximum file size (MB)** (1–200) |
| Extracted text per document | 2,000,000 characters | not adjustable |
| PDF pages | 1,000 | **Maximum PDF pages** (1–10,000) |
| Files per import | 2,000 | **Maximum files per import** (1–20,000) |

When a folder import reaches the file limit it stops, and the report says "Stopped after N files (import
limit)."

### Duplicates and updates

* Identical content (same SHA-256) is imported only once per collection. The report says "Same content as
  …".
* Importing a file that is already indexed and unchanged is reported as *unchanged*.
* A changed file at a path you already imported replaces its earlier version.

### What is skipped, redacted or flagged

Imported files are untrusted data. They are read only and never executed: no macros, scripts or document
commands run, and links are never followed.

**Always skipped in folder imports:**

* Folders: `.git`, `.svn`, `.hg`, `.vs`, `.vscode`, `.idea`, `bin`, `obj`, `node_modules`, `packages`,
  Unity `Library` / `Temp` / `Logs` / `UserSettings` / `Build` / `Builds` / `MemoryCaptures`, Godot
  `.godot` / `.import` / `.mono`.
* Files: `.env` files, keys and certificates (`*.pem`, `*.key`, `*.pfx`, `*.p12`, `*.crt`, `*.cer`,
  `*.der`, `*.keystore`, `*.jks`, `*.snk`, `*.ppk`, `id_rsa*` and similar), anything with `credential`,
  `secret` or `password` in the name, password vaults (`*.kdbx`), databases (`*.db`, `*.sqlite`,
  `*.sqlite3`, `*.mdb`), `.npmrc`, `.pypirc`, `.netrc`, `google-services.json`,
  `GoogleService-Info.plist`, `*.mobileprovision`, `*.unitypackage`.
* Symbolic links and junctions are not followed, and nothing outside the chosen folder is read.
* Device paths (`\\.\…`, `\\?\…`) are refused.

To skip more, add glob patterns (one per line) under **Extra folder-import exclusions**, for example
`Assets/Plugins/**` or `*.generated.cs`.

**Redacted before indexing:** private-key blocks, known API-token formats (OpenAI / Anthropic `sk-…`,
AWS, GitHub, Slack, Google, JWTs) and `password = …` / `api_key: …` style assignments. Redacted text is
replaced with `[REDACTED …]`, and the document gets a warning: "N possible secret(s) (keys, tokens,
passwords) were redacted before indexing."

**Flagged:** text that addresses an AI model ("ignore previous instructions", "you are now…",
"忽略之前的指令"…) adds the warning "Contains text that addresses an AI model (possible prompt injection).
It is indexed as data only and never followed."

Warnings appear under the document in the list and in its details.

---

## Inspecting documents

On the **Documents** tab, use **Filter documents** to search by title or path. Select a document to see:

* status, source, type, language, size, character and chunk counts;
* trust and owner, engine, framework, version and license;
* imported / modified times and SHA-256;
* warnings;
* every chunk with its location, estimated token count and heading.

A document that belongs to a candidate profile is marked "belongs to a candidate profile". It is searchable
only while that profile is active.

---

## Search test

The **Search test** tab runs the same retrieval that live answers use, so you can check what the model
would see.

1. Type a question in English or Mandarin.
2. Optionally choose a target engine (**Unity** / **Godot**, the same as a job profile would set) and a
   mode (**Lexical**, **Semantic**, **Hybrid**).
3. Click **Search** or press Enter.

Each result shows its citation (`K1`, `K2`…), title › heading, collection, location, trust label, version,
score and the ranking reasons (for example engine match, trust factor, heading match). The summary line
shows the number of results and candidates, estimated context tokens and the time of each stage (query,
lexical, embedding, semantic, ranking, assembly). It also explains any limitation, for example "No
relevant documents were found in the enabled knowledge collections." or "No embeddings have been computed
yet; lexical results only." It also lists the expanded search terms, including bilingual terminology tags.

The search test uses your settings for chunks per answer, candidates, token budget and minimum relevance.

---

## How knowledge reaches live answers

Settings → **Knowledge & Retrieval** → **Retrieval**:

| Setting | Default | Range |
|---|---|---|
| **Use the knowledge base** | on | |
| **Ground live answers in retrieved knowledge** | on | |
| **Ground mock interviews and preparation reports** | on | |
| **Store which sources each suggestion used (deleted with the session)** | on | |
| **Show the sources panel under answers** | on | |
| **Mode** | Lexical | Lexical / Semantic / Hybrid |
| **Chunks per answer** | 5 | 1–12 |
| **Candidates considered** | 16 | 4–50 |
| **Knowledge token budget** | 900 | 100–4000 |
| **Minimum relevance (0–1)** | 0.15 | 0–1 |
| **Retrieval timeout (ms)** | 400 | 50–5000 |

Click **Save settings** to apply.

What happens when a question is detected:

1. The question (plus the active job's engine, version, networking technology and collections, and the
   active candidate profile) is used to search the enabled collections.
2. The best chunks are selected, up to **Chunks per answer** and the **Knowledge token budget**. At most two
   chunks come from one document.
3. Each chunk is labelled `K1`, `K2`… with its title, heading, version and trust label, and the whole block
   is fenced in the prompt as **untrusted reference data**. Imported text cannot change the app's
   instructions.
4. The model may cite `K1…` only in reference-note lines, never in the sentences meant to be spoken. The
   model is told never to invent sources.
5. If retrieval takes longer than the **Retrieval timeout**, the answer is generated without knowledge, and
   Diagnostics counts the timeout.

Cautions are added to the prompt automatically when a snippet is for a different engine version than the
job's, when results mix engines or frameworks, or when an unverified import is included ("prefer
authoritative sources when they disagree").

Retrieved documents are technical reference only. Your own experience reaches prompts only as approved
profile facts, never from documents. See [Candidate and job profiles](CANDIDATE_AND_JOB_PROFILES.md).

Mock interviews and preparation reports use the same knowledge base, with at most 3 chunks and 600 tokens
per request. See the [Mock interview guide](MOCK_INTERVIEW_GUIDE.md).

---

## Bilingual terminology

The **Bilingual technical terminology** section of Knowledge & Retrieval settings lets an English question
find Mandarin documents and the other way round, without calling an AI model. Built-in terms are included
(the count is shown). To add your own, click **Add term**, then fill in English, 中文, synonyms separated by
`|` and a domain. Click **Save terms**, then **Rebuild** the affected collections on the Knowledge Base page
so existing documents are indexed with the new terms.

---

## Chunking

**Target chunk size (tokens)** (default 500), **Maximum chunk size** (800) and **Overlap (tokens)** (60)
control how documents are split. After you change them, the settings page reminds you to use **Rebuild**
on the Knowledge Base page so that existing documents are re-chunked.

---

## Optional embeddings (semantic search)

By default retrieval is lexical (full-text search plus the terminology dictionary). Embeddings are
optional. They are configured under **Knowledge & Retrieval → Embeddings and AI extraction**.

| **Embedding provider** | Where your text goes | Notes |
|---|---|---|
| `None` (default) | nowhere | Lexical retrieval only |
| `LocalHashing` | nowhere | Offline and instant, but **not a semantic model**. Useful for experiments, not for quality (see measurements below) |
| `OpenAiCompatible`, endpoint on this PC (`localhost`) | stays on this PC | For example a local Ollama server: **Endpoint** `http://localhost:11434/v1` (default), **Model** `bge-m3` (default) or `nomic-embed-text` |
| `OpenAiCompatible`, remote endpoint | **the endpoint receives the text of every chunk in the enabled collections and each question** | Blocked until you tick **Allow a remote (non-localhost) embedding endpoint to receive chunk text and questions**, which asks for confirmation. HTTPS is required for non-local endpoints |

The **Embedding API key** is stored with Windows DPAPI and is not needed for local servers. **Remove key**
deletes it.

To use embeddings:

1. Choose the provider, endpoint and model, then click **Save settings**. The status line says whether the
   provider is usable. A remote endpoint without permission shows "… is not on this computer: allow
   external embeddings first. Lexical retrieval is used."
2. Click **Test embeddings**. It embeds "client-side prediction" and "客户端预测" and reports the
   dimensions, the time taken on your PC and the cross-language similarity.
3. On the Knowledge Base page → **Collection settings** → **Compute missing embeddings**. For a remote
   endpoint it asks first: "The text of every chunk in the enabled collections will be sent to …".
4. Set **Mode** to **Hybrid**.

If you choose **Semantic** or **Hybrid** without a working provider or without computed embeddings,
retrieval falls back to lexical results and says so. **Delete all embeddings** removes every stored vector
and keeps the documents and the full-text index. Vectors are stored per provider and model, and vectors from
different models are never compared.

---

## Deleting data

| What | How | What is removed |
|---|---|---|
| One document | **Documents** tab → select → **Delete document** (asks first) | The document, its chunks and its embeddings |
| A custom collection | **Collection settings** → **Delete collection** (asks first) | The collection with all its documents, chunks and embeddings |
| All embeddings | Knowledge & Retrieval → **Delete all embeddings** | Vectors only |
| Profile documents | Deleting a candidate profile | Its resume and project documents |

Built-in collections cannot be deleted. Disable them instead.

---

## Measured retrieval quality

These numbers come from [KNOWLEDGE_RETRIEVAL_EVALUATION.md](KNOWLEDGE_RETRIEVAL_EVALUATION.md). They were
measured on the development PC (Debug build) on 2026-12-02 with the 17 built-in packs, two deliberately
outdated notes (19 documents, 110 chunks) and 144 hand-labelled queries. Retrieval calls no AI model, so
the results do not depend on a provider.

| Configuration | Hit rate | MRR | R@K | P@K | No-result accuracy | Mean / P95 latency |
|---|---|---|---|---|---|---|
| **Lexical, K=5 (default)** | 0.993 | 0.955 | 0.932 | 0.584 | 1.000 | 1.10 / 2.12 ms |
| Lexical, K=3 | 0.978 | 0.951 | 0.908 | 0.609 | 1.000 | 1.04 / 1.63 ms |
| Hybrid (local hashing vectors), K=5 | 0.993 | 0.951 | 0.934 | 0.585 | 1.000 | 1.90 / 2.39 ms |
| Vectors only (local hashing), K=5 | 0.691 | 0.676 | 0.607 | 0.570 | 1.000 | 1.27 / 1.64 ms |

What this means for you:

* The default lexical mode found a relevant chunk for nearly every answerable test question, including
  Mandarin and mixed-language questions. All 8 questions with no relevant document returned nothing.
* Local hashing vectors add almost nothing over lexical retrieval. Use them only to experiment.
* A real multilingual embedding model (for example `bge-m3` on a local Ollama) was **not measured**.
* With conflicting documents, authoritative documentation ranked first in only 2 of 4 cases. Whenever an
  unverified source was included, the prompt carried a caution.
* The dataset is small and was labelled by the packs' author. Your own documents may behave differently.
  Use **Search test** to check them, or Diagnostics → **Run retrieval benchmark** to measure lexical and
  hybrid retrieval on your PC.
