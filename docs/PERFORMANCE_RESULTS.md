# Performance results

Final measurements for 0.9.0-beta.1 on **2026-12-02**, taken after the Milestone 5 changes. The environment and
method are in [PERFORMANCE_BASELINE.md](PERFORMANCE_BASELINE.md): i7-10700F, Windows 11 build 26200,
.NET 10.0.15. **No real AI or transcription provider was available.** Everything that depends on a provider is
listed as *unmeasured*; nothing is estimated.

## Targets

| Target | Threshold | Result | Status |
|---|---|---|---|
| Warm start, process start → main window | ≤ 2.0 s | P50 1.28 s, max 1.32 s (n = 5) | **Met** |
| First start after install (incl. antivirus scan) | ≤ 5.0 s | 4.61 s (n = 1) | **Met** on this PC, with little margin |
| Memory at startup (working set) | ≤ 300 MB | 246–247 MB (private 218–219 MB, managed 50–51 MB) | **Met** |
| App-side answer pipeline overhead, P95 (pipeline-only) | ≤ 50 ms | ≤ 0.6 ms in all 5 language configurations | **Met** |
| Memory growth over a 240-minute session | ≤ 64 MB managed | 42.4 → 41.9 MB (none) | **Met** |
| Lines lost or duplicated in long sessions | 0 | 0 of 720 (240 min) | **Met** (after fixing a Stop data-loss bug) |
| Session history page / search, 1,000 sessions | ≤ 200 ms | 1.3 ms / 2.1 ms | **Met** |
| Export of a 2-hour transcript, any format | ≤ 5 s | ≤ 0.54 s | **Met** |
| First suggestion sentence after a question, real provider | P50 ≤ 2.5 s, P95 ≤ 5 s | — | **Unmeasured** (no keys) |
| Final caption after speech ends, real transcription | P50 ≤ 1.5 s | — | **Unmeasured** (no keys) |
| UI stays responsive while streaming (no frame > 100 ms) | — | Live-state update 7.6 µs per line, excluding WPF layout | **Partly measured** |

The thresholds were set for this milestone. They are reasonable interactive limits for a desktop app used live,
and the real-provider ones bound what a candidate can use mid-conversation.

## Startup (published Release exe, self-contained, ReadyToRun)

| Run | Process → window | Breakdown (ms) |
|---|---|---|
| First start after publishing | 4,609 ms | host 849 · database 203 · retention+profiles 379 · view models 511 · window 420 · show 411 |
| Warm 1–5 | 1,277 / 1,320 / 1,286 / 1,225 / 1,240 ms | host ≈ 65 · database ≈ 49 · retention+profiles ≈ 154 · view models ≈ 249 · window ≈ 168 · show ≈ 287 |

The portable copy started successfully too (first start). The same numbers are recorded in
`artifacts/0.9.0-beta.1/release-manifest.json`, and **Diagnostics → Start-up** shows each launch's numbers.

**Optimization applied: ReadyToRun.** Measured on the same PC, n = 5 per variant:

| Variant | Warm P50 | First start | Unpacked size | ZIP |
|---|---|---|---|---|
| Without ReadyToRun (baseline) | 1,504 ms | 3,972 ms | 199.2 MB | — |
| **With ReadyToRun (shipped)** | **1,251–1,277 ms** (−15 to −17 %; two release runs) | 4,358 / 4,609 ms | 244.6 MB | 101.7 MB |

The first-start difference is within the noise of antivirus scanning on freshly written files: there is one
sample each. Startup phase timings were also added to the log, the diagnostic report and the smoke test.

**Not applied:** lazy creation of the 17 page view models (at most about 250 ms, touches every page).
Trimming and single-file publishing are not supported or are risky for WPF. Both are candidates after beta.

## Answer pipeline (mock provider, zero delay: pipeline-only)

P50 / P95 / max in ms, measured from question detection; n = 40 answers each. Debug build.

