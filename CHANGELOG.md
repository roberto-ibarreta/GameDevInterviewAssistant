# Changelog

All notable changes to GameDev Interview Assistant. The format follows [Keep a Changelog](https://keepachangelog.com/)
and versions follow [Semantic Versioning](https://semver.org/). The version is set once in `Directory.Build.props`.

`1.0.0` is reserved for the first release that passes every critical scenario in
`docs/ACCEPTANCE_TEST_PLAN.md`, including the ones that need real providers, real meeting audio and a built
installer. Until then releases are prereleases.

## [0.9.0-beta.5] — 2026-12-05 (beta; unsigned)

### Added
- **Live Coding session** (Workspace → Live Coding). It listens to the interviewer and you, captures the active
  window on `Ctrl+Alt+K`, and suggests a step-by-step talk track (clarify → idea → approach → code walkthrough →
  complexity → tests) plus code in C#, HLSL, C++, Python or GDScript, with a Copy button. Long files: capture one
  page per screen. Pages are sent 3 s after the last capture (or with `Ctrl+Alt+L`), a repeated capture of the same
  view replaces its page, and at most 10 pages are kept. Suggestions update when the interviewer asks a follow-up
  (can be turned off). Same consent and AI-authorization gates as a live interview. Screenshots stay in memory.
- AI providers can receive images: Claude always; OpenAI-compatible providers when **Model accepts images** is on.
- Live Coding hotkeys can be changed on the Overlay page. Session History shows the suggested code.

### Changed
- Database schema 6: suggestions store the suggested code and its language (additive; a copy is made before the
  upgrade).

## [0.9.0-beta.4] — 2026-12-02 (beta; unsigned)

### Changed
- **Closing the main window hides the app to the notification area (tray)** instead of exiting. Left-click the
  tray icon or choose **Open** to bring it back; right-click → **Quit** exits. Quitting while a session records asks
  first. A running session keeps recording while the window is hidden, and the tray tooltip says so.
- Starting the app while it is already running brings the running window back (it used to show an "already
  running" message).

## [0.9.0-beta.3] — 2026-12-02 (beta; unsigned)

`0.9.0-beta.2` was tagged but never released: its build stopped at a test that measured memory for the whole
test process while other tests ran in parallel. beta.3 contains everything listed for beta.2 plus that test fix.

### Fixed
- Release builds: the long-session memory tests now run on their own, after the parallel tests, so other tests'
  memory is no longer counted as a leak.

## [0.9.0-beta.2] — 2026-12-02 (tagged, not released)

### Added
- **Session problem banner** on the session page and the overlay. Problems that used to appear only in the log
  or the status log are now shown where you are looking: transcription that stopped (red), transcription errors
  or reconnects that may recover (amber), and failed AI suggestions. The banner clears once things work again;
  a stopped channel stays reported until the next session.
- The overlay can be **dragged from anywhere**, not only by its header. Buttons, the sources expander, the
  scrollbar and the resize grip still work normally, and Lock position still prevents moving.

### Changed
- **OpenAI "no credits" / quota errors stop transcription** with a clear message and a link to OpenAI billing,
  instead of silently failing every utterance while the status said "Connected".
- **Start is blocked when audio capture is Mock but a real transcription provider is selected** (the session
  would have recorded nothing). The message offers "Open Audio settings".
- CI: GitHub Actions updated to their Node.js 24 versions.

## [0.9.0-beta.1] — 2026-12-02 (first beta; unsigned)

### Added
- **Transcript export** in TXT, Markdown, JSON, CSV, SRT, DOCX and PDF. You can export the original conversation,
  interviewer questions, candidate answers, coaching suggestions, the complete report, mock-interview evaluations,
  technical Q&A or the summary. Export options:
  - English, Mandarin or bilingual output, with optional Pinyin (tone marks or numbers) and timestamps, speakers,
    sources, concepts, scores and a table of contents.
  - A live preview.
  - Safe writing: everything goes to a temporary file that is then moved into place. Existing files are never
    overwritten silently. Clear messages for an invalid name, a missing or read-only folder, a full disk or a
    file that is open in another program.
  - Chinese text in PDF and DOCX through installed CJK fonts (subset-embedded only when the font allows embedding).
- **Session history:**
  - Search, filters (date, language, kind, candidate and job profile, favourites, tag), sorting and paging.
  - Favourites and tags.
  - Interrupted-session badge.
  - Export from any session.
- **Transcript corrections:** edit, merge, split, remove and restore lines. The original transcript is never
  changed (corrections are stored separately with revision numbers). Pinyin is recomputed for corrected lines.
- **Post-interview summaries:** hierarchical for long sessions. Before a transcript is sent, the app asks for
  confirmation and names the provider. Summaries can be edited, regenerated and reverted, and they never assess
  hiring outcomes.
- **Backup and restore** (`.gdiabackup`):
  - Versioned manifest, SHA-256 per file and an SQLite integrity check; uses the SQLite online-backup API.
  - Optional password encryption (AES-GCM; key derived with PBKDF2-SHA256, 600,000 iterations).
  - Restore shows a preview and writes a safety copy before restoring.
  - API keys are never included.
- **Crash recovery:** sessions left open by a crash are marked *Interrupted* at the next start. Recording is never
  resumed automatically. A single-instance guard was added.
- **Onboarding wizard** (11 steps, skippable, can be reopened from the dashboard), with a mock-provider demo.
- **Diagnostics:**
  - Version details and startup timing; database integrity check and table sizes.
  - A sanitized diagnostic report with a preview, saved only where you choose and never uploaded.
  - Log level and log retention settings.
- **Privacy page:** a summary of what is sent where; clear logs, temporary files or stored credentials.
- **Overlay:**
  - a lock (pin) button that fixes position and size;
  - background opacity separate from text opacity;
  - caption line spacing;
  - optional following of streaming answers, which pauses while you scroll up;
  - **Restore defaults**;
  - accessible names for the icon buttons.
- **Portable mode:** a `portable.marker` file next to the exe keeps all data in `Data\` beside the app.
- **Release tooling:**
  - `scripts/publish.ps1`: tests, a self-contained win-x64 build, a forbidden-file audit, a smoke test of the
    published exe (`--smoke-test`), the portable ZIP, SHA256SUMS and a release manifest.
  - `scripts/build-installer.ps1` and `installer/GameDevInterviewAssistant.iss` (Inno Setup 6).
  - `.github/workflows/release.yml`: tag `v<version>` → tests, packages, installer with a silent test install,
    and a draft GitHub Release.
  - `scripts/generate-notices.py` and `scripts/make-icon.ps1`.
- **Performance and stability harness:** opt-in with `GDIA_PERF_REPORT=1`. Results are in
  `docs/PERFORMANCE_RESULTS.md`. 30-, 60-, 120- and 240-minute simulated sessions; start/stop leak checks.

### Changed
- AI providers: a transient failure before the first token (network, timeout, 5xx, malformed response, or a short
  Retry-After) is retried once on the same provider with backoff, then falls back as before. Text from two
  attempts or providers is never spliced together. Authentication, model, balance and bad-request errors are not
  retried.
- Settings writes are debounced (400 ms) and flushed on exit.
- Database schema v5 (additive): session metadata, transcript corrections, summaries and new indexes. The app
  makes a backup copy before migrating. A failed migration never deletes data.
- Version scheme: 0.9.0-beta.1 (was 0.1.0).

### Fixed
- Transcript lines that were already final when you pressed **Stop** could be missing from the history: the
  pending database write was cancelled, and finals still queued were dropped. Both are now stored.
- A backup whose compressed data was damaged could fail validation with a raw `InvalidDataException`. It is now
  reported as "The backup archive is damaged."

### Known limitations
Details in `docs/RELEASE_READINESS_AUDIT.md`.
- Not code-signed. Windows SmartScreen will warn.
- Not verified with real AI-provider or transcription-provider keys on the release machine.
- Meeting-app audio capture (Zoom, Teams, Meet and others) is not verified with real meeting audio.
- The installer is built and silently test-installed in GitHub Actions. The interactive wizard, upgrades and the
  uninstall data prompt have not been tried by hand yet.
- No automatic update mechanism (deliberately deferred; see `docs/INSTALLATION_GUIDE.md`).
- Local Whisper transcription is still pending.

## [0.1.0] — 2026-12-02 (development milestones M1–M4, not released)
- M1: WPF shell, mock providers, bilingual overlay, SQLite persistence.
- M2: WASAPI microphone, loopback and per-application capture, OpenAI Realtime transcription, audio diagnostics.
- M3: Claude (official Anthropic SDK) and OpenAI-compatible providers, routing and fallback, conversation
  intelligence, natural bilingual answers, prompt profiles.
- M4: knowledge base and retrieval, candidate and job profiles, grounded answers with sources, AI mock interviews.
