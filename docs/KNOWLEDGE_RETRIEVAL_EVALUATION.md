# Knowledge retrieval evaluation

All numbers on this page were measured by running the code in this repository. Nothing is estimated
or extrapolated. Retrieval is **local and deterministic**: no AI model is called during retrieval, so these
measurements do not depend on any provider or API key.

## What is measured

**Corpus.** The 17 built-in knowledge-pack documents (Unity, Godot C#, C#, multiplayer concepts in
English and Mandarin, Netcode for GameObjects, Netcode for Entities, Mirror, FishNet, Photon PUN /
Fusion / Quantum, Godot MultiplayerAPI, architecture, performance, interview technique), plus two
deliberately **conflicting, outdated notes** imported as *unverified* documents: "UNET is the
recommended library" and "servers must always run at 128 ticks". That is 19 documents and 110 chunks.

**Dataset.** 144 hand-labelled queries in
[`RetrievalEvaluationSet.cs`](../src/InterviewAssistant.Knowledge/Evaluation/RetrievalEvaluationSet.cs).
Each query lists the pack sections (document + heading) that answer it.

| Category | Queries | What it tests |
|---|---|---|
| english | 100 | Unity, Godot, C#, multiplayer concepts, NGO, Netcode for Entities, Mirror, FishNet, Photon, Godot multiplayer, architecture, performance, interview technique |
| mandarin | 14 | Mandarin questions; several are answered only by English documents (cross-language through the terminology dictionary) |
| mixed | 8 | Mixed English / Mandarin questions ("Unity 里 FixedUpdate 和 Update 有什么区别？") |
| engine | 5 | The same generic question with a job-profile engine of Unity or Godot; the other engine must not be returned |
| ambiguous | 5 | Questions with several acceptable answers ("How do RPCs work?") |
| none | 8 | No relevant document exists (cooking, geography, …); the correct result is **an empty context** |
| conflicting | 4 | An authoritative pack section and an outdated unverified note both match |

A label check in the tests ensures every labelled heading exists in the packs.

**Metrics** (K = number of chunks sent to the model; the default is 5):

* **P@K**: share of the returned chunks that are relevant, averaged over answerable queries. With
  fewer than K results, the denominator is the number actually returned, because that is what reaches
  the prompt.
* **R@K**: share of a query's labelled targets that were returned.
* **MRR**: mean reciprocal rank of the first relevant chunk.
* **Hit rate**: at least one relevant chunk returned.
* **No-result accuracy**: share of the "none" queries that returned nothing.
* **Conflicts: authoritative first**: in the conflicting queries, whether the top chunk is authoritative.
* **Conflicts: caution in prompt**: whether the prompt carried the "unverified source" caution.
* **Latency**: wall-clock time of `KnowledgeRetriever.RetrieveAsync` per query after a 10-query warm-up.
* **Context tokens**: estimated tokens of the selected chunks (same estimator as the prompt budget).

## Results

Measured 2026-12-02 on the development PC (16 logical CPUs, .NET 10.0.15, Debug build, in-process,
SQLite on local disk; 19 documents / 110 chunks).

| Configuration | P@K | R@K | MRR | Hit rate | No-result accuracy | Conflicts: authoritative first | Conflicts: caution in prompt | Mean ms | P50 ms | P95 ms | Max ms | Mean context tokens |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| **Lexical (FTS5 + ranking), K=5** (default) | 0.584 | 0.932 | 0.955 | 0.993 | 1.000 | 0.500 | 1.000 | 1.10 | 0.93 | 2.12 | 12.34 | 266 |
| Lexical, K=3 | 0.609 | 0.908 | 0.951 | 0.978 | 1.000 | 0.500 | 1.000 | 1.04 | 0.91 | 1.63 | 11.09 | 218 |
| Hybrid (FTS5 + local hashing vectors), K=5 | 0.585 | 0.934 | 0.951 | 0.993 | 1.000 | 0.500 | 1.000 | 1.90 | 1.84 | 2.39 | 3.76 | 266 |
| Vectors only (local hashing), K=5 | 0.570 | 0.607 | 0.676 | 0.691 | 1.000 | 0.250 | 1.000 | 1.27 | 1.22 | 1.64 | 2.46 | 106 |

Per category (hit rate / MRR; for "none", accuracy):

| Category | Lexical K=5 | Lexical K=3 | Hybrid (hashing) | Vectors only (hashing) |
|---|---|---|---|---|
| english (100) | 0.990 / 0.985 | 0.990 / 0.985 | 0.990 / 0.980 | 0.740 / 0.735 |
| mandarin (14) | 1.000 / 0.929 | 1.000 / 0.929 | 1.000 / 0.929 | 0.500 / 0.500 |
| mixed (8) | 1.000 / 0.823 | 0.875 / 0.792 | 1.000 / 0.823 | 0.500 / 0.438 |
| engine (5) | 1.000 / 1.000 | 1.000 / 1.000 | 1.000 / 1.000 | 0.400 / 0.400 |
| ambiguous (5) | 1.000 / 0.750 | 0.800 / 0.700 | 1.000 / 0.750 | 0.800 / 0.800 |
| conflicting (4) | 1.000 / 0.750 | 1.000 / 0.750 | 1.000 / 0.750 | 0.750 / 0.500 |
| none (8) | 1.000 | 1.000 | 1.000 | 1.000 |