| Configuration | First sentence | First aligned pair | Complete | Pinyin per answer |
|---|---|---|---|---|
| English only | 0.1 / 0.1 / 15.4 | 0.1 / 0.1 / 15.4 | 0.1 / 0.2 / 18.1 | 0.0 |
| Mandarin only, no Pinyin | 0.0 / 0.0 / 0.1 | 0.0 / 0.0 / 0.1 | 0.2 / 0.4 / 11.3 | 0.2 / 0.3 / 11.0 |
| Mandarin only + Pinyin | 0.0 / 0.0 / 0.1 | 0.0 / 0.0 / 0.1 | 0.2 / 0.4 / 0.5 | 0.2 / 0.2 / 0.3 |
| English + Mandarin, no Pinyin | 0.0 / 0.0 / 0.1 | 0.1 / 0.1 / 0.2 | 0.2 / 0.6 / 0.7 | 0.1 / 0.2 / 0.6 |
| English + Mandarin + Pinyin | 0.0 / 0.0 / 0.0 | 0.1 / 0.1 / 0.1 | 0.3 / 0.3 / 0.7 | 0.2 / 0.2 / 0.5 |

Context assembly is 0.2–0.3 ms P50 and prompt composition 0.0–0.1 ms P50 in every configuration. The maxima
above 10 ms are first-call JIT.

**With the mock provider's simulated latency** (250 ms to first token, 7-character chunks every 12 ms; n = 10):
first token 261.6 / 264.0 / 264.0, first sentence 308.2 / 311.2, first aligned pair 463.4 / 466.0, complete
2,046 / 2,053 ms. The 12 ms above the simulated 250 ms delay is mostly Windows timer granularity in the mock's `Task.Delay`; the app's own share is the pipeline-only figure above. These are
simulated numbers, not real-provider numbers.

## Long sessions (simulated audio and providers, SQLite on disk)

Session timestamps span the full duration and are replayed 500× faster. English + Mandarin + Pinyin.

| Session | Lines | Stored | Duplicates | Completed answers | Wall time | Managed memory before → after (full GC) | Test-host working set |
|---|---|---|---|---|---|---|---|
| 30 min | 90 | 90 | 0 | 30 | 4.0 s | 41.7 → 41.7 MB | 124 MB |
| 60 min | 180 | 180 | 0 | 60 | 7.6 s | 41.9 → 41.8 MB | 129 MB |
| 120 min | 360 | 360 | 0 | 120 | 14.7 s | 42.1 → 41.9 MB | 133 MB |
| 240 min | 720 | 720 | 0 | 240 | 29.2 s | 42.4 → 41.9 MB | 127 MB |

30 start/stop cycles: managed memory 42.7 → 41.8 MB after a full GC; 18 threads and 394 handles at the end.
In-memory state is bounded: 30 answers kept, conversation collections capped.

The 60-minute run and a 15-cycle start/stop leak check also run in every normal test run
(`LongSessionStabilityTests`).

## Storage, Pinyin, export (Debug build, 1,000 sessions; one has 2,400 lines ≈ 2 hours)

| Operation | Result |
|---|---|
| Pinyin convert + render, 33-character sentence | 0.020 ms |
| Create session / insert one line (own transaction, as live) | 0.96 ms / 0.95 ms |
| Session list page (50) / full-text search over all transcripts | 1.3 ms / 2.1 ms |
| Load a 2,400-line transcript with corrections | 11.2 ms |
| Export: TXT 31 ms (418 KB) · Markdown 18 ms (418 KB) · JSON 41 ms (914 KB) · CSV 19 ms (441 KB) · SRT 19 ms (438 KB) · DOCX 313 ms (47 KB) · PDF 538 ms (367 KB) | |

## Unmeasured, to be done in beta

* Real provider latency. **Diagnostics → Run benchmark** measures P50 / P95 / max over 10 questions with your
  key. Opt-in tests: `GDIA_LLM_TESTS`.
* Real transcription latency (speech end → final caption) with OpenAI Realtime: `GDIA_OPENAI_TESTS`.
* CPU usage during a real meeting with both capture channels, and WPF frame times while streaming.
* Cold boot (empty file cache) and startup on low-end hardware (HDD, 4 GB RAM).
