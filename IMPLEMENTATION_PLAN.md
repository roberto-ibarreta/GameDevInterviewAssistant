# Implementation Plan

Progress checklist. `[x]` = implemented **and** covered by build + tests (or manually verified,
noted inline). `[~]` = partially implemented / scaffold only. `[ ]` = not started.
Placeholders are never marked `[x]`.

Last verified: 2026-12-02 (end of M5, release 0.9.0-beta.1) — `dotnet build` 0 warnings / 0 errors (Debug and
Release); unit 560 (559 passed, 1 opt-in skipped); integration 45 (31 passed, 14 opt-in skipped = hardware /
real-provider / report / performance / screenshot). `scripts/publish.ps1` green: package audit + smoke test of the
published and portable exe. Real AI / transcription providers, real meeting audio and the installer were NOT
verified (no keys, no meeting, no Inno Setup on the dev PC). Release status: **ready for beta testing**
(docs/RELEASE_READINESS_AUDIT.md).

## Milestone 1 — Foundation, UI, mocks, bilingual overlay, persistence ✅

- [x] Environment inspection (SDK 10.0.404 + 11.0.100 present → pinned 10 via `global.json`), NuGet version verification, Pinyin library evaluation (prototype-tested ToolGood; see ARCHITECTURE §4)
- [x] README.md, CLAUDE.md, ARCHITECTURE.md, IMPLEMENTATION_PLAN.md
- [x] Solution (`.slnx`) + 9 src projects + UnitTests + IntegrationTests, central package management
- [x] Core domain: immutable settings records with normalization, enums, transcript / answer models, abstractions
- [x] Settings service: JSON, atomic write, clamping, corrupt-file backup, change notification
- [x] DPAPI secret store (CurrentUser + entropy, hashed file names, tamper → absent)
- [x] Endpoint validation (https except loopback, no credentials / keys in URL)
- [x] Pinyin service: tone marks / numbers / none, phrase-aware polyphones, override dictionary, conflicting-phrase + ambiguity detection with `(?)` marking, mixed Chinese/English, punctuation mapping, thread safety
- [x] Streaming answer protocol parser (partial + completed lines, arbitrary chunking, tolerant) and aligned bilingual answer model
- [x] Prompt composer: fixed app policy + editable template + 9 variables + untrusted-content fencing + per-language output protocol
- [x] Mock transcription provider (EN / ZH / mixed script, partial → final, both channels, language-mode filtering, failure + replay simulation)
- [x] Transcript de-duplication (unchanged partials, late partials, replayed finals, near-duplicates)
- [x] Mock LLM provider (deterministic, streaming, honours language list / order, failure + cancellation)
- [~] Question detection + classification — heuristic EN / ZH / mixed baseline implemented and tested; LLM-assisted detection and repetition avoidance are M3
- [x] Interview session coordinator: consent gate, AI-authorization gate, transcription-only, pause, stale-answer cancellation, provider failover (pre-first-token only), per-answer latency metrics, Pinyin per Mandarin line, persistence
- [x] SQLite session persistence: sessions, transcript, suggestions, search (LIKE-escaped), rename, delete (cascade), retention purge, delete-all with VACUUM, schema version guard
- [x] WPF shell: WPF-UI Fluent window, dark / light / follow-Windows theme, VM-first navigation, 13 pages (UI smoke-tested)
- [x] Functional pages: Dashboard, Interview Session, AI Providers (profiles + DPAPI keys + validation; connection test for mock only), Language & Dialogue (live preview, instant apply), Overlay, Privacy (checklist, retention, delete-all), Session History, Diagnostics
- [~] Prompt Editor (single editable template, role / seniority / JD, restore default, composed-prompt preview) — profiles, versions, import/export are M3
- [x] Candidate Profile (verified-facts form used in prompts) — superseded in M4 by multiple profiles with fact review and resume import
- [~] Audio & Transcription page — candidate-channel toggle and vocabulary hints work; device capture is M2
- [x] Knowledge Base page — implemented in M4
- [x] Mock Interview page — implemented in M4
- [x] Bilingual overlay: topmost, drag / resize, opacity, compact / expanded, no-activate (WS_EX_NOACTIVATE), privacy mode, global hotkeys (RegisterHotKey), per-monitor DPI v2 manifest, multi-monitor clamp on start + display change, position persistence
- [x] Sentence-aligned rendering with Pinyin directly under each Mandarin sentence; paragraph mode; runtime switching of language, order, format, fonts, color
- [x] Unit + integration + UI smoke tests green
- [x] Manual: app launched, main window shown, SQLite initialized, graceful shutdown logged without errors

