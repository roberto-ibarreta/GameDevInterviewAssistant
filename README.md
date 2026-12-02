# GameDev Interview Assistant

A Windows desktop application (WPF, .NET 10 LTS) for Unity, Godot, C# and multiplayer
game-development interview preparation: mock interviews, real-time transcription, bilingual
(English / Mandarin with Pinyin) technical coaching, **authorized** live interview assistance, and
post-interview review.

> **Status: 0.9.0-beta.3 — ready for beta testing, not production-ready.** Milestone 5 added transcript
> export (TXT, Markdown, JSON, CSV, SRT, DOCX, PDF with Chinese and Pinyin), searchable session history with
> transcript corrections and AI summaries, backup / restore, crash recovery, onboarding, diagnostics, overlay
> improvements, measured performance and long-session stability, and release tooling (portable ZIP, installer
> script, checksums). **Real-provider, real meeting-audio and installer verification are still pending** (no API
> keys or Inno Setup on the development PC) — see
> [docs/RELEASE_READINESS_AUDIT.md](docs/RELEASE_READINESS_AUDIT.md). Every AI flow also runs with the offline
> mock provider. [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md) records exactly what is implemented and verified.

## Install

Download the portable ZIP, verify its SHA-256 against `SHA256SUMS.txt`, extract it to a user folder and run
`GameDevInterviewAssistant.exe`. The build is **unsigned**: Windows SmartScreen will warn. Details, the installer
and uninstalling: [docs/INSTALLATION_GUIDE.md](docs/INSTALLATION_GUIDE.md). New users: [docs/USER_GUIDE.md](docs/USER_GUIDE.md).

## Trying Milestone 1

1. `dotnet run --project src/InterviewAssistant.App`
2. **Interview Session** → tick the consent box and *AI assistance is authorized* → **Start**.
   A scripted mock interviewer asks English, Mandarin and mixed-language questions; streamed
   bilingual suggestions appear with Pinyin under each Mandarin sentence.
3. Type your own question in the box under the transcript and press **Ask**.
4. Open the **Overlay** (button or `Ctrl+Alt+O`); toggle privacy mode with `Ctrl+Alt+P`.
5. Change answer language, order, Pinyin format or font sizes on **Language & Dialogue** while
   the session runs — existing answers re-render immediately.
6. Review the stored session on **Session History**.

## Trying Milestone 4

1. **Candidate Profile** → *Import resume* (PDF / DOCX / TXT / MD) → review the extracted facts on
   *Facts to review* (approve, correct or reject). Only approved facts are used as your experience.
2. **Job Profiles** → paste a job description → *Extract requirements* → *Comparison*; then *Use for
   live sessions*.
3. **Knowledge Base** → browse the built-in packs, import your own notes or a project folder, try the
   *Search test* tab in English or Mandarin.
4. **Interview Preparation** → *Generate report*.
5. **Mock Interview** → choose a role, level and categories → *Start*. With the default offline mock
   provider, scores are a length heuristic; configure a real provider for real feedback.
6. Live answers now show an expandable **Sources** panel with the knowledge they used.

## Trying Milestone 5

1. First start opens the **setup guide** (skippable; reopen from Dashboard → Setup guide).
2. Run a demo session, then open **Session History**: search, favourite, tag, correct a line, **Generate / regenerate
   summary**, **Export…** to DOCX or PDF with Pinyin.
3. **Privacy → Backup and restore**: create an encrypted backup and validate it.
4. **Diagnostics**: version details, start-up timing, database check, sanitized diagnostic report, log level.
5. **Overlay**: lock, background opacity, caption line spacing, follow streaming answers, restore defaults.

## Responsible use

This tool is meant for practice, mock interviews, and live sessions **where AI assistance is
explicitly permitted**. It does not hide itself from screen sharing or proctoring tools, does not
inject into meeting applications, and requires you to confirm recording consent before any meeting
audio is captured. Use presentation privacy mode and share a single application window when
screen sharing.

## Requirements

| Feature | Requirement |
|---|---|
| Application | Windows 10 (1809+, 22H2 recommended) or Windows 11, x64; self-contained (no .NET install needed) |
| Build | .NET SDK 10.0.4xx (pinned in `global.json`) |
| Application (process) audio capture | Windows build 20348+ (Windows 11; checked at runtime) |
| Output-device loopback, microphone capture | Windows 10 / 11 (WASAPI shared mode) |
| OpenAI Realtime transcription | Internet access, an OpenAI API key with Realtime access |
| Credential protection | Windows DPAPI (per Windows user account) |

## Build, test, run, release

