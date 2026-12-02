# Performance baseline

Measured on **2026-12-02**, before any Milestone 5 performance change. Final numbers after the changes are in
[PERFORMANCE_RESULTS.md](PERFORMANCE_RESULTS.md). Every number here was measured; nothing is estimated.

## Environment

| | |
|---|---|
| CPU / RAM | Intel i7-10700F (8 cores, 16 logical), 31.8 GB |
| OS | Windows 11 Pro, build 26200 |
| Runtime | .NET 10.0.15 (SDK 10.0.404) |
| Storage | SQLite on the local NVMe/SSD system drive (`%TEMP%`) |
| Providers | **None real.** No API keys were available, so all AI and transcription numbers use the built-in mock providers. |

## What can and cannot be measured here

| Measured | Not measured (needs real keys, devices or an interactive UI) |
|---|---|
| App-side answer pipeline (context, prompt, stream parsing, alignment, Pinyin, UI state) for 5 language configurations | Real provider first-token / first-sentence latency (network + model) |
| Long-session stability: 30, 60, 120, 240 simulated minutes | Real transcription latency (speech end → final caption) |
| Start/stop leak checks | WPF frame times and UI-thread stalls while streaming in a live window |
| SQLite, Pinyin, export, startup (published exe) | CPU and GPU load during a real meeting with audio capture |

**Pipeline-only** numbers use a mock provider with zero delay. They show the app's own processing cost, *not*
the latency a user sees, which is dominated by the provider. That label is repeated next to every such figure.

## Method

* **Harness:** `tests/IntegrationTests/PerformanceHarness.cs`, opt-in. Run it with:
  ```powershell
  $env:GDIA_PERF_REPORT = '1'; $env:GDIA_PERF_REPORT_PATH = "$env:TEMP\gdia-perf.md"
  & <build>\IntegrationTests.exe -filter "/*/*/PerformanceHarness/*"
  ```
  It drives the real `InterviewSessionCoordinator` with the scripted mock transcription, the mock LLM and SQLite on
  disk. Debug build, inside the test-host process.
* **Long sessions:**
  - utterances are 20 s apart on the session clock (one question and two candidate lines per minute), so a
    "240-minute" session really has 240 minutes of timestamps;
  - the script is replayed 500× faster in wall-clock time;
  - managed memory is measured after a full GC.
* **Startup:** the published, self-contained Release exe run with `--smoke-test`. It uses a throw-away data
  folder, builds the host, opens and migrates the database, builds every view model and the main window, shows
  it, and writes timings.
  - **"Warm"** = files in the OS cache.
  - **"First start"** = first run right after the files were written, which includes antivirus scanning.
  - A true cold boot (empty file cache after a restart) was not measured.

## Baseline results

### Answer pipeline, mock provider with zero delay (pipeline-only), n = 40 answers each

P50 / P95 / max in ms, measured from question detection.

| Configuration | Context | Prompt | First sentence | First aligned pair | Complete | Pinyin per answer |
|---|---|---|---|---|---|---|
| English only | 0.2 / 0.5 / 8.7 | 0.1 / 0.2 / 12.0 | 0.1 / 0.1 / 15.4 | 0.1 / 0.1 / 15.4 | 0.1 / 0.2 / 18.3 | 0 |
| Mandarin only, no Pinyin | 0.2 / 0.2 / 0.3 | 0.1 / 0.1 / 3.7 | 0.0 / 0.0 / 0.1 | 0.0 / 0.0 / 0.1 | 0.2 / 0.4 / 10.7 | 0.2 / 0.3 / 10.5 |
| Mandarin only + Pinyin | 0.2 / 0.2 / 0.3 | 0.1 / 0.1 / 1.0 | 0.0 / 0.0 / 0.1 | 0.0 / 0.0 / 0.1 | 0.2 / 0.3 / 0.4 | 0.2 / 0.2 / 0.3 |
| English + Mandarin, no Pinyin | 0.2 / 0.2 / 0.3 | 0.0 / 0.1 / 0.1 | 0.0 / 0.0 / 0.1 | 0.1 / 0.1 / 0.1 | 0.3 / 0.4 / 0.7 | 0.1 / 0.2 / 0.6 |
| English + Mandarin + Pinyin | 0.2 / 0.2 / 0.3 | 0.1 / 0.1 / 0.1 | 0.0 / 0.0 / 0.0 | 0.1 / 0.1 / 0.1 | 0.3 / 0.3 / 0.7 | 0.2 / 0.2 / 0.6 |

