# Mock interview and interview preparation guide

Use **Mock Interview** to practise answering questions from an AI interviewer and get coaching feedback.
Use **Interview Preparation** to build a report for a specific job from your verified profile.

For the design details (prompting, data model, safeguards), see
[Mock interviews and interview preparation](MOCK_INTERVIEWS.md). Profiles are explained in
[Candidate and job profiles](CANDIDATE_AND_JOB_PROFILES.md).

Related: [User guide](USER_GUIDE.md) · [Knowledge Base guide](KNOWLEDGE_BASE_GUIDE.md) ·
[Transcript export guide](TRANSCRIPT_EXPORT_GUIDE.md) · [Language and Pinyin](LANGUAGE_AND_PINYIN_GUIDE.md) ·
[Privacy and security](PRIVACY_AND_SECURITY.md) · [Troubleshooting](TROUBLESHOOTING.md)

> **About the feedback.** Every evaluation is an **AI-assisted practice assessment**: indicative coaching
> feedback from a language model, not a hiring evaluation, and it can be wrong. Accent and pronunciation
> are not scored. The quality of AI questions and feedback has only been checked with mock and scripted
> providers. No real AI provider was tested on the development PC (see
> [AI provider compatibility](AI_PROVIDER_COMPATIBILITY.md)).

---

## Before you start

* **AI provider.** The line at the top of the Mock Interview page shows the interviewer, for example
  `Interviewer: <name> (<model>)`. With no provider configured it says "No AI provider: questions come from
  the offline bank and answers cannot be evaluated."
* **Profiles (optional).** A candidate profile lets the interviewer ask about your **verified** projects.
  A job profile adds the role, engine, networking technology and knowledge collections. Only approved facts
  and verified projects are used. See [Candidate and job profiles](CANDIDATE_AND_JOB_PROFILES.md).
* **Knowledge base (optional).** With **Use the knowledge base** ticked on the page and **Ground mock
  interviews and preparation reports** on in Knowledge & Retrieval settings, questions, outlines and help
  are grounded in retrieved snippets. See the [Knowledge Base guide](KNOWLEDGE_BASE_GUIDE.md).

---

## Setting up a mock interview

### Interview

| Field | Choices | Default |
|---|---|---|
| **Role** | Unity Developer, Senior Unity Developer, Godot C# Developer, Senior Godot Developer, C# Developer, Multiplayer Game Developer, Network Gameplay Engineer, Gameplay Programmer, Game Systems Engineer, Technical Lead, Custom | Unity Developer |
| **Custom role** | Free text (shown when Role is *Custom*; required) | |
| **Level** | Junior, MidLevel, Senior, Lead, Principal | MidLevel |
| **Duration (minutes)** | 15, 30, 45, 60, 90, or type a value | 30 |
| **Candidate profile (verified facts only)** | (none) or one of your profiles | the active profile |
| **Job profile** | (none) or one of your jobs | the active job |
| **Question categories** | C# fundamentals, Unity engine, Godot engine, Gameplay programming, Multiplayer networking, Software architecture, Performance optimization, Debugging, System design, Data structures & algorithms, Testing, Behavioral, Project deep dive, Coding exercise | C# fundamentals, Unity engine, Multiplayer networking |

You need at least one category. The number of main questions is about one per five minutes (minimum 2,
maximum 20). Follow-up questions don't count towards it.

### Mode and language

| Field | Choices |
|---|---|
| **Mode** | **Text**: type your answers. **Voice**: speak your answers (see below). **Coaching**: as Text, with coaching help encouraged; using help marks the answer as assisted |
| **Interview language** | English, Mandarin, Mixed (Mixed alternates: odd-numbered questions in English, even-numbered in Mandarin) |
| **Coaching language** | English, Mandarin, Both (language of help and the per-answer coaching note) |
| **Show Pinyin** | Pinyin under Mandarin text, computed locally, never by the model |
| **Read questions aloud (Windows speech, local)** | Uses the Windows speech synthesizer. Audio never leaves your PC. Mandarin needs a Chinese voice installed in Windows |
| **Use the knowledge base** | Ground questions and feedback in your knowledge collections |

The question is shown in the interview language. The other language appears separately, labelled
**Translation:**.

Click **Start mock interview**.

### Voice answers

Voice mode records your microphone and transcribes it with your configured transcription provider. It
needs:

* the **I consent to recording my microphone for voice answers** box ticked (shown in Voice mode);
* **Transcribe candidate microphone** turned on in Transcription settings;
* no live interview session running.