```powershell
dotnet build GameDevInterviewAssistant.slnx
dotnet test  GameDevInterviewAssistant.slnx
dotnet run --project src/InterviewAssistant.App
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1          # tests + self-contained build + audit + smoke test + ZIP
powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1  # needs Inno Setup 6
```

## Data locations

Everything is local-first under `%LOCALAPPDATA%\GameDevInterviewAssistant\` (or `Data\` next to the exe in portable mode):
`settings.json` (no secrets), `secrets\` (DPAPI-encrypted API keys), `sessions.db` (SQLite: sessions,
profiles, jobs, knowledge base, mock interviews, preparation reports), `logs\`. Raw audio is never
stored. Sessions, and separately all profile / knowledge data, can be deleted from the Privacy page.
Backups: [docs/BACKUP_AND_RECOVERY.md](docs/BACKUP_AND_RECOVERY.md). Details:
[docs/PRIVACY_AND_SECURITY.md](docs/PRIVACY_AND_SECURITY.md), [docs/PRIVACY_AND_DATA.md](docs/PRIVACY_AND_DATA.md).

## Documentation

Users: [User guide](docs/USER_GUIDE.md) · [Installation](docs/INSTALLATION_GUIDE.md) ·
[Configuration](docs/CONFIGURATION_GUIDE.md) · [Audio setup](docs/AUDIO_SETUP_GUIDE.md) ·
[Language and Pinyin](docs/LANGUAGE_AND_PINYIN_GUIDE.md) · [Prompt management](docs/PROMPT_MANAGEMENT_GUIDE.md) ·
[Knowledge base](docs/KNOWLEDGE_BASE_GUIDE.md) · [Mock interviews](docs/MOCK_INTERVIEW_GUIDE.md) ·
[Transcript export](docs/TRANSCRIPT_EXPORT_GUIDE.md) · [Backup and recovery](docs/BACKUP_AND_RECOVERY.md) ·
[Privacy and security](docs/PRIVACY_AND_SECURITY.md) · [Troubleshooting](docs/TROUBLESHOOTING.md) ·
[AI provider compatibility](docs/AI_PROVIDER_COMPATIBILITY.md)

Release and quality: [CHANGELOG.md](CHANGELOG.md) · [Release readiness audit](docs/RELEASE_READINESS_AUDIT.md) ·
[Acceptance test plan](docs/ACCEPTANCE_TEST_PLAN.md) · [Performance baseline](docs/PERFORMANCE_BASELINE.md) ·
[Performance results](docs/PERFORMANCE_RESULTS.md) · [Dependency audit](docs/DEPENDENCY_AUDIT.md) ·
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

Design and development: [ARCHITECTURE.md](ARCHITECTURE.md) · [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md) ·
[CLAUDE.md](CLAUDE.md) · [Answer quality evaluation](docs/ANSWER_QUALITY_EVALUATION.md) ·
[Knowledge base architecture](docs/KNOWLEDGE_BASE.md) · [Retrieval evaluation](docs/KNOWLEDGE_RETRIEVAL_EVALUATION.md) ·
[Candidate and job profiles](docs/CANDIDATE_AND_JOB_PROFILES.md) · [Mock interviews (technical)](docs/MOCK_INTERVIEWS.md)

## License

MIT — see [LICENSE](LICENSE). Third-party components keep their own licenses (below).

## Third-party components

Full list with versions and license texts: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

| Package | License | Purpose |
|---|---|---|
| WPF-UI | MIT | Fluent styling |
| CommunityToolkit.Mvvm | MIT | MVVM source generators |
| Microsoft.Extensions.* , Microsoft.Data.Sqlite | MIT | hosting, DI, SQLite |
| Serilog | Apache-2.0 | logging |
| ToolGood.Words.Pinyin | MIT | Hanzi → Pinyin with phrase dictionary |
| NAudio | MIT | WASAPI capture |
| Anthropic (official C# SDK) | Apache-2.0 (13.x; earlier versions MIT) | Claude API |
| AvalonEdit | MIT | prompt template editor |
| PdfPig | Apache-2.0 | PDF text extraction |
| DocumentFormat.OpenXml | MIT | DOCX reading and export |
| PDFsharp | MIT | PDF export |
| System.Speech | MIT | local text-to-speech for mock-interview questions |
| xUnit v3 | Apache-2.0 | tests |

## Opt-in tests (real hardware / cloud)

Normal `dotnet test` never touches devices or the network. To run the real checks:

```powershell
$env:GDIA_HARDWARE_TESTS = '1'     # records a few seconds locally; plays a quiet tone for the process-capture test
$env:GDIA_OPENAI_TESTS   = '1'     # sends synthesized speech to OpenAI (costs a little)
$env:OPENAI_API_KEY      = 'sk-…'
dotnet test --solution GameDevInterviewAssistant.slnx
$env:GDIA_PERF_REPORT    = '1'     # performance / long-session harness (docs/PERFORMANCE_RESULTS.md)
```

## Manual Windows verification checklist (Milestone 2)

1. **Devices** — Audio page → *Refresh devices*. Your microphones and outputs appear with formats;
   unplug a headset and confirm the list updates and the saved selection shows "not connected".
2. **Microphone** — select your mic, *Test microphone*, speak: the Candidate meter moves and shows
   "speech". Mute the mic: the state becomes "silent" after 3 s.
3. **System audio** — *Test system audio* and play a video: the Interviewer meter moves. Stop the
   video: capture continues (silence fill), no errors.
4. **Separation** — talk while a video plays: each meter reacts only to its own source.
5. **Application capture** (Windows 11) — choose "A specific application", pick your browser or
   Teams, play audio in it and also in another app: only the selected app moves the meter.
   Remember a browser includes **all** of its tabs.
6. **Disconnect** — during a test or session unplug the USB/Bluetooth device: status shows
   "Disconnected — retrying"; plug it back: capture resumes (restart counter increases).
7. **Transcription** — Transcription page: choose OpenAI Realtime, save an API key, *Test
   connection* → "OK". Audio page: capture mode "Windows audio devices".
8. **Session** — Interview Session: tick recording consent **and** the external-audio checkbox
   (Start stays disabled without it), Start. Speak English, then Mandarin, then mixed: partial
   captions update live in the page and overlay, finals are labelled Interviewer / You.
9. **Pause / stop** — Pause: meters drop to "Not capturing" (devices released; the Windows
   microphone privacy indicator should disappear). Resume: capture restarts. Stop: no further
   audio is captured; Session History contains the finalized transcript.
10. **Failures** — remove the key or set a wrong one: the session reports the auth failure clearly;
    disconnect the network mid-session: status shows reconnect attempts.
11. **Bilingual output** — with AI authorized, a detected question yields a streamed answer marked
    "MOCK RESPONSE"; Pinyin format / order / language switching still work live.
12. **Diagnostics** — formats, dropped chunks, queue latency (measured), device latency (reported),
    reconnects, first-partial / final latency and question-detection latency are shown.

## Setting up an AI answer provider (Milestone 3)

Only API keys (or a local Ollama server) are supported — consumer subscriptions such as Claude
Pro/Max, ChatGPT or Cursor cannot be used by third-party apps; see
[docs/AI_PROVIDER_COMPATIBILITY.md](docs/AI_PROVIDER_COMPATIBILITY.md).

1. **AI Providers** → *New* → choose the provider type. Endpoint and (for Anthropic / DeepSeek) a
   model id are pre-filled; for OpenAI, Ollama and custom servers enter the model id
   (*Refresh models* lists the models your key can use).
2. Paste the API key, *Save*, *Test connection* and *Test generation* (one tiny measured request), then *Set as active*. Optionally pick a fallback
   provider and enter your own per-million-token prices to see cost estimates.
3. Claude: keep Effort at *low* for live sessions (fastest); temperature is not used by current
   Claude models. OpenAI: leave *Send temperature* off for reasoning models.
4. **Prompt Editor** → pick a built-in profile (Unity, Godot C#, multiplayer, …) or edit your own, *Save version*,
   and use the **Playground** (sample questions, previous conversation, language, Pinyin, style, length, A/B
   comparison) to see the streamed bilingual answer from the real provider before a session.
5. In a session, each answer shows latency, token usage and (if prices are set) estimated cost,
   with *Shorter* / *More detail* / *Alternative* / *Clarifying questions* buttons; answer language and length
   can be changed during the session.
6. **Diagnostics** → *Run benchmark* measures P50 / P95 / max latency on 10 sample questions (explicit, costs tokens).

Opt-in real-provider tests (cost a little; send one sample question):

```powershell
$env:GDIA_LLM_TESTS = '1'
$env:ANTHROPIC_API_KEY = '…'                                         # Claude (default model claude-opus-5-5)
$env:OPENAI_API_KEY = '…'; $env:GDIA_OPENAI_CHAT_MODEL = '<model id>'
$env:DEEPSEEK_API_KEY = '…'                                          # default deepseek-flash
$env:GDIA_OLLAMA_MODEL = '<local model>'                             # needs a running Ollama
dotnet test --solution GameDevInterviewAssistant.slnx
```
