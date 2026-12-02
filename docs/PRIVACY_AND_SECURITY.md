# Privacy and security

What GameDev Interview Assistant stores, what it sends where, how it protects that data, and the results of
the Milestone 5 security review. Applies to 0.9.0-beta.1. Details for profiles, documents and the knowledge
base are in [PRIVACY_AND_DATA.md](PRIVACY_AND_DATA.md).

## Principles

* **Local first.** Everything is stored on this PC in one folder. There is no account, no telemetry, no
  analytics, no crash upload and no automatic update check.
* **You decide what leaves the PC.** Data goes only to the providers you configure, with your own keys.
  Live answers need **recording consent** and the per-session **AI assistance is authorized** toggle.
  **Transcription-only** mode never calls an AI model.
* **Responsible use.** The app is for practice, and for live interviews where AI assistance is explicitly
  permitted. It does **not** hide itself from screen sharing, screen capture, proctoring or meeting software.
  It does not inject into meeting apps and does not use `WDA_EXCLUDEFROMCAPTURE`. The overlay is visible to
  full-desktop capture. Use **presentation privacy mode** (or hide the overlay), and share a single
  application window.

## What is stored

| Data | Where | Notes |
|---|---|---|
| Settings | `settings.json` | No secrets. Debounced, atomic writes. |
| API keys (AI, transcription, embeddings) | `secrets\` | Encrypted with Windows DPAPI for the current Windows user. Never in settings, logs, exports, backups or diagnostic reports. |
| Sessions, transcripts, corrections, suggestions, summaries, profiles, jobs, knowledge, mock interviews | `sessions.db` (SQLite) | Transcript and suggestion storage can be switched off (**Privacy → Data retention**). Retention in days is optional. |
| Logs | `logs\app-<date>.log` | Level and retention are configurable (**Diagnostics**). No transcript, answer, prompt or key text unless you enable **Write transcript text to log files**. |
| Raw audio | — | Never stored. |

The data folder is `%LOCALAPPDATA%\GameDevInterviewAssistant\`, or `Data\` next to the app in portable mode.

## What is sent, and to whom

| Data | Receiver | When |
|---|---|---|
| Interviewer and/or microphone audio | Your transcription provider (for example OpenAI Realtime) | During a session with recording consent, only for the channels you enable. The mock transcription provider sends nothing. |
| Recent transcript (budgeted), detected question, approved candidate facts, job summary, retrieved knowledge snippets | Your active AI provider (or its fallback, before the first token only) | For each live answer, while AI assistance is authorized |
| Session transcript (without AI suggestions or removed lines) | The AI provider named in the confirmation dialog | Only when you click **Generate summary** and confirm |
| Resume / job description | The AI provider named in the confirmation dialog | Only with **Allow AI extraction** and per-request confirmation |
| Chunk text and queries | A remote embedding endpoint | Only with **Allow a remote embedding endpoint** |
| Neutral test question (no candidate data) | The provider being tested | **Test generation**, and the onboarding AI test |

Live provider changes during a session ask for confirmation, because the new provider would receive the
conversation. **Privacy → What leaves this computer (current settings)** shows the current configuration in plain language.

## Security review (Milestone 5)

The review covered credential handling, logging, untrusted input, network, files and exports, backups,
packaging and dependencies. Findings and their status:

| # | Area | Finding / check | Result |
|---|---|---|---|
| S1 | Credentials | Keys only in the DPAPI store; redacted from exception and provider messages (`SecretRedactor`) | OK (tests) |
| S2 | Credentials | Backups must not contain keys | OK: `secrets\` excluded by design; test asserts no key material in the archive |
| S3 | Credentials | Release packages must not contain keys, databases, settings or logs from the build PC | OK: `scripts/publish.ps1` fails the build on forbidden files or key-like strings |
| S4 | Credentials | A way to remove all stored keys | Added: **Delete stored API keys…** |
| S5 | Logging | Transcripts, answers, prompts and keys are not logged by default | OK: only guarded `LogSensitiveContent` debug lines contain text |
| S6 | Logging | Unbounded log growth | Fixed: retention days (default 14) and level setting; **Clear diagnostic logs** |
| S7 | Diagnostics | Reports must not leak secrets or personal text and must not be uploaded | OK: the report redacts keys, tokens, e-mail addresses and the Windows user name, excludes prompts, transcripts and profile text, is previewed and saved only where you choose |
| S8 | Untrusted input | Transcripts, documents, suggestions and retrieved snippets are fenced as untrusted data; the fixed policy is restated after the data | OK (prompt-injection tests from M3/M4) |
| S9 | Untrusted output | Model output is display text only: never executed, never applied to settings, size-capped (24,000 chars) | OK |
| S10 | Imports | Read-only parsing, allow-listed formats, size, page and count limits, no link following, secret redaction | OK (M4 tests) |
| S11 | Network | HTTPS required except localhost; endpoints validated; connect and overall timeouts | OK |
| S12 | Providers | Never splice two providers' text; fall back only before the first token; never report an unavailable provider as healthy | OK: retries are bounded (one same-provider retry for transient errors, tests) |
| S13 | Exports | CSV formula injection (`=`, `+`, `-`, `@` …) | Fixed: values are prefixed with `'`; tests |
| S14 | Exports | Silent overwrite, partial files, device paths, reserved names | Fixed: never overwrite without confirmation; temporary `.partial` file then move; validation; tests |
| S15 | Backups | Integrity and confidentiality | Fixed: SHA-256 manifest, SQLite integrity check, optional AES-256-GCM with PBKDF2-SHA256 (600k), chunk authentication incl. truncation detection; tests |
| S16 | Restore | A restore must not destroy current data | Fixed: validated first, preview and confirmation, safety copy before replacing |
| S17 | Migrations | A failed upgrade must not delete data | Fixed: transactional migrations plus a pre-migration copy; the startup error states data was not deleted |
| S18 | Crash recovery | Must not auto-resume recording | OK: sessions are marked Interrupted; never resumed |
| S19 | Single instance | Two instances sharing one database | Fixed: per-user mutex |
| S20 | Dependencies | Known-vulnerable packages | Fixed: transitive `System.Security.Cryptography.Pkcs` 8.0.1 (GHSA-846f-f764-76mx, GHSA-2fmv-rv2c-59x7) pinned to 10.0.15; now 0 vulnerable or deprecated packages ([DEPENDENCY_AUDIT.md](DEPENDENCY_AUDIT.md)) |
| S21 | Packaging | Unsigned binaries | **Open (P2):** no certificate available. Releases are labelled unsigned, with SHA-256 checksums and a release manifest. See [Installation](INSTALLATION_GUIDE.md#code-signing). |
| S22 | Updates | Update channel integrity | Not applicable: there is no update mechanism (deferred), so nothing is downloaded or executed automatically |
| S23 | Screen capture | Must not claim invisibility or evade monitoring | OK: no capture exclusion; UI and docs state the overlay is visible to capture |

Not done: no external penetration test or third-party code audit. DPAPI protects keys from other Windows
users and from copying the files to another PC, but **not** from malware running as your user. Keep
Windows and antivirus up to date.

## Deleting your data

See [Backup and recovery → Deleting data](BACKUP_AND_RECOVERY.md#deleting-data). Deletions compact the
database. Forensic erasure cannot be guaranteed (SSD wear levelling, File History, cloud sync, your own
backups).

## Reporting a security problem

This is a beta. Please report security issues privately to the maintainer rather than in public issue
threads, and include the app version from **Diagnostics**. A diagnostic report (sanitized, previewed
before saving) can be attached.
