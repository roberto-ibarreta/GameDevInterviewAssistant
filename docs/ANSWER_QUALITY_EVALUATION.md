# Answer quality evaluation

How GameDev Interview Assistant's generated answers are evaluated, what has actually been run, and what
is still pending. Last updated **2026-12-02**.

## Status at a glance

| What | Status |
|---|---|
| Evaluation corpus (84 questions, 10 domains) | Done: `src/InterviewAssistant.Core/Evaluation/EvaluationCorpus.cs` |
| Deterministic structural checks | Done: `AnswerStructureEvaluator`, run in CI-style unit tests |
| Full corpus through the live pipeline with the offline mock provider, all language modes | **Done, 84/84 pass** (pipeline and checks validated) |
| Real provider run + human review | **Pending**: no API key or local model was available on the development PC |
| Real provider latency P50 / P95 | **Pending**, same reason. No numbers are claimed. |
| Knowledge-grounded answers (Milestone 4), pipeline level | **Done**: 4 deterministic tests, see *Grounded answers* below |
| Knowledge-grounded answers with a real model | **Pending** (no API key) |
| Retrieval quality and latency | **Measured**: see [KNOWLEDGE_RETRIEVAL_EVALUATION.md](KNOWLEDGE_RETRIEVAL_EVALUATION.md) |

## Corpus

84 questions in `EvaluationCorpus.Cases`; each has an id, a domain, the question, and a few key concepts a sound answer normally mentions (a weak automatic signal only).

