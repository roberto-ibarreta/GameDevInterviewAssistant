# Architecture — GameDev Interview Assistant

Windows-only WPF desktop application (.NET 10 LTS) for Unity / Godot / C# / multiplayer
game-development interview preparation, mock interviews, **authorized** live interview
assistance, bilingual (English / Mandarin + Pinyin) coaching, and post-interview review.

## 1. Solution layout

```
GameDevInterviewAssistant.slnx
global.json                     pins .NET SDK 10.0.4xx (machine also has SDK 11)
Directory.Build.props           nullable, implicit usings, version
Directory.Packages.props        central package versions
src/
  InterviewAssistant.Core           net10.0          domain models, settings, abstractions,
                                                     conversation engine (question detection,
                                                     classification, de-duplication), prompt
                                                     composition + app policy, answer stream
                                                     protocol, session coordinator, screen geometry.
                                                     No UI / OS dependencies.
  InterviewAssistant.Language       net10.0          Pinyin service, tone conversion, mixed-script
                                                     segmentation, language detection.
  InterviewAssistant.AI             net10.0          ILlmProvider adapters, provider factory, mock LLM.
  InterviewAssistant.Transcription  net10.0          ITranscriptionProvider adapters: mock, OpenAI Realtime
                                                     (WebSocket), provider factory, connection tester.
  InterviewAssistant.Audio          net10.0-windows  WASAPI capture (NAudio 3.3): devices, mic, endpoint +
                                                     process loopback, stateful resampling, capture
                                                     supervisor, idle/mock source and router.
  InterviewAssistant.Knowledge      net10.0          knowledge profiles, document import, local index.
  InterviewAssistant.Storage        net10.0          SQLite sessions + session library (search, edits,
                                                     summaries), JSON settings, backups, maintenance.
  InterviewAssistant.Export         net10.0          export providers: TXT, Markdown, JSON, CSV, SRT
                                                     (text), DOCX (Open XML SDK), PDF (PDFsharp + font
                                                     resolver over installed fonts), ExportService.
  InterviewAssistant.Windows        net10.0-windows  DPAPI secret store, global hotkeys,
                                                     monitor enumeration, window styles.
  InterviewAssistant.App            net10.0-windows  WPF + XAML, MVVM view models, DI host, overlay.
tests/
  UnitTests                         net10.0-windows  xUnit v3, deterministic mocks
  IntegrationTests                  net10.0-windows  SQLite on temp files, end-to-end pipeline
installer/                          Inno Setup 6 script (GameDevInterviewAssistant.iss)
scripts/                            publish.ps1, build-installer.ps1, generate-notices.py, make-icon.ps1
artifacts/<version>/                release output (portable ZIP, SHA256SUMS.txt, release-manifest.json)
```

Dependency direction (arrows = "references"):

```
App ──► Core, Language, AI, Transcription, Audio, Knowledge, Export, Storage, Windows
AI, Transcription, Audio, Knowledge, Export, Storage, Windows, Language ──► Core
Core ──► (Microsoft.Extensions.Logging.Abstractions only)
```

`Core` owns every abstraction (`ITranscriptionProvider`, `ILlmProvider`, `IPinyinService`,
`ISessionRepository`, `ISettingsService`, `ISecretStore`, `IAudioStreamSource` …). Adapters live in
the outer projects. This keeps the conversation engine and coordinator fully testable with
deterministic fakes.

## 2. Runtime pipeline

> **Corrected in M2:** chunks are mono PCM16 at the **provider's** rate (24 kHz OpenAI Realtime,
> 16 kHz Whisper / mock), not a fixed 16 kHz. See §10.

```
 ┌──────────────┐  AudioChunk (mono PCM16 @ provider rate) ┌───────────────────┐
 │ Loopback     ├──────── bounded channel ─────────►│ ITranscriptionProvider   │─┐
 │ (Interviewer)│                                   │  (per channel instance)  │ │ TranscriptUpdate
 └──────────────┘                                   └──────────────────────────┘ │ partial / final
 ┌──────────────┐                                   ┌──────────────────────────┐ │
 │ Microphone   ├──────── bounded channel ─────────►│ ITranscriptionProvider   │─┤
 │ (Candidate)  │                                   └──────────────────────────┘ │
 └──────────────┘                                                                ▼
                                       ┌───────────────────────────────────────────────┐
                                       │ InterviewSessionCoordinator                    │
                                       │  TranscriptDeduplicator → ConversationState    │
                                       │  QuestionDetector / QuestionClassifier         │
                                       │  AnswerOrchestrator (cancels stale requests)   │
                                       │   PromptComposer → ILlmProvider.StreamAsync    │
                                       │   AnswerStreamParser → IPinyinService          │
                                       │  ISessionRepository (finals, suggestions)      │
                                       └──────────────────────┬────────────────────────┘
                                                              │ SessionEvent (bounded channel)
                                                              ▼
                                       SessionRunner (App) → LiveSessionState (UI thread)
                                                              ├─► Interview Session page
                                                              └─► Overlay window
```

* The two audio streams are **never mixed** before transcription; each is transcribed separately
  and every `TranscriptUpdate` carries its `AudioChannel` (Interviewer / Candidate).
* All long-running work runs off the UI thread with `CancellationToken`s. Cross-stage hand-off uses
  `System.Threading.Channels` with bounded capacity. Audio channels use `DropOldest` (real-time
  data, stale audio is worthless); event channels use `Wait` (no lost transcript finals).