## Milestone 2 — Real audio + first real transcription provider ✅ (Whisper pending)

### Audit / architecture corrections
- [x] Fixed audio-format architecture: provider declares `InputSampleRate` (OpenAI 24 kHz verified in docs, Whisper/mock 16 kHz); single resample from device rate
- [x] `IAudioStreamSource.ReadAsync(AudioStreamRequest)` with shared `ISessionClock`; `AudioChunk` carries its rate (breaking change, documented ADR 15)
- [x] Transcription factory takes `TranscriptionSettings`; providers report status / latency via `TranscriptionOptions.Status`
- [x] Pause now stops capture devices (`PauseGate` + `PausableAudio`); stop ends all capture (tested)
- [x] External-audio confirmation enforced in the coordinator

### M2.1 — Devices, capture, meters
- [x] WASAPI enumeration (active / unplugged / disabled), default multimedia + communications, stable ids, friendly names, mix formats, availability
- [x] Microphone capture (candidate) and endpoint loopback (interviewer), shared mode, independent streams
- [x] Native formats: PCM 8/16/24/32, float 32/64, mono/stereo/multichannel, 44.1/48 kHz, extensible
- [x] Non-blocking callback, bounded DropOldest queues with disposal, mock capture retained (router by settings)
- [x] Independent meters (RMS, peak, clipping) on Audio, Session, Transcription and Diagnostics pages

### M2.2 — Processing and reliability
- [x] Stateful resampling (chunk-boundary continuity tested), mono, PCM16 LE
- [x] Energy VAD (speech start/end, sensitivity, silence threshold, end-silence) behind `IVoiceActivityDetector`; Silero evaluated and deferred (ADR 19)
- [x] Silent-loopback handling: synthetic silence fill on the session timeline
- [x] Disconnection detection, default-device change restart, retry/reconnection, drop + discontinuity counters, queue and latency diagnostics
- [x] Start / pause / resume / stop; nothing captured while paused or after stop (tested with fakes)
- [~] Pre-roll: server VAD uses `prefix_padding_ms`; the local pre-roll setting is stored for local segmentation (used by Whisper, pending)

### M2.3 — OpenAI Realtime transcription
- [x] GA transcription session over WebSocket (`ClientWebSocket`), one session per channel, 24 kHz PCM16 appends (≥100 ms batches)
- [x] Partial (delta) and final (completed) events, channel labels, session-clock timestamps, item ids, out-of-order / duplicate / late-event handling
- [x] Language modes (en / zh / auto; `languages` array for models that accept it), vocabulary only via documented per-model fields
- [x] Reconnection with backoff, rate-limit handling, connect timeout, auth failure (fatal), key redaction, cancellation
- [x] Transcription settings page: provider, model id (editable + capability notes), endpoint, DPAPI key, connection test, language, vocabulary, noise reduction, server VAD, live status
- [x] Real captions in session page and overlay (existing LiveSessionState path); mock answers labelled "MOCK RESPONSE"
- [ ] Real OpenAI cloud test executed — **not run** (no API key on the dev PC); opt-in test exists

### M2.4 — Process capture, Whisper, diagnostics
- [x] Application (process-tree) loopback via NAudio 3.3 `WithProcessLoopback`, OS check (build 20348+), app picker for running meeting apps, no silent scope broadening
- [x] Real hardware: tone from a child process captured at −22 dBFS while a silent sibling captured −99 dBFS (isolation verified)
- [~] Compatibility: activation verified on Chrome (40 procs), Edge (9), new Teams; no meeting audio was playing, Zoom not installed — **meeting-audio capture not verified**
- [ ] Local Whisper.net provider — **pending** (deferred: model download + native runtime; ADR 25)
- [x] Diagnostics: formats, captured / queued / dropped audio, queue depth, levels, VAD, WebSocket state, reconnects, first-partial / final latency, question-detection latency, CPU / memory

