# Mock interviews and interview preparation

## Mock interviews

**Mock Interview** page → choose:

* **Role:** Unity Developer, Senior Unity Developer, Godot C# Developer, Senior Godot Developer, C#
  Developer, Multiplayer Game Developer, Network Gameplay Engineer, Gameplay Programmer, Game Systems
  Engineer, Technical Lead, or a custom role.
* **Level:** Junior, Mid-level, Senior, Lead, Principal.
* **Categories:** C# fundamentals, Unity engine, Godot engine, gameplay programming, multiplayer
  networking, software architecture, performance optimization, debugging, system design, data
  structures & algorithms, testing, behavioral, project deep dive, coding exercise.
* **Duration:** 15 / 30 / 45 / 60 / 90 minutes or a custom value (about one main question per five
  minutes; follow-ups don't count).
* **Candidate profile** (only approved facts are used, for example for project deep dives) and **job
  profile** (role context, engine and networking technology, knowledge collections).
* **Mode:**
  * *Text*: type your answers.
  * *Voice*: answers are recorded from your microphone through the existing transcription pipeline in
    transcription-only mode (no AI call while recording). This needs recording consent and *Transcribe
    candidate microphone* in Transcription settings. Voice answers also appear in Session History as a
    practice session, according to your privacy settings.
  * *Coaching*: help buttons are available (hint, key concepts, clarification, example, simpler, more
    detail). **Any help marks the answer as assisted**, and the report counts assisted answers.
* **Interview language:** English, Mandarin, or Mixed (alternating). The question is shown in the
  interview language; the other language is shown separately, labelled as a translation. **Coaching
  language** (English, Mandarin, Both) controls help and feedback notes. **Pinyin** is computed locally
  for every Mandarin line, never by the model.
* **Read questions aloud** uses the local Windows speech synthesizer; audio never leaves the PC. Mandarin
  needs a Chinese voice installed in Windows.

### How the interview adapts

The model writes questions and feedback. Everything that must be reliable is decided in code:

* **Difficulty** starts from the level (Junior 1 … Lead/Principal 4 on a 1–5 scale). It goes up after a
  confident, unassisted score of 7.5 or more, and down after 4.5 or less or a skipped question. It stays
  within one step of the level.
* **Follow-ups:** after a partial answer (score between 4.5 and 7.5) or missing concepts, the next
  question probes the weakest point. There is at most one follow-up per main question.
* **Categories** rotate through your selection, and questions are never repeated.
* **Coding exercises** are answered in text; **no code is executed**.
* With the knowledge base enabled, questions, model-answer outlines and help are grounded in retrieved
  snippets. Only citations that were actually provided are kept with a question.
* Without a working AI provider, questions come from a small built-in bilingual question bank, labelled
  "offline question bank".

### Evaluation

Each answer is scored 0–10 on *technical accuracy, depth, problem solving, structure, communication* and
*use of examples*. Every score must come with **evidence** from your answer; scores without evidence are
flagged. You also get strengths, improvements, missing concepts, an outline of a strong answer and an
optional coaching note (with Pinyin). Safeguards:

* Content only: **accent, pronunciation, non-native grammar and speech-recognition errors are never
  penalized** (fixed policy).
* **Low confidence** is flagged, and the scores are labelled indicative, when the answer is short (under
  about 12 words; Mandarin is counted fairly), the transcription confidence is below 0.6, scores lack
  evidence, or the model says so.
* Every result is labelled an **AI-assisted practice assessment**: coaching feedback that can be wrong,
  not a hiring evaluation.
* With the offline Mock provider, scores are a length heuristic and say so. Use a real provider for real
  feedback.

### Report and progress

**Finish and get report** computes, from the stored answers: overall score, averages per dimension and
per category, strengths and weaknesses (from the scores and missing concepts), questions asked /
answered / assisted, and technical vocabulary (English, Simplified Chinese, Pinyin). The AI provider
adds a short summary, strengths, weaknesses and study recommendations. If it fails, the computed report
is still saved, with a note. Reports are stored and can be reopened from **History & progress**, filtered
by role and category.

**Progress** is computed only from completed mock interviews: the first and latest average per
dimension and the change. With fewer than two completed interviews no trend is shown, and changes are
described as normal variation rather than improvement claims.

## Interview preparation

**Interview Preparation** page → choose a candidate profile, a job profile, the report language (English,
Mandarin, Both) and the seniority → **Generate report**. Sections:

| Section | Kind | Source |
|---|---|---|
| Your verified background | Your verified facts | approved facts and verified projects only |
| Role summary | Local analysis | job profile and reviewed requirements |
| Requirements vs. your verified experience | Local analysis | the comparison described in [CANDIDATE_AND_JOB_PROFILES.md](CANDIDATE_AND_JOB_PROFILES.md) |
| Likely interview questions | AI recommendation | job, requirements, knowledge snippets |
| Talking points from your verified experience | AI recommendation | approved facts only; uncovered requirements are named, not invented |
| Study plan | AI recommendation | comparison and knowledge snippets |
| Mandarin technical vocabulary (with Pinyin) | Local analysis | terminology dictionary matched against the job; Pinyin computed locally |
| Questions to ask the interviewer | AI recommendation | job |

Every section shows its kind, who generated it and when, and can be **regenerated** on its own. Reports
are saved, can be reopened, copied, exported as Markdown and deleted. They are deleted automatically
with their candidate profile.