While recording, no AI model is called: the recording runs in transcription-only mode. Voice answers are
also stored in Session History as a practice session, according to your privacy settings.

1. Click **Record** and speak. The page shows "Recording… press Record again to stop."
2. Click **Record** again. The transcript appears in the answer box.
3. Edit it if needed, then click **Submit answer**. An edited answer counts as typed, and its transcription
   confidence is no longer used.

---

## During the interview

| Button | What it does |
|---|---|
| **Submit answer** | Saves your answer and evaluates it |
| **Record** | Voice mode only: start / stop recording |
| **Read aloud** | Reads the current question with Windows speech |
| **Skip** | Records the question as skipped (not scored) |
| **Next question** | Asks the next question after an evaluation |
| **Finish and get report** | Ends the interview and builds the report. An unanswered current question is recorded as skipped |
| **Cancel** | Stops the current AI request |

Each question shows its number, category and difficulty (`difficulty 3/5`), plus `follow-up`,
`coding exercise (not executed)` and the cited sources when they apply. Coding exercises are answered in
text. **No code is ever executed.**

### Coaching help

The **Coaching help** panel offers **Hint**, **Key concepts**, **Clarify**, **Example**, **Simpler** and
**More detail**. Help is shown in the coaching language. **Using any help marks the answer as assisted.**
The answer then shows `assisted (…)`, and the report counts assisted answers. Help works in every mode;
Coaching mode simply expects you to use it.

---

## How the interview adapts (computed in code)

The model writes the questions and the feedback. The rules that must be reliable are applied in code, not
by the model:

* **Starting difficulty** comes from the level on a 1–5 scale: Junior 1, MidLevel 2, Senior 3, Lead and
  Principal 4.
* **Difficulty changes** after each answer:
  * up one step after an unassisted answer scoring **7.5 or more**;
  * down one step after an answer scoring **4.5 or less**, or after a skipped question;
  * unchanged when the evaluation is low-confidence.

  The requested difficulty always stays within one step of the starting level.
* **Follow-ups:** after a main question whose answer was partial (score above 4.5 and below 7.5) or had
  missing concepts, the next question is a follow-up on the weakest point, in the same category and at the
  same difficulty. There is at most one follow-up per main question.
* **Categories** rotate through your selection. The model is told not to repeat questions already asked.
* **Sources:** only knowledge citations that were actually given to the model are kept with a question.
* **Offline fallback:** if the AI provider fails or returns an unreadable question, a question from the
  small built-in bilingual question bank is used, labelled `offline question bank`.

---

## Evaluation

Each answer is scored from 0 to 10 on six dimensions: **Technical accuracy, Depth, Problem solving,
Structure, Communication, Use of examples**. Each score is shown with its **evidence**, a quote or
paraphrase of what you said. You also see **Strengths**, **To improve**, **Missing concepts**, an
**Outline of a strong answer**, and a coaching note (with Pinyin when enabled) if the coaching language
includes Mandarin.

The code checks the model's output:

* Scores are clamped to 0–10 and rounded to one decimal. A score without evidence is marked "(no evidence
  given — treat as indicative)".
* The answer's overall score is the **average of its dimension scores**.
* **Never scored:** accent, pronunciation, non-native grammar and speech-recognition errors. The
  evaluator is told to judge content only.
* An empty answer is not scored ("No answer was given, so nothing was scored."). If the provider fails or
  its response can't be read, the answer gets no score, and the reason is shown.

### Low confidence

An evaluation is marked **Low confidence** and its scores are indicative when any of these apply:

| Rule | Threshold |
|---|---|
| Short answer | fewer than 12 words. For Mandarin, about 1.5 Chinese characters count as one word, so Mandarin answers are not penalised for length |
| Low transcription confidence (voice) | below 0.6 |
| No scores returned | |
| Missing evidence | more than half of the scores have no evidence |
| The model says so | the model sets its own low-confidence flag |

The note under the score explains which rule applied.

---

## The final report

**Finish and get report** builds the report from the stored answers.

**Computed in code:**

* **Overall score:** the average of the overall scores of all evaluated answers (shown as `x.x/10`).
  Assisted answers are included and counted separately.
* **Scores by dimension:** the average per dimension, with the number of answers.
* **Scores by category:** the average per category and the number of questions.
* **Strengths:** dimensions averaging 7.5 or more. **Weaknesses:** dimensions averaging below 6, plus
  the most frequent missing concepts.
