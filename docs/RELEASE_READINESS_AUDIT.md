# Release readiness audit

Release **0.9.0-beta.1**, audited **2026-12-02**.

## Verdict: READY FOR BETA TESTING. Not production-ready.

What is in place:
- the app builds with 0 warnings and passes 560 unit tests and 45 integration tests (opt-in hardware, cloud,
  report and screenshot tests skipped);
- the self-contained release passes a package audit and smoke tests (installed-style and portable);
- every feature works end to end with the offline mock providers;
- simulated 4-hour sessions lose nothing and do not grow in memory.

Critical acceptance scenarios that need **real providers, real meeting audio and a built installer** are still
unverified ([ACCEPTANCE_TEST_PLAN.md](ACCEPTANCE_TEST_PLAN.md)), and the build is unsigned. Those are P1 items
below. They block 1.0, and running them is the purpose of the beta.

## 1. Pre-implementation audit (start of Milestone 5)

Baseline:
- build: 0 warnings, 0 errors;
- unit tests: 504 (1 opt-in skipped); integration tests: 40 (13 opt-in skipped);
- no vulnerable packages;
- the dev PC has no git, Inno Setup, signtool or provider API keys.

| Area | Finding at audit time | Outcome in M5 |
|---|---|---|
| Export | Only the session record existed; no transcript export | 7 formats, export dialog, preview, safe writing |
| History | Flat list, no search, filters, edits or summaries | Search, filters, sort, paging, favourites, tags, corrections, summaries |
| Data safety | No backup/restore, no pre-migration copy, no crash recovery, no single-instance guard | All added and tested |
| Settings | Written on every slider tick | Debounced 400 ms, flushed on exit |
| Logging | Fixed 14-file retention, no level setting, no diagnostic report | Level and retention settings, sanitized diagnostic report |
| Providers | Fallback before the first token, but no same-provider retry | One bounded retry for transient errors |
| Performance | No measurements, no long-session tests | Harness, baseline and results, always-on stability tests |
| Packaging | No version scheme, publish script, installer, notices, changelog or icon | All added; installer built and silently test-installed in GitHub Actions |
| Onboarding | None | Skippable 11-step wizard, reopenable |
| Docs | Missing user, installation, troubleshooting, backup and security guides | Written (README lists them) |

## 2. Issues

Priority definitions:
- **P0:** data loss, security hole or crash in a core flow; blocks any release.
- **P1:** blocks 1.0 / production.
- **P2:** should be fixed before 1.0, or explicitly accepted.
- **P3:** polish.

### P0: none open

| ID | Issue | Status |
|---|---|---|
| P0-1 | Transcript lines already shown on screen could be missing from history when **Stop** was pressed: the pending write was cancelled and queued finals were dropped. Found by the new 60-minute stability test. | **Fixed**, regression test added |
| P0-2 | Transitive `System.Security.Cryptography.Pkcs` 8.0.1 with a high advisory (GHSA-846f-f764-76mx), arriving with PDFsharp | **Fixed** (pinned 10.0.15) |

### P1: block 1.0

| ID | Issue | Status / plan |
|---|---|---|
| P1-1 | No real AI provider request has ever been made (no keys on the dev PC). Parsers and error handling are tested only against documented formats with fake transports. | **Open.** First beta task: `GDIA_LLM_TESTS=1` with Claude and OpenAI keys; scenario C. |
| P1-2 | Real transcription (OpenAI Realtime) not verified end to end during M5 | **Open** (`GDIA_OPENAI_TESTS`) |
| P1-3 | Meeting-app audio capture never verified with real meeting audio. Process-loopback activation only (Chrome, Edge, new Teams); Zoom not installed. | **Open.** Compatibility matrix marks everything "not verified". |
| P1-4 | Installer: built and silently test-installed (install → smoke test → uninstall) in GitHub Actions (GitHub Actions run 46859424619 (2026-12-02, windows-latest)); interactive wizard, upgrade and the uninstall data prompt not tried by hand | **Partly done.** Manual check pending. |
| P1-5 | No clean-machine test (fresh Windows 10 and 11 VM, standard user) | **Open** |
| P1-6 | Exported DOCX and PDF not opened by hand in Microsoft Word or a PDF viewer. The PDF is verified by re-parsing with PdfPig. | **Open** (scenario F) |
| P1-7 | Manual screen-sharing check of privacy mode in a meeting app | **Open** (scenario I) |