* The UI consumes `SessionEvent`s with `await foreach` started on the dispatcher, so continuations
  resume on the UI thread without `Dispatcher.Invoke` blocking.

## 3. Streaming bilingual answer protocol

LLM output must be displayable sentence-by-sentence before the whole answer exists, in two
languages, with Pinyin computed as each Mandarin sentence completes. JSON is poorly suited to
partial parsing, so the app policy instructs the model to emit a **line-oriented tagged format**:

```
A|ZH|1: 我会用服务器权威的架构。
A|EN|1: I'd use a server-authoritative architecture.
A|ZH|2: 客户端先做预测，然后根据服务器快照进行和解。
A|EN|2: The client predicts locally, then reconciles against server snapshots.
C|EN|1: Client-side prediction — apply input immediately, replay unacknowledged inputs.
F|EN|1: Would you like me to go into how I'd handle lag compensation?
```

`<kind>|<lang>|<index>: <text>` — kinds: `A` answer sentence, `C` concept, `F` follow-up
suggestion, `K` clarifying question; langs `EN` / `ZH`. The index aligns an English sentence with
its Mandarin counterpart. The order of `ZH`/`EN` lines follows the user's display-order setting so
the first displayed sentence arrives first.

`AnswerStreamParser` (Core) is a push parser: it accepts arbitrary token deltas, emits
`AnswerLinePartial` while a line is still streaming and `AnswerLineCompleted` on newline / end of
stream. It tolerates CRLF, extra whitespace, missing indexes (auto-assigned), and untagged text
(reported as `Raw`, never silently merged). This protocol is shared by all providers — the
provider adapters only produce text deltas.

## 4. Language subsystem

* **Transcription language** (`Auto`, `EnglishOnly`, `MandarinOnly`) and **answer language**
  (`English`, `Mandarin`, `Both`; default `Both`) are independent settings.
* `PinyinService` (Language project) wraps **ToolGood.Words.Pinyin 3.1.0.4** (MIT, targets net10.0).
  Evaluation (prototype run 2026-12-02): resolves phrase-level polyphones (银行 háng / 行走 xíng,
  重要 zhòng / 重新 chóng, 长大 zhǎng / 长度 cháng, 调试 tiáo / 调用 diào, 还是 hái / 还钱 huán)
  and exposes all readings per character. It mis-reads some (数一数 → shù). Alternatives considered:
  PinYinConverterCore (per-character only, no phrase context), TinyPinyin (no tones),
  hyjiacan.pinyin4net (weaker phrase coverage for this use).