### Hardware results (dev PC, Windows 11 build 26200, Realtek audio) — opt-in tests
- Devices: Jack Mic (active, default + comms), Headphones (default output), Speakers; USB mic / Stereo Mix disabled; mix format 48 kHz 2 ch float
- Mic capture: 2.89 s → 16 kHz, state correctly reported as Silent, 0 drops, reported latency 100 ms, level −100 dBFS (**digital silence: no mic signal on that jack** — capture path works, mic signal unverified)
- Loopback capture: 2.97 s → 24 kHz, 0 drops, **real signal at −24.6 dBFS** (the parallel tone test was playing); this driver delivers callbacks even when idle
- All hardware tests re-run after switching endpoint capture to NAudio 3.3 `WasapiRecorder` (the classic `WasapiCapture` / `WasapiLoopbackCapture` are obsolete in 3.3): 5 / 5 passed
- Process loopback: see M2.4

## Milestone 3 — AI providers, conversation intelligence, prompt management (full brief) ✅ code complete · real-provider verification PENDING

Baseline before the full-brief pass (2026-12-02): build clean, 248 unit + 32 integration tests passing (12 opt-in skipped).
Final: build clean, 405 unit + 38 integration tests passing (13 opt-in skipped). Not a git repository, so no diff log.

### M3.1 Real AI providers
- [x] Anthropic (official C# SDK 13.16.0) and OpenAI / DeepSeek / Ollama / custom OpenAI-compatible adapters: streaming **and** non-streaming, model listing, `LlmResponseStarted` marker
- [x] Separate connection timeout and overall timeout; pooled long-lived HttpClients per connect timeout (`HttpClientPool`)
- [x] Errors: authentication, model not found, rate limited (+ `Retry-After` / `x-ratelimit-reset-*`), insufficient balance (402 / `insufficient_quota` / credit balance), timeout, malformed stream, response too large (24 000 chars), refusal; user-facing advice per kind; key redaction
- [x] AI Providers page: enable/disable, connect + overall timeout, Refresh models, Test connection, **Test generation** (measured), health + per-provider stats, reset health, data-recipient banner, confirmation before switching provider mid-session, optional task routing
- [x] `ProviderRouter` + `GenerationRunner`: single provider by default, fallback chain (only before the first token, never spliced), circuit breaker / cooldown, no endless retries, per-provider counters

### M3.2 Conversation intelligence
- [x] `DialogueAnalyzer`: technical, explanation, example, comparison, follow-up, behavioral, experience, architecture/design, debugging, clarification request, introduction, closing, general conversation, minor statements (ignored); implicit invitations without "?"; English / Mandarin / mixed
- [x] Optional LLM-assisted classification of low-confidence remarks only (off by default; one short request; AI-authorization gated)
- [x] Configurable question-completion window, answer delay (trailing fragments merged), follow-up window; one answer per utterance id
- [x] Bounded memory (turns, questions, suggestions, concepts, condensed older-turn summary, unresolved topics); 1 500-turn / 2-hour simulation test
- [x] `ContextBuilder`: token budget with per-part caps, recent complete turns preferred, rolling summary, labelled verified facts / candidate statements / AI suggestions / inferred context; context stats in Diagnostics

### M3.3 Natural bilingual generation
- [x] Styles: natural, short, detailed, behavioral, technical clarification, architecture; lengths very short / short / natural / detailed, changeable live (Session page + Language page)
- [x] Dialogue-specific protocol guidance; A/F/K spoken vs C reference notes
- [x] Parser hardening: duplicate indexes renumbered, mislabelled languages corrected and flagged, missing-translation flag, raw output surfaced
- [x] Generation status (Idle → Listening → Transcribing → Processing → Generating → Streaming → Completed / Cancelled / Provider unavailable) shared by page and overlay; Alternative / Clarifying questions / Cancel / language and length switch
- [x] Latency breakdown: detection, context, prompt, connect, first token, first sentence, first Mandarin, first aligned pair, complete, Pinyin, UI render; UI event batching
- [x] Technical Pinyin corpus (58 terms, 量 liàng/liáng overrides) with regression tests

### M3.4 Prompt management
- [x] 10 built-in profiles (default + general, Unity, Godot C#, multiplayer, senior C#, behavioral, architecture, bilingual, custom) as versioned resources; deleted built-ins stay deleted until "Restore built-ins"
- [x] New default conversational prompt; variables `conversation_summary`, `dialogue_type`, `response_length`, `technical_domain`, `target_engine`, `networking_framework`
- [x] Template validation (unknown variables with suggestions, malformed braces, missing conversation context) blocks saving on errors; AvalonEdit editor with `{{variable}}` highlighting and insertion
- [x] Version comparison (line diff) incl. built-in original and app default
- [x] Prompt Playground on the live pipeline: provider, model, domain, test experience, previous conversation, language, order, Pinyin format, style, length, sample-question bank (27), composed prompt, measured connect / tokens, A/B comparison

### M3.5 Additional providers and subscription investigation
- [x] DeepSeek, Ollama, custom endpoints (implemented, deterministic tests)
- [x] `docs/AI_PROVIDER_COMPATIBILITY.md`: Claude subscription / Agent SDK login not permitted; Codex ChatGPT plan not documented for third-party apps; Cursor unverified + agent with tool access → no subscription adapters (shown in-app)

### M3.6 Reliability and evaluation
- [x] SQLite schema v3: suggestion status (in progress → completed / cancelled / failed; interrupted after a crash), dialogue type, prompt profile + version, answer language, variant, request / completion time, tokens, cost, error; v2 → v3 migration test
- [x] Diagnostics: provider, model, key / authentication / connection state, request counters, fallbacks, rate-limit events, tokens, cost, context size, latency breakdown with P50 / P95 / max, error guide, latency benchmark (explicit action)
- [x] Evaluation corpus (84 questions, 10 domains), structural evaluator, full-corpus mock run in four language modes, opt-in report generator, `docs/ANSWER_QUALITY_EVALUATION.md`
- [ ] **Real provider verification** — not executed: no API key / local model on the dev PC. Opt-in: `GDIA_LLM_TESTS=1` (+ keys), `GDIA_EVAL_REPORT` (+ `GDIA_EVAL_PROVIDER`), Diagnostics → Run benchmark
- [ ] **Real latency P50 / P95** — pending the same; mock-pipeline figures are documented and labelled as such
- [ ] LLM-based conversation summarization (task route exists; deterministic rolling summary used) — deferred

### UI restyle (between M3 and M4) ✅
- [x] Design tokens in `Resources/Themes/Palette.{Dark,Light}.xaml` (default theme: Follow Windows; dark and light available); `ThemeService` swaps the palette, follows the Windows app mode in "Follow Windows", and pins WPF-UI accents to the palette accent
- [x] New shell: grouped sidebar (Workspace / Configure / System), page header with title, subtitle and status chips (capture, transcription, AI provider), session status card
- [x] Dashboard (hero, stat tiles, quick-start cards, recent sessions), Interview Session (control panel, speaker-pill transcript, answer cards), overlay, Session History and Prompt Editor restyled; all other pages use the shared card/typography styles
- [x] Opt-in screenshot harness (`GDIA_SCREENSHOT_DIR`, optional `GDIA_SCREENSHOT_THEME=Light`) renders every page + overlay offscreen; verified dark and light. No stealth / capture-exclusion feature added

## Milestone 4 — Knowledge base, candidate intelligence, RAG, AI mock interviews ✅ code complete · model-level verification PENDING

Verified 2026-12-02: `dotnet build` 0 warnings / 0 errors; unit 503 passed + 1 opt-in report test
(passes when enabled); integration 40 (27 passed, 13 opt-in skipped). Every page renders in the UI
smoke test and the screenshot harness (dark theme reviewed). Retrieval quality and latency are
**measured** (docs/KNOWLEDGE_RETRIEVAL_EVALUATION.md). No real AI provider was available, so model
behaviour (answer grounding, extraction quality, interviewer and evaluator quality) is verified only at
pipeline level with recording / scripted / offline mock providers.

### M4.1 Audit, storage, profiles foundation
- [x] Audit: build clean, 405 + 39 tests green before M4; Candidate Profile was a single settings record; Knowledge / Mock pages were placeholders; `{{retrieved_knowledge}}` was never filled; the Knowledge project was empty
- [x] Core abstractions: `IDocumentParser`, `IDocumentChunker`, `IKnowledgeRepository`, `IKnowledgeRetriever`, `IKnowledgeRanker`, `IEmbeddingProvider`, `IKnowledgeContextBuilder`, `ICandidateProfileRepository`, `IJobProfileRepository`, `IMockInterviewRepository`, `IPreparationReportRepository`, `IMockInterviewEngine`, `IInterviewEvaluationService` (the importer / indexer is the concrete `KnowledgeIndexer` in the Knowledge project, where its option types live)
- [x] Schema v4 (additive migration, FKs, cascades, FTS5 triggers): candidate profiles / facts / projects, job profiles / requirements, collections, documents (with stored extracted sections), chunks, FTS index, embeddings, terminology, answer sources, mock sessions / turns, preparation reports; v3 → v4 migration test keeps existing rows
- [x] Owners (technical, candidate experience, project, employment, job, company, study notes, preparation, transcripts) and trust levels with provenance, versions and timestamps
- [x] Multiple candidate profiles: CRUD, duplicate, rename, active profile, JSON import / export, search; one-time migration of the settings profile (approved facts, source "settings-migration"); approved facts / verified projects mirrored into the prompt profile
- [x] Deleting a profile removes facts, projects, its documents (chunks, embeddings) and preparation reports (test)

### M4.2 Ingestion
- [x] Parsers: TXT, Markdown (front matter, heading paths, whole code blocks), C# / GDScript / shaders / JSON / YAML / XML / config, safe HTML (scripts / styles / frames removed, links not followed), PDF (PdfPig; per page; scanned PDFs reported as not importable, no OCR), DOCX (Open XML SDK, read-only; headings, lists, tables); UTF-8 / UTF-16 / GB18030 / Latin-1; binary rejected
- [x] Structure-aware chunking (target 500 / max 800 / overlap 60 tokens, configurable; never across headings; code kept whole; page ranges; SHA-256 per chunk)
- [x] Pipeline: hashing, duplicate skip, changed-file replace, incremental re-index, rebuild from stored text, failure records, progress, cancellation, limits (file size, characters, pages, files per import)
- [x] Safety: secret redaction, prompt-injection flagging, credential / cache / VCS / Unity / Godot exclusions + custom globs, device-path and symlink refusal, folder confinement; nothing executed
- [x] Knowledge packs: 17 original summaries (Unity, Unity performance, Godot C#, C#, multiplayer EN + ZH, NGO, Netcode for Entities, Mirror, FishNet, Photon PUN / Fusion / Quantum, Godot MultiplayerAPI, architecture, performance, interview technique) with source URLs, versions and licenses; idempotent install; automatic re-index on content / index-format change
- [x] Default collections (14) with CRUD, enable / disable, engine / framework / trust settings, stats, document and chunk inspection

### M4.3 Retrieval
- [x] SQLite FTS5 over pre-tokenized text (English stemming + identifier splitting, CJK bigrams, bilingual terminology tags, 74 built-in terms + user terms); FTS syntax cannot be injected
- [x] Context-aware ranking: engine / framework mismatch penalties unless comparing, matching boosts, generic-question preference for engine-neutral docs, terminology and heading matches, trust factors, version caution; reasons recorded per chunk
- [x] Relevance gate, relative cutoff, de-duplication, per-document cap, token budget, no-result handling with reason; profile-owned documents only for the active profile; job-associated collections
- [x] Optional embeddings: local feature hashing (offline, not semantic) and OpenAI-compatible endpoints (local Ollama / remote with explicit permission and DPAPI key); hybrid fusion; vectors cached in memory; per-stage timings
- [~] Semantic retrieval with a real multilingual model (bge-m3 via Ollama) — implemented and unit-tested with the hashing provider; **quality not measured** (no model installed). In-process ONNX evaluated and deferred (documented in docs/KNOWLEDGE_BASE.md)
- [x] Evaluation: 144-query dataset (English, Mandarin, mixed, engine-filtered, ambiguous, no-result, conflicting), P@K, R@K, MRR, hit rate, no-result accuracy, conflict handling, latency, context size; lexical vs hybrid; measured report + regression floors; in-app benchmark on Diagnostics

### M4.4 Grounded generation and sources
- [x] Live answers retrieve with a hard timeout (default 400 ms; tested) and continue without knowledge on timeout / failure; Diagnostics counts both
- [x] Snippets labelled `K1…` with title, heading, version and trust; cautions for mixed engines / frameworks, version mismatch and unverified sources; fenced as untrusted; templates without `{{retrieved_knowledge}}` still receive the block
- [x] Fixed policy rule: citations only in reference-note lines, never in spoken lines; documents are never candidate experience; never invent sources
- [x] Answer source panel (expandable, under each answer; setting to hide); sources stored per suggestion (`suggestion_sources`, deleted with the session or the document)
- [x] Grounded-answer pipeline evaluation: with / without retrieval, incomplete candidate information, prompt-injection document (`GroundedAnswerEvaluationTests`)
- [ ] Model-level grounded-answer evaluation with a real provider — not run (no API key)
- [x] Session History shows the stored sources of each suggestion (collapsible panel: citation, document › heading, collection, location, trust, score; integration test)

### M4.5 Candidate intelligence, job profiles, preparation
- [x] Resume import (PDF / DOCX / TXT / MD) with local structured extraction (EN / ZH headings, employment with dates and bullets, technologies, education, certifications, spoken languages, stated years); every fact unverified with excerpt; review UI (approve / reject / correct / delete / add)
- [x] Optional AI extraction: explicit setting + per-request confirmation naming provider and model; at most 12,000 characters; facts discarded unless their quoted evidence is in the resume (tested); requirements discarded unless grounded in the posting (tested)
- [x] Project experience library (all fields), read-only folder import into the profile's documents; projects stay drafts until verified
- [x] Job profiles (all fields, import JD from file, active job feeds prompt role / seniority / JD and retrieval engine / framework / collections); heuristic requirement extraction into the seven categories; review UI
- [x] Candidate-to-job comparison (strong / partial / missing, evidence, needs-confirmation, topics to study, gaps) using approved data only (tested)
- [x] Interview Preparation page: 8 sections (verified facts, role summary, comparison and Mandarin vocabulary computed locally; likely questions, talking points, study plan, questions to ask by AI), each labelled and regenerable; saved / reopened / exported / deleted with the profile
- [ ] Model-level quality of AI sections and AI extraction — not measured (no API key)

### M4.6 Mock interviews
- [x] Roles (10 + custom), levels (5), 14 categories, durations 15–90 + custom, candidate / job context, knowledge grounding
- [x] Adaptive progression in code: difficulty band per level, up / down rules, one follow-up per main question on partial answers / missing concepts, category rotation, no repeats; offline question bank fallback (labelled)
- [x] Evaluation: six dimensions with mandatory evidence, clamping, low-confidence rules (short answers, Mandarin-aware word count, transcript confidence, missing evidence), no accent / pronunciation penalties (policy), assisted marking, "AI-assisted practice assessment" labels
- [x] Coaching mode help (hint, key concepts, clarification, example, simpler, more detail), bilingual with local Pinyin
- [x] Interview language (EN / ZH / mixed) separate from coaching language (EN / ZH / both); original question shown separately from its translation
- [x] Report (computed averages, categories, strengths / weaknesses, vocabulary with Pinyin, counts + AI summary), stored and reopenable; history with role / category filters; progress only from completed interviews, no trend with fewer than two
- [~] Voice mode through the existing transcription pipeline (transcription-only, consent, candidate channel) — implemented; not verified with a real microphone and provider
- [~] Read questions aloud (Windows System.Speech, local) — implemented; not covered by automated tests

### M4.7 Settings, diagnostics, privacy, docs
- [x] Knowledge & Retrieval settings page (retrieval, chunking, limits, exclusions, embeddings, AI extraction, terminology editor) with data-handling disclosure
- [x] Diagnostics: knowledge totals, embedding status, retrieval latency P50 / P95, timeouts / failures, last retrieval stage timings, retrieval benchmark
- [x] Privacy: "Delete profiles & knowledge data" (packs kept, VACUUM; tested); data-handling facts
- [x] Docs: KNOWLEDGE_BASE.md (architecture, ingestion, embeddings), CANDIDATE_AND_JOB_PROFILES.md, MOCK_INTERVIEWS.md, PRIVACY_AND_DATA.md, KNOWLEDGE_RETRIEVAL_EVALUATION.md; ANSWER_QUALITY_EVALUATION.md, ARCHITECTURE.md, README.md, CLAUDE.md updated
- [~] Retention days apply to sessions (and their answer sources); mock interviews and preparation reports are kept until deleted

## Milestone 5 — Production hardening, exports, performance, release ✅ beta · real-world verification PENDING

Pre-implementation audit and issue list: docs/RELEASE_READINESS_AUDIT.md (baseline: build clean, unit 504,
integration 40). Not a git repository, so no diff log.

### M5.1 Audit, data model, data safety
- [x] Release-readiness audit with P0–P3 issues (docs/RELEASE_READINESS_AUDIT.md)
- [x] Schema v5 (additive): session metadata, transcript corrections overlay, summaries, indexes; migration test
- [x] Pre-migration copy via SQLite backup API; transactional migrations; startup error never deletes data
- [x] Crash recovery: open sessions marked Interrupted at start-up, never resumed; single-instance mutex
- [x] Debounced, atomic settings writes flushed on exit (slider chatter fixed)
- [x] Stop no longer loses finals already transcribed (in-flight write + queued finals); regression test

### M5.2 Export
- [x] Export model + builder (dialogue, AI suggestions, summary, mock report kept distinct and labelled)
- [x] TXT, Markdown, JSON, CSV (formula guard), SRT, DOCX (eastAsia font), PDF (installed CJK fonts, subset embedding, fsType check)
- [x] ExportService: validation, `.partial` + move, no silent overwrite, error messages (disk full, access denied, in use)
- [x] Export dialog with content / language / Pinyin / formatting options, live preview, Save dialog, default file name
- [x] Bilingual regression fixtures incl. PDF round trip (PdfPig) with Chinese + Pinyin
- [ ] Manual check: open exported DOCX / PDF in Microsoft Word and a PDF viewer

### M5.3 History, corrections, summaries
- [x] Search, filters, sort, paging (50), favourites, tags, details, interrupted badge
- [x] Edit / merge / split / remove / restore lines; original kept; Pinyin recomputed
- [x] Hierarchical summaries with provider confirmation; edit / revert / delete; no hiring-outcome inference
- [~] Summary quality verified with the mock provider only

### M5.4 Reliability and performance
- [x] Provider: one same-provider retry before the first token (bounded backoff, short Retry-After), status shown; tests
- [x] Performance harness (opt-in) with 5 language configurations, simulated provider, SQLite, Pinyin, export, live-state cost
- [x] Long-session stability 30 / 60 / 120 / 240 min (simulated), 30 start/stop cycles; 60-min + 15-cycle tests always on
- [x] Startup measured (published exe, cold-ish / warm, phases, memory); ReadyToRun adopted (−17 % warm)
- [x] docs/PERFORMANCE_BASELINE.md and docs/PERFORMANCE_RESULTS.md (measured numbers only)
- [ ] Real-provider and real-transcription latency (no keys)
- [~] Offline operation: mock-only mode and simulated provider / network failures tested; not tested with the network unplugged
- [~] Audio reliability reviewed (auto-restart, default-device follow, drop-oldest queues, reconnects); meeting-app matrix documented as **not verified**

### M5.5 UX
- [x] Onboarding wizard (11 steps, skippable, reopenable, mock demo, neutral AI test)
- [x] Overlay: lock / pin, background opacity, caption line spacing, opt-in follow-streaming with pause, restore defaults, accessible names
- [x] Privacy page: what leaves this computer, backup / validate / restore, clear logs / temp files / stored keys
- [x] Diagnostics: version details, start-up phases, database integrity, sanitized diagnostic report (preview, save, never uploaded), log level + retention
- [x] Dark-theme screenshot review of changed pages
- [x] Session problems are visible, not only in the status log (2026-12-02, after a real test produced nothing silently):
  "Session problem" banner on the session page and overlay (`LiveSessionState.AlertText`; red when transcription stopped,
  amber while it may recover; cleared by the next final / reconnect / completed answer); OpenAI "no credits" / quota
  errors are fatal with an actionable message instead of failing every utterance; Mock capture + a real transcription
  provider blocks Start with an "Open Audio settings" fix (`SessionReadiness.CheckCapture`)
- [x] Close to tray (`TrayService`, WinForms `NotifyIcon`): closing the main window hides it, tray menu Open / Quit,
  confirm Quit while recording, sign-out not blocked, second launch shows the running window; tests use a fake icon
- [ ] P3 polish: friendly labels instead of enum names in some combo boxes (see audit)

### M5.6 Security, dependencies, backup
- [x] Security review (docs/PRIVACY_AND_SECURITY.md, 23 checks)
- [x] Dependency + license audit (0 vulnerable / deprecated; Pkcs pinned), THIRD_PARTY_NOTICES.md generated
- [x] Backup / restore (`.gdiabackup`): manifest, hashes, integrity check, optional AES-GCM, no credentials, preview, safety copy

### M5.7 Release
- [x] Versioning 0.9.0-beta.1 (Directory.Build.props), CHANGELOG.md
- [x] App icon (generated), portable mode (`portable.marker`)
- [x] scripts/publish.ps1: tests, self-contained win-x64, forbidden-file audit, smoke test (published + portable), ZIP, SHA256SUMS, release manifest
- [x] installer/GameDevInterviewAssistant.iss + scripts/build-installer.ps1: built and silently test-installed (install → smoke test → uninstall) in GitHub Actions
- [x] .github/workflows/release.yml: tag → tests, package, installer, draft GitHub Release; packaging changes on main → dry run
- [ ] Installer: interactive wizard, upgrade over an older version, uninstall data prompt (manual)
- [ ] Code signing (no certificate; releases labelled unsigned)
- [x] Update mechanism: deferred, design documented
- [x] Docs: user, installation, configuration, audio, language/Pinyin, prompts, knowledge, mock, export, troubleshooting, privacy/security, backup, performance, dependency, readiness, acceptance
- [ ] Acceptance scenarios A, C, D, G, I with real providers / devices / installer (docs/ACCEPTANCE_TEST_PLAN.md)

## Live Coding (post-M5 feature) ✅ implemented · real-provider verification PENDING

- [x] Multimodal messages (`LlmMessage.Images`): Anthropic image blocks, OpenAI-compatible `image_url` parts only when
      the profile accepts images (otherwise refused, never dropped); tests
- [x] Active-window capture (`WindowCapture`: PrintWindow → BitBlt fallback, DWM frame crop, own window refused),
      downscale to 1568 px long edge, PNG, fingerprint; tests + opt-in real capture (`GDIA_HARDWARE_TESTS`)
- [x] `CodingPageSet`: same-view replace, max 10 / drop oldest, remove / clear, debounced auto-send; tests
- [x] `CodingProtocol` (fixed policy, talk-track + `CODE|lang … END_CODE` protocol, fenced untrusted text) and
      `CodingStreamParser` (chunk-independent, markdown-fence tolerant, runaway cut); tests
- [x] Coordinator: `SessionKind.LiveCoding`, `LlmTask.LiveCoding`, questions → coding updates (toggle), page sends,
      gates (AI authorized, not transcription-only, not paused), image-capable routing, persistence; tests
- [x] Schema v6 (`suggestions.code`, `code_language`), idempotent additive migration; test
- [x] Live Coding page, overlay Say + Code sections, Copy, hotkeys (configurable), Session History code; UiSmokeTests
- [x] Mock provider canned coding answer (all five languages)
- [ ] Real Claude / OpenAI vision run against a real editor capture (opt-in, manual)
- [ ] Export: suggested code is not yet included in exports (talk track is)
- [ ] Optional "save screenshots with the session" (screenshots are memory-only today)

## Known issues / tech debt

- Microphone pick-up of system playback (measured on the dev PC: Jack Mic + Headphones on one Realtek combo jack, ~-33 dB coupling; Windows AEC unavailable on that driver). The app never mixes channels, but leaked playback is transcribed on the candidate channel. Mitigation options: separate USB mic, lower headphone volume, or a future cross-channel echo gate.
- Audio-page test buttons were disabled while running (fixed: commands allow concurrent execution; regression test added).
- (Fixed in M5) Settings were written on every slider tick; writes are now debounced.
- M5 audit P3 items (enum names in combo boxes, "Original language" export option equal to bilingual,
  `GDIA_EVAL_REPORT` dual meaning, slider ranges narrower than stored ranges): docs/RELEASE_READINESS_AUDIT.md.
- WPF markup compilation fails if the same project is built from shells that report different drive-letter casing (`d:` vs `D:`). Build from PowerShell / VS; if it happens, delete `src/InterviewAssistant.App/obj`.
- Pinyin: 一/不 sandhi inconsistency and neutral-tone words (东西, 意思) come from the library; see ARCHITECTURE §4.
