# Configuration guide

Where GameDev Interview Assistant (0.9.0-beta.1) keeps its settings, and what each settings page
does. Defaults and ranges below are taken from the code (`AppSettings.cs` and the settings pages).

Related: [User guide](USER_GUIDE.md) · [Audio setup](AUDIO_SETUP_GUIDE.md) ·
[AI provider compatibility](AI_PROVIDER_COMPATIBILITY.md) · [Privacy and security](PRIVACY_AND_SECURITY.md) ·
[Language and Pinyin](LANGUAGE_AND_PINYIN_GUIDE.md) · [Prompt management](PROMPT_MANAGEMENT_GUIDE.md) ·
[Troubleshooting](TROUBLESHOOTING.md)

---

## 1. Where data lives

### Installed (default)

All data is under one folder, `%LOCALAPPDATA%\GameDevInterviewAssistant\`:

| Path | Contents |
|---|---|
| `settings.json` | All non-secret settings. Never contains API keys. |
| `secrets\*.bin` | API keys, each encrypted with Windows DPAPI (current user) plus an app-specific entropy. They can only be decrypted by the same Windows account. |
| `sessions.db` | SQLite database: sessions, transcripts, suggestions, prompt profiles, candidate / job profiles, knowledge base. |
| `logs\` | Daily log files (`app-*.log`). |

**Privacy → Open data folder** opens this folder; the page also shows its path.

### Portable mode

If a file named **`portable.marker`** exists next to `GameDevInterviewAssistant.exe`, the app
stores everything in a **`Data`** folder next to the exe (`<app folder>\Data\settings.json`,
`Data\secrets\`, `Data\sessions.db`, `Data\logs\`) instead of `%LOCALAPPDATA%`. The folder must be
writable. DPAPI-encrypted keys still only work for the Windows account that saved them, so
re-enter API keys after moving a portable copy to another PC or user.

### How settings are saved

* Most pages save as soon as you change a value. **AI Providers**, **Privacy** and
  **Knowledge & Retrieval** have an explicit **Save** / **Save settings** button; the Transcription
  page saves the key and vocabulary with **Save key** / **Save vocabulary**.
* Changes apply in memory immediately; the file write is **debounced** (rapid changes such as
  slider drags are coalesced into one write about **400 ms** later). Pending writes are flushed
  when the app exits.
* Writes are atomic (temporary file + replace). On load every value is clamped to its valid range
  and missing sections are restored with defaults.
* If `settings.json` is unreadable, it is copied to `settings.json.corrupt-<timestamp>` and the
  app starts with defaults.

**Editing `settings.json` by hand while the app is running is not supported** — the app
overwrites the file with its in-memory settings. Close the app first if you need to edit it.
Enum values are stored as names (for example `"LogLevel": "Debug"`).

## 2. First-run setup guide

On first launch (until it is completed) a step-by-step **setup guide** opens: Welcome, Recording
and assistance permissions, Microphone and system audio, Transcription provider, AI provider,
Answer language and Pinyin, Overlay and appearance, Prompt profile, Candidate profile (optional),
Job profile (optional), Done. Every step can be skipped; skipped steps are remembered.
Reopen it at any time from the **Dashboard → Setup guide** card.

The app starts in demo mode: **Mock** audio, **Mock** transcription and the
**Mock (offline, deterministic)** AI provider, so nothing needs an account or key.

The **Theme** (**Follow Windows** (default), **Dark**, **Light**) is set on the Dashboard's
**Appearance** card or in the setup guide.

## 3. Settings pages

The sidebar groups pages into **Workspace**, **Configure** and **System**. Settings pages are
described below in navigation order.

### AI Providers (Configure)

"Models that generate coaching answers. API keys are encrypted with Windows DPAPI."

| Option | Default / range |
|---|---|
| **Profile name** | — |
| **Provider type**: Mock (offline, deterministic), Anthropic (Claude API), OpenAI, DeepSeek, Ollama (local), Custom OpenAI-compatible endpoint | Mock profile is pre-installed and active |
| **Authentication method**: API key (stored with Windows DPAPI) / None (local server) | API key |
| **API key** | Never displayed after saving; **Remove stored key** deletes it. |
| **Endpoint URL** | https required; plain http only for localhost (e.g. Ollama). |
| **Model identifier** (+ **Refresh models**) | — |
| **Temperature** | 0.4 (0–2) |
| **Max output tokens** | 700 (16–32,000) |
| **Connect timeout (s)** | 10 (2–120) |
| **Overall timeout (s)** | 60 (5–600) |
| **Stream responses (show sentences as they arrive)** | On |
| **Send temperature (turn off if the model rejects it)** | On (never sent to Claude) |
| **Effort** (Claude only): low / medium / high | low |
| **Your prices, USD per million tokens** (Input / Output) | Empty; optional, only for cost estimates. No built-in price list. |
| **Fallback provider** | (none). Used only if this provider fails before producing any output. |
| **Enabled** | On. Disabled profiles are never used. |

Buttons: **Save**, **Set as active**, **Test connection**, **Test generation**, **Delete**,
**Reset health**. **Task routing (optional)** can send specific tasks (ambiguous-question
classification, mock interviewer, answer evaluation, preparation report, AI extraction) to another
profile; default for all is **Active provider (default)**.

The app uses API keys or a local server only; it never uses consumer subscription logins. No real
provider was tested on the development PC — see [AI provider compatibility](AI_PROVIDER_COMPATIBILITY.md).

### Audio (Configure)

"Microphone and system audio are captured as two independent streams." Full walkthrough:
[Audio setup](AUDIO_SETUP_GUIDE.md).

| Option | Default / range |
|---|---|
| **Capture mode**: Mock audio (scripted demo, no recording) / Windows audio devices (WASAPI) | Mock |
| **Capture and transcribe my microphone** | On |
| **Microphone** | Follow Windows default microphone (or default communications microphone, or a specific device) |
| Interviewer source: Selected output device (all sounds on it) / A specific application (process loopback) | Selected output device |
| **Output device to capture (loopback)** | Follow Windows default output device |
| **Application executable name** (process loopback, e.g. `chrome`, `ms-teams`, `Zoom`) | Empty |
| **Detect speech locally (meters, diagnostics, local segmentation)** | On |
| Sensitivity (dB above background noise) | 10 (3–30) |
| Silence threshold (dBFS) | −50 (−80 to −20) |
| Speech ends after … ms of silence | 700 (200–3,000) |
| Keep … ms before speech starts | 300 (0–1,000) |

Channels are always transcribed separately; raw audio is never stored.

### Transcription (Configure)

"Speech recognition, configured separately from the AI answer provider."

| Option | Default / range |
|---|---|
| **Provider**: Mock transcription (scripted demo, no audio used) / OpenAI Realtime transcription (cloud, sends audio to OpenAI) / Local Whisper (Whisper.net) — not available in this build | Mock |
| **Recognition language** | Automatic English / Mandarin (mixed speech allowed) |
| **API key** (OpenAI) | Stored with DPAPI; **Save key** / **Remove** |
| **Model identifier** | `gpt-4o-transcribe` |
| **WebSocket endpoint** | `wss://api.openai.com/v1/realtime?intent=transcription` |
| **Noise reduction**: Off / Near field (headset microphone) / Far field (laptop / room microphone) | Off |
| Server-side turn detection: Threshold | 0.50 (0–1) |
| End of turn after … ms of silence | 500 (200–3,000) |
| Keep … ms of audio before speech | 300 (0–1,000) |
| **Domain vocabulary** (one term per line) | Game-dev list (Unity, Godot, C#, MonoBehaviour, Netcode for GameObjects, …); **Restore game-dev defaults** |

Local Whisper is listed but not implemented; sessions cannot start with it. Vocabulary is sent only
through the parameter the selected model supports (some accept none). **Test connection** opens a
real connection but sends no audio.

### Language & Dialogue (Configure)

"Answer language, Pinyin and display. Changes apply instantly, even mid-session." Details:
[Language and Pinyin guide](LANGUAGE_AND_PINYIN_GUIDE.md).

| Option | Default / range |
|---|---|
| **Speech recognition language** | Automatic English / Mandarin detection (applies at next session start) |
| **Answer language** | Both English and Mandarin |
| **Bilingual display order** | Mandarin first |
| **Sentence-by-sentence bilingual alignment** | On |
| **Response style** | Natural spoken conversation |
| **Response length** | Natural (about 35–90 words) |
| **Question completion window** | 4,000 ms (slider 500–10,000) |
| **Answer delay** | 0 ms (0–3,000) |
| **Follow-up window** | 120 s (slider 15–600) |
| **Context budget** | about 3,000 tokens (slider 800–12,000) |
| **Suggest answers to introductions and closing questions** | On |
| **Ask the AI about ambiguous remarks (one short extra request each)** | Off |
| **Show Pinyin below each Mandarin sentence** | On |
| **Pinyin format** | Tone marks |
| **Pinyin color** | `#FF7FB2FF` |
| Font sizes **English / Mandarin / Pinyin** | 16 / 18 / 13 (8–48) |

The stored values accept slightly wider ranges than the sliders (question completion up to
15,000 ms, follow-up window up to 900 s, context budget up to 16,000 tokens).

### Prompt Editor (Configure)

Prompt profiles with append-only version history, validation, comparison and a playground. The
fixed application policy is shown but not editable. Context fields: Role (default
*Unity Developer*), Seniority (default *Mid-level*), Job description (empty). See
[Prompt management](PROMPT_MANAGEMENT_GUIDE.md).

### Knowledge & Retrieval (Configure)

"Retrieval, chunking, import limits, embeddings and bilingual terminology. Local by default."
Changes are stored with **Save settings**. See [Knowledge base](KNOWLEDGE_BASE.md).

| Option | Default / range |
|---|---|
| **Use the knowledge base** | On |
| **Ground live answers in retrieved knowledge** | On |
| **Ground mock interviews and preparation reports** | On |
| **Store which sources each suggestion used (deleted with the session)** | On |
| **Show the sources panel under answers** | On |
| **Mode**: Lexical / Semantic / Hybrid | Lexical |
| **Chunks per answer** | 5 (1–12) |
| **Candidates considered** | 16 (4–50) |
| **Knowledge token budget** | 900 (100–4,000) |
| **Minimum relevance (0–1)** | 0.15 |
| **Retrieval timeout (ms)** | 400 (50–5,000); on timeout the answer continues without knowledge |
| **Target chunk size (tokens)** | 500 (100–2,000) |
| **Maximum chunk size** | 800 (150–3,000; never below the target) |
| **Overlap (tokens)** | 60 (0–400) |
| **Maximum file size (MB)** | 25 (1–200) |
| **Maximum PDF pages** | 1,000 (1–10,000) |
| **Maximum files per import** | 2,000 (1–20,000) |
| Extra folder-import exclusions (glob per line) | Empty (max 200 patterns) |
| **Embedding provider**: None / LocalHashing / OpenAiCompatible | None |
| **Endpoint (OpenAI-compatible)** / **Model** | `http://localhost:11434/v1` / `bge-m3` |
| **Allow a remote (non-localhost) embedding endpoint to receive chunk text and questions** | Off |
| **Allow AI extraction of resume facts and job requirements (you confirm each request)** | Off |

The **Bilingual technical terminology** section lets you add English / Mandarin term pairs with
synonyms (**Add term**, **Save terms**).

### Candidate Profile and Job Profiles (Configure)

These pages hold data rather than settings; it is stored in `sessions.db`, not `settings.json`.

* **Candidate Profile** — profiles, resume import, facts to review, projects. Only facts you
  **Approve** and projects marked **I verified this project: it may be used as my experience**
  are used as your experience. **Use as active profile** selects the profile used in prompts.
* **Job Profiles** — job description, requirements, comparison with your profile. **Use for live
  sessions** makes a job active and copies its position title, seniority and job description into
  the prompt context; **Stop using for live sessions** clears the active job.

See [Candidate and job profiles](CANDIDATE_AND_JOB_PROFILES.md).

### Overlay (System)

"Floating window for captions and suggestions. It is visible to screen capture."

| Option | Default / range |
|---|---|
| **Overall opacity** | 92 % (20–100 %) |
| **Background opacity** (text stays solid) | 100 % (30–100 %) |
| **Lock position and size** | Off |
| **Follow streaming answers** (scrolling up pauses until you scroll back down) | Off |
| **Compact layout (answer sentences only)** | Off (expanded) |
| **Always on top** | On |
| **Don't take keyboard focus when clicked** | On |
| **Show my own captions** | On |
| **Show key technical concepts** | On |
| **Caption font size** | 14 (8–48) |
| **Caption line spacing** | 1.35× (1.00–2.00) |
| **Show / hide overlay** hotkey | `Ctrl+Alt+O` |
| **Toggle presentation privacy mode** hotkey | `Ctrl+Alt+P` |

Buttons: **Show overlay**, **Hide overlay**, **Reset position**, **Restore defaults**. Answer font
sizes and Pinyin colour are on the Language & Dialogue page. Size is clamped to 240–4,000 ×
120–4,000 px (default 520 × 640).

### Privacy (System)

"Local-first storage, retention and screen-sharing safety." Changes to the data-retention options
are stored with **Save**. See [Privacy and security](PRIVACY_AND_SECURITY.md).

| Option | Default / range |
|---|---|
| **Hide captions and suggestions in the overlay and session page** (presentation privacy mode) | — |
| **Store transcripts in session history** | On |
| **Store coaching suggestions in session history** | On |
| **Write transcript text to log files (debugging only; off by default)** | Off |
| **Delete sessions older than (days, 0 = keep until deleted)** | 0 (0–3,650); applied at start-up |

Also on this page: **Delete all sessions…**, **Delete profiles & knowledge data…**,
**Open data folder**, backup and restore (**Create backup…**, **Validate backup…**,
**Restore backup…**, optional password, **When restoring, also restore settings**), and clean-up
(**Clear diagnostic logs**, **Clear temporary files**, **Delete stored API keys…**). Backups never
include API keys.

### Diagnostics (System)

"Environment, component status and measured latency." Shows the runtime, data folder, Pinyin
engine status, global hotkeys, audio / transcription / question-detection measurements, retrieval
and answer latency, and provider request counts. Actions include **Check database integrity**,
**Prepare diagnostic report** / **Save report…** (no keys, prompts, transcripts or profile text;
never uploaded), **Run retrieval benchmark**, **Run benchmark** (sends 10 sample questions to the
active provider), **Refresh** and **Open log folder**.

#### Log level and retention

Set these under **Logging** on the Diagnostics page (stored in `settings.json` under `Diagnostics`):

| Control | Values | Default |
|---|---|---|
| **Log level** (`LogLevel`) | Debug, Information, Warning, Error | Information |
| **Keep log files for (days)** (`LogRetentionDays`) | 1–365 | 14 |

A new log level applies immediately. Log files older than the retention period are deleted at start-up. Transcript and answer text is never logged unless
**Write transcript text to log files** is on.

## 4. Environment variables (opt-in tests only)

The app itself reads no `GDIA_*` variables. These are used only by the test suites, so tests that
touch real hardware, cost money or write reports never run by accident. Unset = skipped.

| Variable | Test | Effect |
|---|---|---|
| `GDIA_HARDWARE_TESTS=1` | `HardwareAudioTests`, `HardwareEchoTests`, `HardwareProcessLoopbackTests` | Records a few seconds from real Windows audio devices (nothing stored or sent) and reports what the machine provides, including microphone pick-up of playback. |
| `GDIA_OPENAI_TESTS=1` (+ `OPENAI_API_KEY`, optional `GDIA_OPENAI_MODEL`) | `RealtimeTranscriptionPipelineTests` | Sends synthesized speech to OpenAI Realtime transcription. Needs an installed English TTS voice. |
| `GDIA_LLM_TESTS=1` (+ provider keys) | `RealLlmProviderTests` | Sends a sample question to real AI providers (costs money). Per provider: `ANTHROPIC_API_KEY` [`GDIA_ANTHROPIC_MODEL`]; `OPENAI_API_KEY` + `GDIA_OPENAI_CHAT_MODEL`; `DEEPSEEK_API_KEY` [`GDIA_DEEPSEEK_MODEL`]; `GDIA_OLLAMA_MODEL` [`GDIA_OLLAMA_URL`]. |
| `GDIA_PERF_REPORT=1` (optional `GDIA_PERF_REPORT_PATH`) | `PerformanceHarness` | Writes a performance report (default `%TEMP%\gdia-perf.md`). Mock-provider numbers measure the app's own processing only. |
| `GDIA_EVAL_REPORT=1` (optional `GDIA_EVAL_REPORT_PATH`) | `RetrievalEvaluationTests` (unit tests) | Writes the retrieval evaluation report (default `%TEMP%\gdia-retrieval-eval.md`). |
| `GDIA_EVAL_REPORT=<file.md>` (optional `GDIA_EVAL_PROVIDER`, `GDIA_EVAL_LANGUAGE`, `GDIA_EVAL_LIMIT`) | `AnswerQualityReport` (integration tests) | Writes the answer-quality report to that path. Default provider is the offline mock (pipeline check only); a real provider costs money. |
| `GDIA_SCREENSHOT_DIR=<dir>` (optional `GDIA_SCREENSHOT_THEME=Light`) | `ScreenshotHarness` | Renders every page and the overlay offscreen to PNG files with demo data. |

Note that `GDIA_EVAL_REPORT` means different things in the two test projects (`1` for the
retrieval report, a file path for the answer-quality report).

### For maintainers

* Real-device and network tests must stay opt-in and use `Assert.SkipUnless`.
* Run the screenshot harness with the query filter `-filter "/*/*/ScreenshotHarness/*"`.
* Settings are immutable records changed via `ISettingsService.UpdateAsync(s => s with { ... })`;
  add clamping for any new value in the relevant `Normalize()`.