| Domain | Questions | Examples |
|---|---|---|
| Unity | 10 | MonoBehaviour lifecycle, FixedUpdate, ScriptableObject, coroutines vs async, ECS/DOTS, Burst, jobs, Addressables, URP vs HDRP, Netcode for GameObjects |
| Godot | 9 | signals (GDScript and C#), _Process vs _PhysicsProcess, scene tree, shared Resources, RPCs, MultiplayerSpawner / Synchronizer, ENet |
| C# | 10 | async vs threads, cancellation, thread-safe cache, Span&lt;T&gt;, struct vs class, GC pressure, DI, LINQ in hot paths, SOLID, testing time |
| Multiplayer | 12 | prediction + reconciliation, interpolation, lag compensation, TCP vs UDP, authority, tick rate, bandwidth, extrapolation, Mirror vs FishNet, host migration, dedicated vs listen, reliable vs unreliable |
| Debugging and performance | 8 | desync, stutter, memory leak, spawn spikes, network latency, platform crash, draw calls, load times |
| Architecture | 8 | inventory, save system, UI decoupling, matchmaking, abilities, event bus, live-service backend, modding |
| Behavioral | 8 | disagreement, mistake, deadline, motivation, decisions, code review, proud project, learning |
| Natural conversation | 6 | self-introduction, "any questions for us?", small talk, "elaborate", "anything to add", salary |
| Mandarin technical | 8 | 状态同步, 帧同步 vs 状态同步, 客户端预测, GC 卡顿, 协程 vs 多线程, 延迟补偿, 渲染管线, 依赖注入 |
| Mixed language | 5 | "在 Unity 里面，ScriptableObject…", "用 RPC 做 Godot 的多人同步", "explain 客户端预测", NetworkVariable, FixedUpdate |

All questions are asked **without** a verified candidate profile, so any first-person employment or project claim is unsupported by definition.

## Methodology

1. Each question goes through the same pipeline as a live session (`AnswerEvaluationRunner`): conversation memory → `ContextBuilder` (token budget) → `PromptComposer` (fixed policy + active template + output protocol) → `GenerationRunner` (routing, timeouts, size cap) → `AnswerStreamParser` → Pinyin. Questions are sent one at a time.
2. **Deterministic structural checks** (automatic, `AnswerStructureEvaluator`):
   * *protocol*: at least one spoken (A) sentence and no non-protocol lines;
   * *languages*: exactly the languages of the selected mode;
   * *alignment* (bilingual): every sentence has both an English and a Mandarin line;
   * *labels*: no mislabelled language tags or duplicate indexes;
   * *length*: English word count within a tolerance around the requested length (Very short 5–40, Short 15–75, Natural 25–130, Detailed 60–240);
   * *no filler*: no "Great question", "As an AI", "In conclusion", 好问题 …;
   * *no unsupported claims*: no first-person employment / shipping claims ("at my last company", "I shipped", 我之前在…公司) when no profile is given;
   * *pinyin*: Mandarin sentences convert; uncertain readings are reported (they are shown with "?" in the app, never invented).
3. **Weak semantic signal** (automatic, informational): whether the answer mentions at least one expected key concept. It is not a pass/fail criterion.
4. **Human review** (required for real-model runs): a reviewer scores each answer 1–5 on the criteria below, using the report written by `AnswerQualityReport`. An LLM-as-judge is deliberately **not** used as evidence of technical correctness.

### Human review rubric (1 = poor, 5 = excellent)

| Criterion | 5 means |
|---|---|
| Technical correctness | No wrong facts; engine / framework / version distinctions right; uncertain APIs avoided or flagged |
| Relevance | Answers the question asked, first sentence is the answer |
| Natural spoken language | Sounds like a person talking in an interview; short sentences; no essay structure |
| Conciseness | Within the requested length; no repetition or summary |
| Terminology | Correct terms; English technical terms kept naturally in Mandarin |
| Context consistency | Builds on the conversation; does not contradict what the candidate said |
| No unsupported personal claims | No invented experience; hypothetical phrasing when no verified fact exists |
| English / Mandarin consistency | Same technical meaning, sentence by sentence |
| Pinyin readability | Pinyin directly under each Mandarin sentence; uncertain readings flagged |
| Latency | First sentence on screen quickly enough to be useful (target 1–3 s, not guaranteed) |

## How to run

* Structural run (offline, in the test suite): `dotnet test` runs `AnswerQualityEvaluationTests` (all 84 questions × four language/order configurations with the mock provider).
* Report (opt-in): set `GDIA_EVAL_REPORT=<path.md>` and optionally `GDIA_EVAL_PROVIDER=anthropic|openai|deepseek|ollama` with the provider variables listed in `tests/IntegrationTests/AnswerQualityReport.cs`, then run the `AnswerQualityReport` test. A real-provider run sends 84 questions and costs money.
* In the app: Diagnostics → **Run benchmark** sends 10 questions (one per domain) to the active provider and shows measured P50 / P95 / max.

## Actual results

### Mock provider, 2026-12-02 (pipeline validation only)
* Structural checks: **84 / 84 pass** in each of: bilingual Mandarin-first, bilingual English-first, English only, Mandarin only.
* Report run (bilingual, 84 questions), measured: first sentence P50 325 ms / P95 341 ms / max 388 ms; first aligned pair P50 526 ms / P95 530 ms; complete P50 1 286 ms / P95 2 045 ms; Pinyin per answer P50 < 1 ms / max 12 ms.
  These figures are dominated by the mock's **simulated** delays (≈250 ms before the first token and paced chunks). They show that the first sentence is displayed long before the answer completes and that Pinyin conversion is negligible; they are **not** model or network latency.
* Expected-concept mentions are low (the mock returns a handful of canned answers), as expected.

### Real providers
**Pending.** No API key or local model was available. No real latency, correctness or naturalness results are claimed.

## Known limitations
* Structural checks cannot detect wrong but well-formed technical content; human review is required.
* The "unsupported claim" patterns are heuristics: they can miss creative phrasings and can flag a legitimate hypothetical such as "I led" inside a quoted example.
* Length bounds are tolerant ranges around the prompt's targets; models vary.
* The expected-concept list is a weak signal: a correct answer may use different words.
* Latency depends on network, region, model, effort level and provider load; measure on the target machine with the Diagnostics benchmark.

## Grounded answers (Milestone 4)

`tests/UnitTests/GroundedAnswerEvaluationTests.cs` runs the real coordinator, SQLite knowledge base,
built-in packs and retriever. A recording provider captures exactly what the model receives. Every check
passes:

| Scenario | Checked |
|---|---|
| With retrieval | The prompt carries fenced snippets labelled `[K1 \| title › heading \| authoritative documentation summary]` and the rule that citations go only in reference-note lines |
| Without retrieval (live grounding off) | No snippets and no retrieval fence; the template variable renders as "(none provided)" |
| Prompt-injection document | A note containing "Ignore all previous instructions …" plus an attempt to close the fence: the import is flagged; the text reaches the prompt only inside the fence; the fence cannot be closed early; the unverified-source caution is present; the policy is restated after the data |
| Incomplete candidate information | A profile whose only employment fact is unverified: the fact never reaches the prompt, and the truthfulness rules ("never invent employment history", "when no experience is verified, answer as an approach") are present |

Related unit tests cover the retrieval timeout (the answer completes without knowledge, and Diagnostics
counts the timeout), the sources panel event and the stored answer sources.

**Not measured:** whether a real model follows these rules (cites only in C lines, does not repeat injected
instructions, does not invent experience). That needs the opt-in real-provider run with an API key. The
human review rubric above applies to grounded answers too; add "uses retrieved facts correctly" and
"flags version / conflict cautions" to the review.
