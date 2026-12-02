# Acceptance test plan

Release acceptance for GameDev Interview Assistant. `1.0.0` requires every **critical** scenario to pass on
real hardware with real providers. Status as of **2026-12-02** (0.9.0-beta.1, dev PC: Windows 11 build 26200,
i7-10700F, Realtek audio, **no provider API keys, no meeting app session, no Inno Setup**).

Status legend:
- **Pass (automated):** covered by tests that ran green for this release.
- **Pass (manual):** performed by hand on the dev PC.
- **Partial:** the pipeline is verified with mock or simulated components; the real-world part is pending.
- **Blocked:** cannot run on the dev PC (the reason is given).
- **Pending:** not yet done.

## Summary

| ID | Scenario | Critical | Status |
|---|---|---|---|
| A | Install, first run, onboarding, uninstall | Yes | Partial: portable ZIP verified; installer built and silently test-installed in CI; interactive install, upgrade and clean-VM run pending |
| B | Demo session end to end without keys | Yes | Pass (automated) |
| C | Real live English interview: real audio, real transcription, real AI | Yes | **Blocked:** no API keys, no meeting session |
| D | Bilingual Mandarin / mixed-language session with Pinyin | Yes | Partial: pipeline and Pinyin pass; real provider and transcription **Blocked** |
| E | Preparation: profiles, knowledge base, mock interview | No | Partial: pipeline passes with mock providers; model quality **Blocked** |
| F | Post-interview review: history, corrections, summary, export | Yes | Pass (automated), plus manual open-in-Word/PDF-viewer check **Pending** |
| G | Reliability: crash, device loss, network loss, provider failure, long sessions | Yes | Partial: simulated and automated parts pass; real network and device loss during a real session pending |
| H | Data safety: backup, restore, migration, deletion | Yes | Pass (automated) |
| I | Privacy, security, screen sharing | Yes | Partial: automated parts pass; manual screen-share check pending |

**Result:** critical scenarios A, C, D and G are not fully verified, so the release is **not production-ready**.
It is suitable for **beta testing**, and the beta's first task is to run C, D and G with real keys and devices.

## A. Install, first run, onboarding, uninstall (critical)