The maxima of 8–18 ms are first-call JIT costs in the first configuration. The app's own processing is well
under 1 ms per answer at P95: provider latency will dominate.

### Long sessions (first harness version)

The first stability run **failed**, which is why the baseline matters:
- **60 minutes: 175 of 180 lines stored.** Two causes were found.
  1. A synthetic-script artifact: compressed timestamps put the whole session inside the de-duplicator's 10 s
     window, and "… (case 1)?" is a prefix of "… (case 17)?". The script was fixed to use real 20 s spacing.
  2. A **real defect**. `StopAsync` cancelled the pending SQLite write of a final line that was already shown
     on screen, and dropped finals still queued for the ingest loop. **Fixed**: persisted with
     `CancellationToken.None`, and queued finals are drained on stop. A regression test was added.
- After the fixes: 30 / 60 / 120 / 240 minutes stored 90 / 180 / 360 / 720 lines with **0 duplicates**.
  Managed memory after a full GC was 42.1 → 41.9 MB, 42.0 → 41.9, 42.1 → 41.9 and 42.4 → 42.0 MB (flat).
- 30 start/stop cycles: managed memory 42.7 → 41.9 MB; 18 threads and 406 handles at the end.

### Simulated provider latency

The first run reported **n/a**. A new question arrived every 120 ms of wall time and superseded each answer
before the simulated 250 ms first token. The harness was fixed by replaying that run 20× faster, not 500×.

### Storage, Pinyin, export (Debug build)

| Operation | Baseline |
|---|---|
| Pinyin convert + render, 33-character sentence | 0.019 ms |
| Create session / insert one transcript line (own transaction) | 0.98 ms / 0.97 ms |
| Session list page of 50 (1,000 sessions) | 1.4 ms |
| Full-text search over all transcripts | 2.0 ms |
| Load a 2,400-line transcript with corrections | 10.9 ms |
| Export of 2,400 lines: TXT / MD / JSON / CSV / SRT / DOCX / PDF | 31 / 19 / 41 / 19 / 19 / 298 / 493 ms |
| Live-state update per streamed answer line (no WPF layout) | 7.6 µs |

### Startup (published Release exe, self-contained, **without ReadyToRun**)

| | Process start → main window shown |
|---|---|
| First start after publishing | 3,972 ms |
| Warm, n = 5 | P50 1,504 ms, min 1,448, max 1,580 |
| Publish size | 199.2 MB |

Phase breakdown of a warm start (Release, ReadyToRun build, n = 3; it was instrumented after the ReadyToRun
measurement):

| Phase | ms |
|---|---|
| Runtime + `App` construction, before `OnStartup` | ≈ 290 |
| Host build and start | 66–69 |
| Database open + migrations | 41–43 |
| Retention + profile initialisation | 134–141 |
| View models: 17 pages, including first-use Pinyin dictionary, coordinator and audio device enumeration | 239–272 (Dashboard 146, Audio 41, others ≤ 12) |
| Main window XAML | 160–161 |
| First show (layout + render) | 277–288 |

## Conclusions that guided optimization

1. The app's own answer pipeline costs < 1 ms at P95. Optimizing it would not change user-visible latency, so it
   was left alone. User-visible latency must be measured with real providers.
2. Long sessions are bounded in memory. The only defect found was data loss at Stop, and it was fixed.
3. Startup is dominated by JIT and first-use initialisation. ReadyToRun was the cheapest lever (see results).
   Making the 17 page view models lazy would save at most about 250 ms and touches every page, so it was
   deferred.
4. Exports, search and history loading are far below interactive thresholds even for 2-hour sessions.
