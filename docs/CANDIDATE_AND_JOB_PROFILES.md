# Candidate profiles and job profiles

## Candidate profiles

You can keep several profiles (for example "Unity gameplay" and "Network engineer"), all based on your
real experience. **Candidate Profile** page: create, duplicate, rename, delete, search, import and
export (JSON), and choose the **active** profile used by live answers, mock interviews and preparation.

A profile has a name, professional title, summary, years of experience and preferred interview
language. The rest of your background is stored as **facts**: skills, programming languages, engines,
networking frameworks, tools, employment, education, certifications, spoken languages, achievements,
areas of expertise and improvement areas. Each fact records:

* its **source**: entered manually, resume (local extraction), resume (AI extraction), project files,
  or migrated from the earlier profile;
* the **source excerpt** it was extracted from;
* its **status**: *Unverified*, *Approved* or *Rejected*;
* an optional **correction** that replaces the extracted value;
* when it was last changed.

**Only approved facts and projects marked verified are used as your experience.** They are mirrored
into the prompt profile whenever you change them. Unverified and rejected facts never reach a prompt as
experience, and the comparison and preparation features report unverified matches separately as "needs
your confirmation".

The earlier single-profile settings (Milestone 1–3) are migrated once into a profile named after you.
You typed that text yourself, so it is imported as approved facts with the source "Migrated from the
earlier profile". You can still edit or reject each one.

### Resume import

*Resume & documents* → **Import resume** (PDF, DOCX, TXT, Markdown).

1. The file goes into the *Candidate Experience* collection, linked to the profile. It is searchable
   only while this profile is active and is deleted with the profile.
2. Text is extracted locally. A scanned PDF without a text layer is reported as not importable (no OCR).
3. **Local extraction** (`ResumeExtractor`) recognizes English and Chinese section headings
   (Experience / 工作经历, Skills / 专业技能, Education / 教育背景, …), employment entries with date
   ranges ("2021 – Present", "2020年3月 - 至今") and their bullet points, known languages / engines /
   frameworks / tools, education, certifications, spoken languages and a stated years-of-experience
   figure. It never guesses missing information.
4. Every extracted fact starts as **Unverified**, with its excerpt, and waits on the *Facts to review*
   tab.

**Optional AI extraction** (*Extract with AI…*) is off until you tick *Allow AI extraction* in Knowledge
& Retrieval settings. Each request then shows a confirmation naming the provider and model that will
receive the text. At most 12,000 characters of that one resume are sent. The model must quote the
evidence for every fact, and a fact whose quote does not appear in the resume is **discarded** (the
count is shown), so the model cannot add experience. AI-extracted facts are also unverified.

### Project experience library

*Projects* tab: name, description, period, genre, engine and version, language, networking framework,
platforms, team size, **your responsibilities**, architecture, challenges, solutions, performance work,
testing, results (only measured numbers), lessons, relevant files and source references.

**Import project folder…** indexes a project folder read-only: README, docs, Markdown, PDF and source
files. Code is never executed, and the default exclusions skip `.git`, `bin`, `obj`, Unity
`Library` / `Temp` / `Logs`, Godot `.godot`, and environment, key, certificate and credential files.
The README's first paragraph pre-fills an empty description. Imported files describe the project, not
what you personally did, so the project stays a **draft** until you fill in your part and tick *I
verified this project*.

## Job profiles

**Job Profiles** page: company, position, seniority, job description, engine and version, networking
technology, responsibilities, interview format, language and duration, company and preparation notes,
the candidate profile to compare with, and the knowledge collections to use for this job.

*Use for live sessions* makes the job active. Its role, seniority and description then feed the live
prompt, and its engine, version, networking technology and collections steer retrieval (for example, a
Unity + Mirror job ranks Mirror documentation up and Godot documentation down).

### Requirements

* Paste the description or **Import from file…** (TXT, MD, PDF, DOCX, HTML).
* **Extract requirements** (local) reads bullet points under requirement-style headings ("Requirements",
  "Nice to have", 任职要求, 加分项, …) and sorts them into *Required technical*, *Preferred technical*,
  *Experience*, *Architecture*, *Multiplayer*, *Communication* and *Leadership*.
* **Extract with AI…** (opt-in, with the same confirmation as above) keeps only requirements whose words
  appear in the posting.
* Review each requirement: edit the text or category, approve, reject or delete; add your own.

### Comparison

The *Comparison* tab matches each non-rejected requirement against your **approved** facts and
**verified** projects. It uses the retrieval tokenizer and the bilingual terminology dictionary, so
"服务器权威" matches "server authority". The result is *strong*, *partial* or *not found*, with the
supporting evidence, plus topics to study and gaps. Matches found only in unverified data are listed as
"needs your confirmation" and never count. This is a keyword comparison: it does not judge suitability,
and it never adds experience.