### P2: before 1.0 or accepted

| ID | Issue | Status |
|---|---|---|
| P2-1 | Binaries and installer are unsigned; SmartScreen warns | **Open.** No certificate. Releases are labelled unsigned, with SHA-256 checksums and a manifest. The process is documented. |
| P2-2 | No update mechanism | **Deferred by design.** The documented plan is check-only and opt-out. |
| P2-3 | Local Whisper transcription (offline speech-to-text) still pending from M2 | Open |
| P2-4 | Playback leaking into the microphone (no echo gate) mislabels interviewer speech as the candidate's on combo-jack headsets | Open (documented workaround) |
| P2-5 | Startup: 17 page view models are built eagerly (~250 ms of a 1.25 s warm start) | Open, optional |
| P2-6 | PDFsharp 6.5.0 available (we ship 6.2.4) | Deferred until after beta |
| P2-7 | Offline operation verified only with simulated failures (provider and network error tests, mock providers). Not tested with the network physically disconnected. | Open. Covered in beta. |
| P2-8 | `ClearTemporaryFiles` removes every `%TEMP%\gdia-*` folder, including another running instance's temporary folders (for example a smoke test) | Accepted: only one instance runs per user |

### P3: polish

| ID | Issue |
|---|---|
| P3-1 | Several combo boxes show raw enum names ("MidLevel", "LocalHashing", "AuthoritativeDocumentation", "Information") instead of friendly labels |
| P3-2 | Export language option "Original language" produces the same output as "English and Mandarin" |
| P3-3 | `GDIA_EVAL_REPORT` means "1 = on" for the retrieval report but "output path" for the answer-quality report |
| P3-4 | Some sliders allow a narrower range than the stored setting accepts (question completion, follow-up window, context budget) |
| P3-5 | Screenshot harness renders toggle switches as off and some Diagnostics rows slightly misaligned (test tooling only) |
| P3-6 | The export service supports "keep both" naming, but the dialog never offers it (it uses the Save dialog's overwrite prompt) |

### Fixed during M5 (besides P0)

* A damaged backup's compressed data surfaced as a raw `InvalidDataException`; it now gives a clear "archive is
  damaged" message. The flaky backup-corruption test is now deterministic.
* Overlay improvements:
  - follow streaming answers: opt-in, pauses when you scroll up, resumes at the bottom or on resize;
  - lock position and size;
  - separate background opacity;
  - caption line spacing;
  - restore defaults;
  - accessible names for the icon buttons.
* Logging controls on Diagnostics (level, retention). They were previously settable only in `settings.json`.
* Release ZIP entries used backslash separators (`Compress-Archive` in PowerShell 5.1); they now use spec
  separators.

## 3. Release gates

| Gate | Beta | 1.0 |
|---|---|---|
| Build 0 warnings, all non-opt-in tests green | ✅ | required |
| No known vulnerable dependency; notices generated | ✅ | required |
| Package audit (no personal data or credentials) + smoke test of the published exe | ✅ | required |
| P0 open = 0 | ✅ | required |
| P1 open = 0 | ❌ (7 open) | required |
| Installer built and test-installed | ✅ silent test install in CI; manual pending | required |
| Signed binaries | ❌ | strongly recommended |
| Measured real-provider latency within targets | ❌ | required |

## 4. Versioning decision

The version is `0.9.0-beta.1`, set in `Directory.Build.props`; assembly and file version 0.9.0.0. `1.0.0`
needs every 1.0 gate above. See [CHANGELOG.md](../CHANGELOG.md).