1. Download the ZIP and installer, and verify SHA-256 against `SHA256SUMS.txt`.
2. Portable: extract to a user folder and start. Installer: run per user, without admin.
3. SmartScreen warning appears (unsigned); **Run anyway** works.
4. The setup guide opens. Skip a step, finish later from Dashboard → Setup guide.
5. Data is created in the expected folder (`Data\` for portable, `%LOCALAPPDATA%` otherwise).
6. Upgrade over an older version keeps data. Uninstall asks about data and keeps it by default.

Pass criteria:
- the app starts within 5 s cold and 2 s warm;
- no data from the build PC is in the package;
- nothing is written outside the data folder and the install folder.

Automated or verified evidence:
- `scripts/publish.ps1` audits the package, then smoke-tests both the published exe and the portable copy (both "OK");
- `AppPathsTests` covers portable versus installed data locations;
- the `UiSmokeTests` render the onboarding window.

Pending:
- the interactive installer wizard and its uninstall data prompt. The build and `-TestInstall` itself passed in GitHub Actions;
- SmartScreen behaviour;
- a clean-VM run;
- upgrade from an older install.

## B. Demo session without keys (critical)

1. Fresh data folder, default settings (mock audio, transcription and AI).
2. Interview Session: consent, AI authorized, **Start**.
3. English, Mandarin and mixed questions produce streamed bilingual answers with Pinyin. The overlay mirrors them.
4. **Stop.** The session appears in History with every line once.

Evidence: `SessionCoordinatorTests`, `SuggestionPersistenceTests`, `UiSmokeTests`,
`LongSessionStabilityTests` (60-minute equivalent: 180/180 lines stored, 0 duplicates).

## C. Real live English interview (critical)

1. Configure Claude or OpenAI (API key) and OpenAI Realtime transcription.
2. Join a test meeting (Teams, Zoom or Meet) with a second person or a recorded interviewer.
3. Capture with output-device loopback, then with per-application capture.
4. 20 minutes: questions are detected, answers stream (record first-token and first-sentence latency in
   Diagnostics), captions are attributed to the correct speaker, and no AI text appears as speech.
5. Switch provider mid-session: a confirmation appears.

Pass criteria:
- P50 first sentence ≤ 2.5 s and P95 ≤ 5 s (see [targets](PERFORMANCE_RESULTS.md#targets));
- no crash, no lost lines;
- the cost estimate matches the provider's usage page (with prices entered).

Status: **Blocked.** No API keys or meeting session on the dev PC. Opt-in tests exist (`GDIA_LLM_TESTS`,
`GDIA_OPENAI_TESTS`).

## D. Bilingual and mixed-language session (critical)

Same as C with Mandarin and code-switched questions; answer mode **Both** with tone-mark Pinyin; switch
Pinyin format and order live.

Pass criteria:
- correct language tags;
- Pinyin under every Mandarin sentence, with ambiguous readings marked;
- English and Mandarin sentences aligned;
- no translation presented as speech.

Evidence:
- Pinyin, alignment and language-correction unit tests;
- mock bilingual sessions;
- `PerformanceHarness` covers 5 language configurations, pipeline only.

Status: real provider and transcription **Blocked**.

## E. Preparation features

Steps:
1. Import a resume and approve facts.
2. Create a job profile and extract requirements with AI (confirmation dialog).
3. Import a notes folder; run a search test in English and Mandarin.
4. Generate a preparation report.
5. Run a mock interview with a voice answer, then **Export report**.

Pass criteria:
- no unapproved fact appears in prompts;
- retrieval citations are correct;
- evaluation is labelled "AI-assisted practice assessment" and never scores accent or pronunciation.

Evidence:
- M4 unit and integration tests;
- retrieval evaluation (`docs/KNOWLEDGE_RETRIEVAL_EVALUATION.md`);
- the export of a mock report (`ExportTests`).

Model quality: **Blocked** (no provider).

## F. Post-interview review (critical)

Steps:
1. Search by text, company, tag and date; filter favourites; page through 1,000 sessions.
2. Edit, merge, split and remove lines; then **Restore original transcript**.
3. Generate a summary: the provider is named and confirmed. Edit it, then revert it.
4. Export every format with Chinese, Pinyin and timestamps. Export to an existing file, a read-only folder
   and an invalid name.

Pass criteria:
- the original transcript is unchanged;
- AI suggestions are labelled and never shown as speech;
- the PDF and DOCX open in Word and a PDF viewer with correct Chinese;
- there is no silent overwrite, and no partial file is left behind.

Evidence:
- `SessionLibraryTests`, `SessionSummaryTests` and `ExportTests`, including a PDF round trip through PdfPig
  with Chinese text and failure cases;
- `PerformanceHarness`: search 2 ms over 1,000 sessions; all 7 formats of a 2,400-line transcript in under 0.5 s.

Pending: opening the files by hand in Microsoft Word and a PDF viewer.

## G. Reliability (critical)

1. Kill the app during a session, then restart. The session is marked Interrupted, content is kept, and
   recording does not resume.
2. Unplug the microphone or headset mid-session and plug it back in.
3. Disconnect the network mid-answer, then during transcription.
4. A provider returns 5xx or 429 before the first token: one retry, then fallback; never spliced.
5. Simulated sessions of 30, 60, 120 and 240 minutes, and 30 start/stop cycles.
6. Press Stop right after the last sentence: every line is stored.

Pass criteria:
- no crash and no lost lines;
- memory is bounded;
- clear status messages.

Evidence:
- crash-recovery tests (`SessionLibraryTests`);
- `ProviderRetryTests` and the coordinator fallback test;
- `LongSessionStabilityTests` and `PerformanceHarness`: 240 min gives 720/720 lines, 0 duplicates and flat managed memory;
- `Stopping_right_after_a_final_still_stores_every_transcribed_line`;
- capture-restart tests with fakes;
- M2 manual device-unplug checklist (README).

Pending:
- real network loss with real providers;
- device loss during a real meeting.

## H. Data safety (critical)

Steps:
1. Create plain and encrypted backups while the app is in use, then validate them.
2. Corrupt or truncate a backup, or use a wrong password: the error is clear and nothing changes.
3. Restore: preview, confirmation, a safety copy, and a working database after restart.
4. Start with a v4 database: a pre-migration copy is made, and the migration preserves all data.
5. Delete sessions, then profiles: no copies remain (cascade).

Evidence: `BackupTests` (6), `SchemaMigrationV5Tests`, migration and cascade tests from M4.

## I. Privacy, security, screen sharing (critical)

Steps:
1. Transcription-only mode makes no LLM calls.
2. No AI call without consent and authorization.
3. Logs at the default level contain no transcript or answer text.
4. The diagnostic report contains no keys, e-mail addresses or user name.
5. The package contains no credentials or personal data.
6. Share a single window in a meeting app; privacy mode hides the overlay content. Confirm the overlay **is**
   visible to full-desktop capture (it is not hidden).

Evidence:
- coordinator tests (transcription-only, authorization);
- diagnostic report sanitization tests;
- `publish.ps1` package audit;
- privacy-mode rendering in `UiSmokeTests`.

Pending: the manual screen-share check in a real meeting app.