The only answerable query without a relevant chunk in the top 5 (lexical) is `en-pf6`, "What is a good
process for optimizing performance?". Its answer section ("Measure, change one thing, measure
again") shares almost no words with the question; it gets CPU/GPU-bound, LOD and frame-budget
sections instead.

**Latency** is far below the 100–300 ms target. The retrieval timeout in live sessions defaults to
400 ms and was never reached here. On a large personal knowledge base the lexical stage stays an
indexed FTS5 query. The semantic stage is an exact cosine scan over stored vectors: linear in the
number of chunks and cached in memory. A remote embedding endpoint adds a network round trip per
question, which was **not measured** here (see below).

## What the evaluation found and fixed

The first run of this evaluation exposed real defects. The numbers before and after are both measured
(lexical, K=5):

| Run | P@5 | R@5 | MRR | Hit rate | No-result accuracy | Mandarin hit rate | Context tokens |
|---|---|---|---|---|---|---|---|
| First run | 0.290 | 0.895 | 0.920 | 0.956 | 0.625 | 0.643 | 450 |
| After fixes | 0.584 | 0.932 | 0.955 | 0.993 | 1.000 | 1.000 | 266 |

1. **Markdown headings ending in "C#" lost the "#"** ("Godot 4 with C"), because the closing-hash
   rule was too greedy. Fixed: a closing `#` sequence must be separated by whitespace.
2. **The document title's terminology tags were added to every chunk.** A title mentioning "signals"
   made every Godot chunk look like it was about signals, so 信号 / 协程 queries landed on the wrong
   section. Fixed: title words stay searchable, but only a chunk's own heading and text produce tags.
3. **Cross-language queries were diluted.** A Mandarin question about an English document matched only
   through terminology tags while every Chinese bigram counted against it. Fixed: matched tags weigh
   3× in the coverage score, and Chinese question words (怎么, 什么, …) are stop words. Missing terms
   were added (装箱 boxing, 值类型, 闭包, 死锁, 性能优化, …).
4. **One incidental shared word was accepted as relevance** ("world" in "client and server worlds",
   "point" in "fixed-point"). Fixed: a chunk needs a matched technical term, or two matched words (one
   for one- or two-word questions).
5. **Weak matches padded the context.** Fixed: chunks scoring below 40% of the best chunk are left out.
   This roughly doubled precision and cut the context by ~40%.
6. Domain synonyms were added where the frameworks name the same concept differently (Godot
   "multiplayer authority" ≈ ownership; SyncVar / NetworkVariable / [Networked] ≈ networked variable;
   "cheating" ≈ anti-cheat), and English "-ing" forms are stemmed.

Each change is a general rule, not a per-query exception. The tests keep regression floors below the
measured values (`RetrievalEvaluationTests`).

## Lexical vs. hybrid, and what was not measured

* The only embedding provider that runs offline in this repository is **local feature hashing**
  (`HashingEmbeddingProvider`). It turns the same tokens and terminology tags into a vector. It is
  **not a semantic model**, and the measurements show it: alone it is clearly worse (hit rate 0.691),
  and combined with lexical retrieval it changes almost nothing (+0.002 R@5) while doubling latency.
  It is useful for tests and offline experiments, not for quality.
* A **real multilingual embedding model** (for example `bge-m3` served by a local Ollama, which the
  app supports through the OpenAI-compatible embedding provider) was **not measured**: no such model
  was installed on the development PC. Expect it to help with paraphrases that share no words (the
  `en-pf6` case) and to cost an embedding call per question (local: tens of ms; remote: a network
  round trip). Run the benchmark yourself after configuring it: Diagnostics → *Run retrieval benchmark*
  measures lexical and hybrid on your PC with the built-in packs in a temporary database.
* **Conflicting documents.** Authoritative documentation ranked first in 2 of 4 conflicting queries.
  The outdated notes repeat the question's wording almost verbatim, so lexical relevance outweighs the
  trust factor (authoritative ×1.15, unverified ×0.8). The safety property did hold in **every** case:
  whenever an unverified source is included, the prompt carries a caution to prefer authoritative
  sources, and the fixed policy tells the model to say when references conflict. Raising the trust
  weighting further would hide genuinely relevant user notes, so it was left as is.
* The dataset is small and was labelled by the author of the packs, so it measures the retrieval
  pipeline on content it knows well. Your own imported documents may behave differently. Use the
  Knowledge Base → *Search test* tab to inspect scores and ranking reasons for your own questions.

## Reproducing

```powershell
dotnet build tests/UnitTests
$env:GDIA_EVAL_REPORT = '1'
$env:GDIA_EVAL_REPORT_PATH = "$PWD\retrieval-eval.md"
.\tests\UnitTests\bin\Debug\net10.0-windows\UnitTests.exe -filter "/*/*/RetrievalEvaluationTests/*"
```

Without `GDIA_EVAL_REPORT` the report test is skipped, and the other evaluation tests check the
regression floors on every normal `dotnet test` run.