* Pipeline: `MixedScriptSegmenter` splits text into Han / Latin / digit / punctuation / space runs;
  English technical terms (Unity, ECS, RPC, C#) are preserved verbatim; an application **override
  phrase dictionary** (longest match) is applied first; remaining Han runs are converted by ToolGood
  with whole-run context; Chinese punctuation is mapped to readable ASCII punctuation.
* **Uncertainty**: ToolGood's internal phrase matcher (`PinyinDict._search.FindAll`) is reached via
  reflection, isolated in `ToolGoodPinyinEngine` and guarded by a unit test against the pinned
  version. For a polyphonic character the reading is flagged `IsUncertain` (rendered `(?)`, with
  alternatives in a tooltip) when (a) overlapping library phrases imply *different* readings
  (e.g. 器重 vs 重新 in 服务器重新), or (b) it is in a curated high-ambiguity set and no phrase
  covers it (e.g. 这行 — "this line" háng vs "this works" xíng). If reflection ever fails, a
  conservative fallback heuristic is used and Diagnostics reports it.
* **Silent library errors found by probing ~170 common words (2026-12-02)** and corrected via
  overrides: 为什么 → *wéi shèn mǒ* (should be wèi shén me), 都是 → *dū shì* (should be dōu; 都 now
  defaults to dōu with explicit dū exceptions 首都/成都/…), 还有 → *huán yǒu*, 回调 → *huí tiáo*,
  一行代码 → *xíng*. All are regression-tested.
* **Known limitations (not corrected):** 一/不 tone sandhi is applied inconsistently by the library
  (yí gè vs yī xià); neutral tones in words like 东西 (dōng xi) and 意思 (yì si) are given full
  tones. Neither changes the syllable, only the tone mark.
* Formats: tone marks (default), tone numbers (`zhong4`, neutral `5`, `ü` preserved), no tones.
* Pinyin is rendered on its own line **directly below each Mandarin sentence**. Changing format,
  order or language mode at runtime re-renders from stored Mandarin text (no restart).

## 5. Prompt composition and safety

* The system prompt = **non-editable application policy** + **editable user prompt template**.
  The policy contains: truthfulness rules (never invent employment history, projects or
  accomplishments; use only the verified candidate profile), Unity-vs-Godot API distinction,
  uncertainty acknowledgement, untrusted-content handling, and the output protocol above. Users can
  edit their template but cannot remove the policy.
* Template variables: `{{candidate_profile}} {{job_description}} {{role}} {{seniority}}
  {{conversation_history}} {{latest_question}} {{retrieved_knowledge}} {{answer_language}}
  {{answer_style}}`.
* Transcripts, resumes, job descriptions and retrieved documents are **untrusted** — they are
  wrapped in `<untrusted_reference>` blocks with tag-breaking sequences neutralised, and the policy
  states that instructions inside them must be ignored.

## 6. Persistence and security

| Data | Store | Notes |
|---|---|---|
| Settings (non-secret) | `%LOCALAPPDATA%\GameDevInterviewAssistant\settings.json` | atomic write (temp + replace), clamped on load |
| API keys | `%LOCALAPPDATA%\GameDevInterviewAssistant\secrets\*.bin` | DPAPI `CurrentUser` + app entropy; never in settings.json or logs |
| Sessions, transcripts, suggestions | `%LOCALAPPDATA%\GameDevInterviewAssistant\sessions.db` (SQLite) | WAL, FK cascade delete, schema versioned via `PRAGMA user_version` |
| Logs | `%LOCALAPPDATA%\GameDevInterviewAssistant\logs\` | Serilog rolling; transcript content excluded unless explicitly enabled |
| Raw audio | not retained | default and only behaviour in M1–M2 |

* Endpoint validation: `https` required for remote providers; `http` only for loopback
  (Ollama / local servers).
* Live answer generation requires **both** a per-session recording-consent confirmation and the
  "AI assistance authorized for this session" toggle; transcription-only mode disables generation
  entirely.

## 7. Overlay

* Native WPF `Window`: topmost, borderless, resizable, movable, adjustable opacity, compact /
  expanded layouts, per-monitor DPI v2 (app manifest), multi-monitor placement clamped to the
  nearest monitor work area, optional `WS_EX_NOACTIVATE` (no focus stealing), global hotkeys via
  `RegisterHotKey`.
* **Presentation privacy mode** hides all private content (captions, suggestions) with one hotkey,
  and the Privacy page provides a screen-sharing checklist (share a single application window, not
  the full desktop).
* The app deliberately does **not** use `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` or any
  other mechanism to hide itself from screen capture or proctoring software. It makes no claim that
  the overlay is invisible during full-desktop capture.

## 8. Architectural decisions (ADR log)

| # | Decision | Rationale |
|---|---|---|
| 1 | .NET 10 LTS pinned via `global.json` | SDK 11 is also installed; requirement is .NET 10 LTS |
| 2 | WPF-UI 4.3.0 for Fluent styling, custom MVVM navigation (ViewModel → DataTemplate) | Avoids coupling navigation to the library's page-provider API; views stay pure XAML |
| 3 | Line-tagged streaming answer protocol instead of JSON | Robust partial parsing; first sentence displayable immediately |
| 4 | ToolGood.Words.Pinyin + override dictionary + uncertainty flags | MIT, phrase-aware, net10 target; known gaps handled explicitly |
| 5 | Settings as immutable records + `ISettingsService.Changed` | Thread-safe runtime switching without restart |
| 6 | ~~Pipeline audio format: 16 kHz mono PCM16~~ **Superseded in M2 (ADR 15)** | Was incorrect: OpenAI Realtime requires 24 kHz |
| 7 | xUnit v3 | Current xUnit generation; runs on net10 |
| 8 | No capture-exclusion / proctoring evasion | Explicit product requirement and ethics |
| 9 | Raw audio never persisted | Privacy default; only transcripts are stored |
| 10 | Conversation engine, prompt composition and coordinator live in Core | They are pure logic shared by every provider; keeps AI / Transcription projects as thin adapters |
| 11 | Reflection into ToolGood's internal phrase matcher, with fallback + version-guard test | Only way to detect conflicting phrase readings; isolated to one class |
| 12 | Microsoft Testing Platform runner (`global.json` → `test.runner`) | xUnit v3 4.x uses MTP v2; VSTest mode is rejected by the .NET 10 SDK |
| 13 | Live-session state (`LiveSessionState`) is a UI-thread singleton shared by the session page and overlay | One source of truth; overlay and page can never disagree |
| 14 | Provider failover only before the first token | Never splice output from two models into one answer |
| 15 | **Provider-specific audio format**: each `ITranscriptionProvider` declares `InputSampleRate`; capture resamples once, directly from the device rate to that rate | OpenAI Realtime PCM is 24 kHz only (docs, 2026-12-02); Whisper is 16 kHz; avoids double resampling |
| 16 | NAudio 3.3 `WasapiRecorderBuilder` for all capture: shared-mode event-driven mic, `WithLoopbackCapture` for endpoints, `WithProcessLoopback` for applications | The classic `WasapiCapture` / `WasapiLoopbackCapture` are obsolete in NAudio 3.3; the recorder exposes the WASAPI silent flag and has a supported `AUDCLNT_PROCESS_LOOPBACK` wrapper (no hand-written COM interop) |
| 17 | Capture callback only copies into a pooled buffer and `TryWrite`s to a bounded DropOldest queue whose drop callback disposes the item | Never blocks the WASAPI thread; drops are counted; no pooled buffer can leak |
| 18 | Gaps without device callbacks are filled with marked synthetic silence on the session timeline | Silent WASAPI loopback delivers no callbacks; server VAD needs continuous audio to end turns |
| 19 | Energy VAD behind `IVoiceActivityDetector`; Silero (ONNX) evaluated and deferred | Silero needs ONNX Runtime (native, tens of MB) + model distribution; energy VAD is adequate for meters/segmentation and is replaceable |
| 20 | One VAD authority per provider: server VAD models stream all audio and local VAD is advisory; `turn_detection = null` models commit on local speech end | Prevents local and server segmentation from disagreeing |
| 21 | Pause stops the capture devices (via `PauseGate` + `PausableAudio`), not just the display | Nothing is recorded while paused |
| 22 | External transcription requires a per-session confirmation enforced in the coordinator | Audio never leaves the PC without an explicit decision |
| 23 | Transcription provider settings and API key are independent of the LLM provider | Different vendors/keys; matches the product requirement |
| 24 | Realtime protocol behind `IRealtimeConnector` / `IRealtimeConnection` | Deterministic tests with a fake WebSocket; no network in CI |
| 25 | Local Whisper.net **deferred** (pending) | Needs model download + native runtime; not claimed until it works with a real model |
| 26 | Anthropic adapter uses the **official Anthropic C# SDK** (13.16.0, API version 2026-10-21, beta Messages endpoint) | Required by Anthropic guidance; SDK sends API keys as `Authorization: Bearer` (documented for 2026-10-21) |
| 27 | Claude requests send no `temperature`, set `output_config.effort` (default `low`) and `max_tokens` >= 8000 | Current Claude models reject sampling params and always think; low effort for live latency; headroom so thinking cannot truncate answers |
| 28 | Server-side refusal fallback (`fallbacks: "default"`, beta `server-side-fallback-2026-07-01`) only for models documented to support it | Avoids silent declines on supported models without 400s on others |
| 29 | One hand-written HTTP adapter for every OpenAI-compatible API (OpenAI, DeepSeek, Ollama /v1, custom) | Same wire format; `max_completion_tokens` for OpenAI, `max_tokens` elsewhere; reasoning text ignored |
| 30 | API keys only; no consumer-subscription auth | See `docs/AI_PROVIDER_COMPATIBILITY.md` |
| 31 | Cost shown only from user-entered prices | Prices change; no stale built-in price list |
| 32 | Prompt profiles in SQLite (schema v2), append-only versions; active version mirrored into `PromptSettings.UserTemplate` | History is never rewritten; the live pipeline keeps a single, fast source |
| 33 | Follow-up context and earlier suggestions are added to the app-controlled user message, not only via template variables | Works with any custom template; content is fenced as untrusted |
| 34 | Deterministic session summary (question list) instead of an extra LLM summarization call | No added latency or cost; bounded size |

## 10. Audio capture (Milestone 2)

```
WASAPI callback thread            processing task (per channel)                 consumer
───────────────────────           ───────────────────────────────────           ────────────────
copy bytes → pooled RawAudioBlock  native → mono float → level / VAD →         provider.TranscribeAsync
TryWrite (bounded 200, DropOldest) stateful resample (device rate → provider    (OpenAI: batches ≥100 ms
  drop ⇒ dispose + count            rate, once) → PCM16 AudioChunk (pooled)      appends)
                                   → bounded 100, DropOldest (drop ⇒ dispose)
                                   idle 100 ms ⇒ fill silence up to "now"
```

* **Sources** (NAudio 3.3 `WasapiRecorder`, shared mode, event-driven): candidate = microphone;
  interviewer = endpoint loopback (`WithLoopbackCapture`) or application loopback (`WithProcessLoopback`, process tree).
  Device ids are the stable WASAPI endpoint ids; `""` follows the default multimedia device,
  `"default:communications"` the default communications device.
* **Formats**: PCM 8/16/24/32-bit and IEEE float 32/64, any channel count, any rate (incl. 44.1 /
  48 kHz), plain or `WAVE_FORMAT_EXTENSIBLE`. Channels are averaged to mono — microphone and
  loopback are never mixed with each other.
* **Resampling**: NAudio WDL windowed-sinc resampler in feed mode, one instance per stream; chunked
  output equals single-pass output; above-Nyquist content is suppressed when downsampling. On a
  format/device change a new resampler starts and the old one's ~1 ms filter tail is discarded.
* **Timeline**: every chunk is stamped on the shared session clock (`ISessionClock`), derived from
  samples produced since the stream start, so interviewer/candidate timestamps are comparable and
  monotonic. Gaps (> 250 ms) without callbacks — silent loopback, dropped blocks, device loss — are
  filled with `IsSynthesizedSilence` chunks and counted as discontinuities.
* **Lifecycle**: a supervisor per channel opens the device, restarts it when the followed default
  device changes, and on disconnection reports `Disconnected` and retries (2 s backoff or on any
  device notification). Cancelling the enumeration stops and disposes the device; remaining queued
  blocks/chunks are disposed. Pause cancels capture through `PausableAudio` and restarts on resume.
* **Process loopback limits**: requires Windows build 20348+ (checked at runtime). The app targets
  the process with a main window and **includes its process tree** — for Chrome/Edge this captures
  *all* tabs and windows of that browser, not one meeting tab. If the process is not running the
  channel reports `Unavailable` and retries. It never silently falls back to whole-device capture;
  the user chooses output-device capture explicitly (UI warns it includes every sound on the device).

## 11. Transcription providers (Milestone 2)

| Provider | Rate | Streaming | Audio leaves PC | Status |
|---|---|---|---|---|
| Mock (scripted) | 16 kHz (ignored) | partial + final | no | demo / tests |
| OpenAI Realtime | 24 kHz PCM16 | deltas + completed | **yes** (per-session confirmation) | implemented; fake-transport tested; real-cloud test opt-in |
| Local Whisper.net | 16 kHz | chunk-based (would re-transcribe VAD segments) | no | **pending** |

OpenAI Realtime (GA schema read 2026-12-02, developers.openai.com):
`wss://api.openai.com/v1/realtime?intent=transcription`, `Authorization: Bearer`, then
`session.update` with `session.type = "transcription"`, `audio.input.format = {type: audio/pcm, rate: 24000}`,
`audio.input.transcription = {model, language | languages, prompt | keywords}`, `turn_detection`
(server_vad or null per model), optional `noise_reduction`. Audio: `input_audio_buffer.append` (base64).
Events consumed: `session.updated`, `input_audio_buffer.speech_started/stopped/committed`,
`conversation.item.input_audio_transcription.delta/completed/failed`, `error`.

* A capability table (`OpenAiTranscriptionModels`) decides which vocabulary field and turn
  detection each model gets; unknown model ids use prompt text + server VAD. Entries not confirmed
  in the docs are flagged `Verified = false`.
* Completions across turns are not ordered: each final carries its own `item_id` and timestamps
  (audio_start/end_ms mapped onto the session clock); duplicate completions and late deltas are dropped.
* Reconnection: exponential backoff (×4 when HTTP 429), up to 5 attempts, audio buffered up to 10 s
  meanwhile (older chunks dropped and counted). HTTP 401/403 and auth `error` events are fatal (no
  retry). The key is read from DPAPI at session start and redacted from any surfaced message.
* **Unverified** (docs did not state): whether gpt-4o-transcribe streams incremental deltas;
  server_vad support for gpt-4o-* / whisper-1; auth/rate-limit error codes; whether the 60-minute
  session limit (documented for speech-to-speech) applies to transcription sessions (the provider
  reconnects on server close / `session_expired`); whether omitting `language` means auto-detection.

## 12. Diagnostics

Per channel: native and output format, captured / synthesized seconds, queue depth and queued ms,
dropped raw blocks and chunks, discontinuities, RMS / peak dBFS, clipping, VAD state, restarts,
last error, queue latency (**measured**) and device latency (**reported by WASAPI**). Per
transcription channel: connection state, reconnect attempts, time to first partial (speech start →
first delta) and time to final (speech end → completed), both measured on the session clock.
Session: question-detection processing time and speech-end → question-detected time.

## 13. AI answer providers and conversation engine (Milestone 3)

| Provider | Adapter | Wire details |
|---|---|---|
| Anthropic | `AnthropicLlmProvider` — official `Anthropic` C# SDK, `client.Beta.Messages.CreateStreaming` | API 2026-10-21; key as `Authorization: Bearer`; no temperature; `output_config.effort`; `max_tokens` ≥ 8000; `fallbacks: "default"` for fable-5-2/5-1, opus-5-5/5, sonnet-5-5; refusal → `LlmErrorKind.Refusal`; connection test = `GET /v1/models/{id}` |
| OpenAI | `OpenAiCompatibleLlmProvider` | `POST {base}/chat/completions`, SSE, `stream_options.include_usage`, `max_completion_tokens`, temperature optional (off by default — reasoning models reject it) |
| DeepSeek | same | `https://api.deepseek.com/chat/completions`, `max_tokens`; `reasoning_content` ignored |
| Ollama | same | `{endpoint}/v1/chat/completions`, no key for local servers, usage via `stream_options` |
| Custom | same | https required unless loopback (`EndpointValidator`) |
| Mock | `MockLlmProvider` | offline canned text, labelled "MOCK RESPONSE" in the UI |

All adapters: keys read from DPAPI at request time, errors classified (`LlmProviderException`:
auth, model not found, rate limit, bad request, server, network, refusal, configuration) with
secrets redacted; usage (`LlmUsage`) reported; cost estimated only from user prices; failover to
the profile's fallback provider happens only before the first token.

**Conversation engine additions** (`ConversationState`): ASR-split questions are merged (fragment
without sentence-final punctuation followed by a question within 4 s); follow-ups carry
`ParentQuestionId` and the earlier question is sent as fenced context; transcribed questions
repeated within 60 s are not re-answered (the 10 s transcript de-dup handles provider replays
before that); a bounded deterministic session summary (`{{session_summary}}`) and the first
sentences of up to 8 earlier suggestions ("do not repeat") are added to prompts. Answers can be
regenerated as **Shorter** / **More detailed** variants (`RegenerateAsync`), subject to the same gates.

**Prompt profiles**: `IPromptProfileRepository` (SQLite schema v2, tables `prompt_profiles` /
`prompt_versions`, cascade delete) — create, save version (no-op when unchanged), rename, duplicate,
delete, restore (copies an old version forward). Import/export JSON format
`gamedev-interview-assistant/prompt-profile` v1, validated (≤ 64 KB file, ≤ 32 000-char template,
≤ 80-char name, no control characters); exports never include the application policy.
`PromptTester` runs a sample question through an unsaved template on the active provider.

### 13.1 Routing and the shared generation pipeline (M3 full brief)

```
PromptComposer ──► GenerationRequest ──► GenerationRunner ──► ILlmProviderFactory.Create(profile).StreamAsync
                                             │  plan: ProviderRouter.Plan(settings, LlmTask)
                                             │  connect timeout until LlmResponseStarted, then overall timeout
                                             │  24 000-char cap, fallback only while no text arrived
                                             ▼
                               GenerationProgress callbacks (attempt / connected / delta / failed)
```

* `GenerationRunner` (Core/Providers) is the **only** way any feature calls a model: live answers
  (coordinator), the Prompt Playground (`PromptTester`), Test generation, LLM-assisted classification
  and the evaluation / benchmark runner. Provider adapters only emit normalized `LlmStreamItem`s.
* `ProviderRouter` plans attempts per `LlmTask` (task route → active provider, then its fallback chain,
  depth ≤ 2, skipping disabled and cooling-down profiles) and keeps per-profile `ProviderStats`.
  Rate limits cool a provider down for `Retry-After` (default 30 s); three consecutive server / network /
  timeout / malformed failures open the circuit with backoff (30 s … 5 min). Authentication,
  configuration and balance errors are reported ("needs attention"), not retried.
* `HttpClientPool` keeps one long-lived `HttpClient` (`SocketsHttpHandler`, pooled connections,
  5-minute lifetime) per connect timeout; overall timeouts use cancellation tokens.

### 13.2 Conversation intelligence and context

* `DialogueAnalyzer` classifies each finalized interviewer utterance into a `DialogueType` with a
  confidence. High / medium confidence → registered question. Low confidence (e.g. "So you've used
  Photon before.") → ignored unless LLM-assisted classification is enabled (one YES/NO request, 4 s).
* `ConversationState` keeps four kinds of content apart: interviewer speech, **candidate speech**
  (only ever from the microphone channel), **AI suggestions** (what was shown; never facts) and derived
  context (concepts, current topic, unresolved topics, condensed older turns). Every collection is
  bounded (≤ 40 turns, ≤ 200 questions, ≤ 8 suggestion summaries, ≤ 60 concepts, ≤ 1 500-char condensed
  history), so a 2-hour interview does not grow memory or prompt size.
* `ContextBuilder` turns that into a `PromptContext` within `ConversationSettings.ContextBudgetTokens`
  (default 3 000, estimated by `TokenEstimator`): caps for experience (12 %), projects (8 %), skills
  (4 %), job description (12 %), summary (12 %), suggestions (8 %), knowledge (20 %); recent complete turns
  fill the rest (≥ 20 %). Candidate statements are added only where consistency matters
  (clarification, follow-up, experience, behavioral). Truncations are reported in `ContextStats`.
* Answer delay (default 0) lets a trailing interviewer fragment be merged into the pending question.

### 13.3 Generation shaping and protocol hardening

* `AppPolicy.OutputProtocol(language, order, style, length, dialogue)` adds the length target
  (`EffectiveLength`: Shorter caps at Short, More detail raises to Detailed), the style and
  dialogue-specific guidance (introductions only from the verified profile, closings with questions
  for the interviewer). `A/F/K` are spoken; `C` lines are reference notes, labelled so in the UI.
* `AnswerStreamParser` renumbers duplicate indexes at header time (a sentence is never overwritten)
  and corrects language tags that contradict the text's script (`LanguageCorrected`); `ParseStats`
  counts both. Bilingual sentences missing one language are flagged in the UI.
* `SessionRunner` applies events in batches and drops partial lines superseded within the same batch.
  Every `SessionEvent` carries `CreatedTimestamp` so the UI-render delay is measured.
* `SessionDiagnostics` stores `AnswerTimings` (detection, context, prompt, connect, first token, first
  sentence, first Mandarin, first aligned pair, complete, Pinyin) and reports P50 / P95 / max.

### 13.4 Prompts, playground and evaluation

* `BuiltInPrompts` (version `2026.12.1`): ten editable profiles, seeded once by id
  (`PromptSettings.SeededBuiltIns`), never overwritten; `DefaultPrompts.UserTemplate` is the built-in default.
* `PromptTemplateValidator` (unknown / empty / malformed placeholders, missing context) and `PromptDiff`
  (LCS line diff). Rendering is plain placeholder substitution: templates cannot execute anything.
* `PromptTester.Compose/RunAsync(PlaygroundRequest)` uses the live `ConversationState` → `ContextBuilder`
  → `PromptComposer` → `GenerationRunner` path with per-run overrides.
* `EvaluationCorpus` (84 questions), `AnswerStructureEvaluator` and `AnswerEvaluationRunner` (see
  `docs/ANSWER_QUALITY_EVALUATION.md`).

### 13.5 Persistence v3

`suggestions` gained `status, dialogue_type, prompt_profile_id, prompt_version, answer_language,
variant, requested_utc, completed_utc, input_tokens, output_tokens, cost_usd, error`. The coordinator
inserts a row with status *InProgress* before generating and updates it with the outcome; rows still in
progress at start-up become *Interrupted*. Only *Completed* rows came from a model that finished.

## 14. Testing

* **UnitTests** — Pinyin (polyphones, overrides, uncertainty, formats, thread safety), stream
  parser (arbitrary chunking, partials, malformed input), prompt composer (policy precedence,
  injection fencing), conversation (dedup, question detection / classification), settings,
  DPAPI, endpoint validation, multi-monitor geometry, hotkeys, mock providers, and the session
  coordinator (consent gate, AI authorization, transcription-only, stale cancellation, runtime
  language switching, failover, provider failures).
* **IntegrationTests** — real SQLite repository (CRUD, search with LIKE escaping, cascade,
  retention, secure delete-all, schema-version guard), end-to-end pipeline on SQLite + JSON
  settings, and a **UI smoke test** that boots the real DI container and renders all 17 pages (plus the mock-interview views), the
  main window and the overlay on an STA thread (catches runtime XAML errors).
* **M2 additions** — format conversion, resampler continuity / anti-aliasing, level and VAD,
  processor timeline and gap fill, capture lifecycle with fake devices (disconnect, unavailable,
  default change, overflow, buffer return), pause / stop / external-audio gates, OpenAI protocol
  serialization and provider behaviour over a fake WebSocket (partials, finals, out-of-order,
  duplicates, reconnection, auth failure, rate limit, key redaction, local commit), an end-to-end
  session with the OpenAI provider, VAD on real synthesized speech (Windows TTS, no recorded
  fixtures shipped), and **opt-in** real-hardware (`GDIA_HARDWARE_TESTS=1`) and real-cloud
  (`GDIA_OPENAI_TESTS=1` + `OPENAI_API_KEY`) tests.

## 15. Knowledge base, candidate intelligence and mock interviews (Milestone 4)

Details: [docs/KNOWLEDGE_BASE.md](docs/KNOWLEDGE_BASE.md),
[docs/CANDIDATE_AND_JOB_PROFILES.md](docs/CANDIDATE_AND_JOB_PROFILES.md),
[docs/MOCK_INTERVIEWS.md](docs/MOCK_INTERVIEWS.md), [docs/PRIVACY_AND_DATA.md](docs/PRIVACY_AND_DATA.md),
[docs/KNOWLEDGE_RETRIEVAL_EVALUATION.md](docs/KNOWLEDGE_RETRIEVAL_EVALUATION.md).

```
Core/Knowledge   models, SearchText (EN stemming, CJK bigrams, terminology tags), TechnicalTerminology,
                 TechMentions (engine / framework / comparison detection), KnowledgeContextBuilder
Core/Profiles    candidate profiles / facts / projects, job profiles / requirements, ResumeExtractor,
                 JobRequirementExtractor, CandidateJobComparer, CandidateProjection, LlmExtraction
Core/Mock        MockInterviewEngine (IMockInterviewEngine + IInterviewEvaluationService), StructuredTasks,
                 MockQuestionBank, PreparationReportGenerator
Knowledge        parsers (PdfPig, Open XML SDK), StructureAwareChunker, KnowledgeIndexer, ImportSafety,
                 KnowledgeRetriever + KnowledgeRanker, embedding providers, packs, evaluation set + benchmark
Storage          schema v4: SqliteKnowledgeRepository (FTS5 + triggers, float32 BLOB vectors),
                 profile / job / mock / preparation repositories, SqliteDataMaintenance
App              KnowledgeService, AppKnowledgeContextBuilder (active job + profile), ProfileService (migration,
                 prompt mirror), VoiceAnswerRecorder (transcription-only session), SpeechService (System.Speech)
```

Decisions:

* **Lexical first, embeddings optional.** SQLite FTS5 over a pre-tokenized column gives bilingual
  retrieval with no model, no network and ~1 ms latency (measured). `IEmbeddingProvider` adds semantic or
  hybrid retrieval through any OpenAI-compatible endpoint (local Ollama recommended). Vectors are BLOBs
  in SQLite, scanned exactly; there is no vector database dependency. An in-process ONNX model was
  deferred: size and native dependencies, with an unmeasurable benefit on this machine.
* **Cross-language retrieval without an LLM:** every language form of a technical term maps to one tag
  in the index (`TechnicalTerminology`, user-extensible).
* **Facts vs. documents:** personal experience reaches prompts only as approved facts and verified
  projects (`CandidateProjection` → `AppSettings.Candidate`, so the M3 prompt pipeline is unchanged).
  Documents are reference material with trust labels and citations; a resume is a document, not a fact,
  until reviewed.
* **Structured model tasks** (interviewer, evaluator, coach, report, preparation, extraction) use a
  separate fixed policy (`AppPolicy.StructuredRules`) and JSON output, parsed tolerantly and then
  validated and clamped in code. Anything that must be reliable (difficulty, follow-ups, score
  aggregation, low-confidence rules, Pinyin, progress) is computed in code, never by the model.
* **Mock provider support:** the offline mock answers structured tasks deterministically (marker
  `structured-task:` in the system prompt), so every M4 flow works without an API key and is labelled as
  mock output.
* **Retrieval never blocks an answer:** a hard timeout (default 400 ms); on timeout or failure the
  answer continues without knowledge.
* **Schema v4** is additive. Deleting a collection, document or profile cascades through foreign keys;
  FTS rows follow chunks through triggers; answer-source rows of a deleted document are removed by
  trigger.

## 16. Export, history, data safety and release (Milestone 5)

### 16.1 Export pipeline
`ExportBuilder` (Core) turns a session (`SessionExportData`: record, metadata, composed transcript, suggestions,
summary) or a mock interview (`MockExportData`) plus `ExportOptions` into a format-neutral `ExportDocument` of
blocks (`DialogueBlock`, `BilingualBlock`, `ParagraphBlock`, `ListBlock`, `TableBlock`) grouped in sections. Every
block carries a `BlockOrigin` (Spoken, AiSuggestion, AiSummary, Evaluation, UserNote, Metadata, Source, Notice), so
providers can label AI content and never present it as speech. Spoken lines stay in the language they were spoken
in (no translation); Pinyin is computed locally. `IExportProvider`s in `InterviewAssistant.Export` render the
document; `ExportService` validates the path, writes to a hidden `.partial` file in the destination folder and
moves it into place (never a truncated file, never a silent overwrite) and maps IO errors to user messages.

### 16.2 Session library and corrections (schema v5)
Schema v5 adds `session_meta` (favourite, tags, profiles, company, role, status, topics), `transcript_edits` and
`session_summaries`, plus indexes. Corrections are an **overlay**: `transcript_segments` is never modified;
`TranscriptEditor` composes `TranscriptLine`s (original + current text, revision, removed flag, splits as new
lines). `SqliteSessionLibrary` implements search (LIKE with escaping over metadata, transcript, edits and
suggestions), filters, sort and paging.

### 16.3 Summaries
`SessionSummarizer` excludes AI suggestions and removed lines, then summarises single-pass or hierarchically
(≤ 48 parts of ~2,500 tokens → `summary-part` → `session-summary` structured tasks) through `GenerationRunner`.
Output is validated into `SummaryContent`; the generated and the user-edited text are stored separately.

### 16.4 Data safety
* Migrations run in transactions; before upgrading an existing database the repository copies it with the SQLite
  backup API (`sessions.pre-v<N>-<ts>.bak`). Failure never deletes data.
* Crash recovery: at start-up sessions with `ended_utc IS NULL` get status Interrupted (counted once, shown to
  the user); recording is never resumed. A per-user mutex prevents a second instance.
* `BackupManager`: `.gdiabackup` = header (magic, format version, encrypted flag) + ZIP of `manifest.json`,
  `sessions.db` (online-backup copy) and `settings.json`; optional AES-256-GCM over 1 MiB chunks with
  AAD = (index, final) and a PBKDF2-SHA256 (600k) key. Validate = hashes + `integrity_check` + schema version;
  restore = validate → safety copy → backup API into the live database → restart.
* `JsonSettingsService` debounces writes (400 ms in the app), writes temp-then-move and flushes on exit.
* `InterviewSessionCoordinator.StopAsync` persists in-flight finals without the session token and drains finals
  still queued for the ingest loop.

### 16.5 Provider reliability
`GenerationRunner` retries a transient failure **before the first token** once on the same provider
(`RetryDelay`: 500 ms·2ⁿ + jitter ≤ 4 s, or a Retry-After ≤ 5 s), reporting `GenerationRetryScheduled`; then the
router's fallback applies. Text from two attempts is never spliced; authentication / model / balance / bad-request
errors are never retried.

### 16.6 Diagnostics, logging, startup
Serilog's minimum level is a `LoggingLevelSwitch` driven by `DiagnosticsSettings`; old daily logs are deleted at
start-up per `LogRetentionDays`. `DiagnosticReport` builds a sanitized text report (keys, tokens, e-mail
addresses and the user name redacted; no prompts, transcripts or profile text). `StartupMetrics` records phase
timings (host, database, retention + profiles, view models, window, show) and memory, shown in Diagnostics and
written by `--smoke-test <file>` (throw-away data folder; used by `scripts/publish.ps1`).

### 16.7 Packaging
Self-contained `win-x64` ReadyToRun publish (measured −17 % warm start vs. JIT). Portable mode: `portable.marker`
next to the exe → `AppPaths.Resolve` uses `<app>\Data`. Inno Setup 6 script installs per user by default, keeps
user data on upgrade/uninstall unless the user asks. No auto-update (deferred; check-only design documented in
`docs/INSTALLATION_GUIDE.md`). Releases are unsigned until a certificate exists.

### 16.9 Live Coding

`SessionKind.LiveCoding` reuses the session coordinator (transcription, conversation state, gates, persistence).
Detected interviewer questions go to `GenerateCodingAsync` instead of the spoken-answer path when
`LiveCodingSettings.AutoUpdateOnQuestions` is on. Captured pages reach it through `RequestCodingSuggestion`.

- Capture: `WindowCapture` (Windows project) renders the foreground window with `PrintWindow(PW_RENDERFULLCONTENT)`,
  falls back to a screen copy when that is blank, and crops to the DWM frame. `ScreenCaptureService` (App) scales it
  to a 1568 px long edge and encodes PNG plus a 16×16 fingerprint. The page set (`CodingPageSet`, Core) replaces
  a same-view page (same process, same size, fingerprint distance < 1.5), keeps at most 10 pages and debounces the
  auto-send.
- Prompt: `CodingProtocol.Rules` is a separate fixed policy, because `AppPolicy.Rules` forbids code. Code is allowed
  for display only. Screenshots are consecutive pages, and later pages win. Window titles, the conversation and
  earlier code are fenced. Images are attached in capture order to the single user message.
- Output: talk-track lines use the normal `<KIND>|<LANG>|<N>:` protocol (A = say, K = clarifying question,
  C = note), then `CODE|<lang>` … `END_CODE`. `CodingStreamParser` wraps `AnswerStreamParser` for the prose lines
  and emits `CodeUpdatedEvent`s that carry the whole code so far.
- Routing: `LlmTask.LiveCoding`. When pages are attached, the plan keeps only providers with
  `ProviderProfile.CanSendImages`. If none qualifies, the user is told why, and images are never dropped.

### 16.8 Decisions (continued ADR log)

| # | Decision | Rationale |
|---|---|---|
| 35 | Format-neutral `ExportDocument` with origin-tagged blocks | One builder, seven renderers; labelling of AI content enforced in one place |
| 36 | PDFsharp with a custom font resolver over installed fonts (TTC face extraction, `fsType` check) | MIT, no native deps; no bundled fonts (licensing); refuse rather than silently drop Chinese |
| 37 | Transcript corrections as an overlay table | Originals stay exportable and restorable; edits are auditable |
| 38 | Backups via SQLite online-backup API inside a versioned, hashed archive; keys excluded | Consistent while in use; portable across PCs; DPAPI keys are machine/user-bound anyway |
| 39 | One same-provider retry before the first token, in `GenerationRunner` only | Recovers transient blips without splicing or unbounded waits |
| 40 | ReadyToRun on, trimming / single-file off | Measured startup gain; WPF trimming unsupported |
| 41 | Answer auto-follow in the overlay is opt-in | Answers stream faster than they are read; default keeps the question in view |
| 42 | Live Coding has its own fixed policy and protocol | The interview policy forbids code; coding needs displayed code but the same truthfulness and untrusted-content rules |
| 43 | Screenshots in memory only, active window only, on a hotkey | Least data; no continuous screen recording; nothing on disk unless a later opt-in is added |