* Questions asked, answered and assisted.
* **Technical vocabulary:** terms from the built-in terminology dictionary found in the questions and
  answers, with Simplified Chinese and locally computed Pinyin.

**Added by the AI provider** (only if at least one question was answered): a short summary, extra
strengths and weaknesses, study recommendations and extra vocabulary. If the provider fails, the computed
report is still saved with the note "Summary unavailable (the AI provider did not return one); the scores
below are computed from the evaluated answers."

The report repeats the disclaimer: *AI-assisted practice assessment. Scores are indicative coaching feedback
from a language model, not a hiring evaluation; they can be wrong. Accent and pronunciation are not scored.*

Below the report, **Questions and feedback** lists every question with your answer and its evaluation.

### Exporting the report

Click **Export report…** under the report. The export dialog opens with the content **Mock interview
report and evaluation**. You can choose the format (TXT, Markdown, JSON, CSV, SRT, DOCX, PDF), the
language of AI content, Pinyin, Mandarin-first order, and whether to include scores, vocabulary and
metadata. AI-written questions and evaluations are labelled as AI output in the file. See the
[Transcript export guide](TRANSCRIPT_EXPORT_GUIDE.md) for all options.

### History and progress

**History & progress** lists your mock interviews with their status and score. You can filter by role and
category, then use **Open report** or **Delete**. Delete asks first and removes the answers and the report.

**Progress** is computed only from **completed** mock interviews. For each dimension it shows the first
and latest average, the change and the number of sessions. With fewer than two completed interviews no
change is shown ("complete at least two to see a trend"). With two or more, the page reminds you that small
changes are within normal variation. An interview finished before any question was answered or skipped is
stored as abandoned and does not count.

---

## Interview Preparation

**Interview Preparation** builds a report for one job from your verified profile.

1. Under **New report**, choose a **Candidate profile** and/or a **Job profile** (at least one is needed),
   a **Report language** (English, Mandarin, Both) and the **Seniority**. Seniority is filled from the job
   if empty.
2. Click **Generate report**. Progress shows each section as it is written.

The hint under the button names the provider that writes the AI sections. That provider receives the job,
the requirements and your approved facts. If no provider is available, it says "AI sections unavailable: …".

| Section | Label shown |
|---|---|
| Your verified background | YOUR VERIFIED FACTS |
| Role summary | LOCAL ANALYSIS |
| Requirements vs. your verified experience | LOCAL ANALYSIS |
| Likely interview questions | AI RECOMMENDATION |
| Talking points from your verified experience | AI RECOMMENDATION |
| Study plan | AI RECOMMENDATION |
| Mandarin technical vocabulary (with Pinyin) | LOCAL ANALYSIS |
| Questions to ask the interviewer | AI RECOMMENDATION |

Each section shows who generated it and when, and has a **Regenerate** button. Talking points use approved
facts only. Requirements you don't cover are named, not invented. The requirements comparison is described
in [Candidate and job profiles](CANDIDATE_AND_JOB_PROFILES.md#comparison).

Reports are saved automatically. Under **Saved reports** you can **Open** or **Delete** them. For the open
report:

* **Copy** copies it to the clipboard as Markdown;
* **Export Markdown** saves a `.md` file. This is a direct Markdown export, not the export dialog. The
  file says that sections marked AI RECOMMENDATION are suggestions, not facts.

Preparation reports are deleted with their candidate profile.

---

## What the offline Mock provider does

The built-in **Mock** provider lets you try the workflow without an API key. Its output is deliberately
generic, and the page says: "offline mock: scores are a length heuristic, use a real provider for real
feedback."

| Feature | Mock provider behaviour |
|---|---|
| Questions | Taken from the small built-in bilingual question bank for the category and difficulty. Follow-ups are one fixed generic question ("go one level deeper: what trade-offs or failure cases…") |
| Scores | **A heuristic based only on answer length**, with the same score for all six dimensions: under 12 words 3.0, under 40 words 5.0, under 90 words 6.5, otherwise 7.5. The evidence says "Mock heuristic based on answer length" |
| Feedback | Fixed strengths and improvements, plus a generic outline (define, explain, example, trade-offs) |
| Coaching help | One fixed bilingual tip, whichever help button you click (it still marks the answer as assisted) |
| Report summary | A fixed text saying the scores came from a length heuristic |
| Preparation AI sections | A placeholder asking you to select a real provider and regenerate |

Because the heuristic gives 7.5 to any long answer, difficulty rises with answer length under the Mock
provider, not with answer quality. Don't read anything into Mock scores.
