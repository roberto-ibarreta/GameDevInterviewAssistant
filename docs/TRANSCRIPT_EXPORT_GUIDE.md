# Transcript export guide

You can export a recorded session, or a mock interview report, to a file: plain text, Markdown, JSON, CSV,
SubRip subtitles, Word or PDF. All formats are built from the same document, so they hold the same
content. Spoken dialogue and AI output are always kept apart and labelled.

Related: [User guide](USER_GUIDE.md) · [Mock interview guide](MOCK_INTERVIEW_GUIDE.md) ·
[Language and Pinyin](LANGUAGE_AND_PINYIN_GUIDE.md) · [Privacy and security](PRIVACY_AND_SECURITY.md) ·
[Troubleshooting](TROUBLESHOOTING.md)

---

## Where to export from

| Source | How |
|---|---|
| A recorded session | **Session History** → select the session → **Export…** |
| A mock interview | **Mock Interview** → finish the interview (or open one from **History & progress**) → **Export report…** under the report |

Both open the same **Export** dialog, titled `Export — <session title>`. Interview Preparation reports
use their own **Export Markdown** button instead (see the
[Mock interview guide](MOCK_INTERVIEW_GUIDE.md#interview-preparation)).

---

## The export dialog

The left side holds the options. The right side shows a **live preview** that updates as you change
them. Click **Export…** to choose where to save.

### Format

| Format (as listed) | Extension |
|---|---|
| Plain text (.txt) | `.txt` |
| Markdown (.md) | `.md` |
| JSON (.json) | `.json` |
| CSV (spreadsheet) (.csv) | `.csv` |
| SubRip subtitles (.srt) | `.srt` |
| Word document (.docx) | `.docx` (default) |
| PDF (.pdf) | `.pdf` |

### Content

For a **recorded session**:

| Option | What is exported |
|---|---|
| **Complete session report** (default) | AI summary (if one exists), the transcript, AI coaching suggestions with their sources, and technical concepts |
| **Complete conversation (dialogue + AI suggestions)** | The dialogue in time order, with each AI suggestion placed after the line it followed, labelled as AI. Also includes technical concepts |
| **Original conversation only** | Spoken dialogue only (both speakers) |
| **Interviewer questions only** | Only the interviewer's lines |
| **Candidate answers only** | Only the candidate's lines ("Candidate answers (as spoken)") |
| **AI coaching suggestions** | Only the AI suggestions, each labelled with its question |
| **Technical questions and answers** | Technical, architecture, comparison and debugging questions with the AI suggestion for each, plus technical concepts |
| **Interview summary** | The AI summary only, or a note that none has been generated |

Only suggestions that finished normally are exported. Cancelled or failed generations are left out. If the
summary was edited, the edited text is exported, marked "Edited by the user:".

For a **mock interview** there is one option: **Mock interview report and evaluation**. It contains the
practice-assessment notice, the report (summary, scores, strengths, weaknesses, follow-up recommendations,
vocabulary) and every question with your answer and its feedback.

### Language of AI content

**English and Mandarin**, **English**, **Mandarin**, or **Original language**.

The dialog explains: *Spoken lines are exported in the language they were spoken; only AI-generated content
(suggestions, summaries, evaluations) is available in English and Mandarin.* The app does not
machine-translate what people said. **Original language** keeps AI content in every language the AI wrote,
which currently gives the same result as **English and Mandarin**.

When both languages are included, AI text is aligned sentence by sentence if the English and Mandarin
versions have the same number of sentences. Otherwise the two versions are exported as separate blocks.

The default comes from your answer-language setting.

### Pronunciation (Pinyin)

**Pinyin with tone marks**, **Pinyin with tone numbers**, **Pinyin without tones**, or **No Pinyin**.
Pinyin is computed locally and added under any Mandarin text, including spoken Mandarin lines. The default
follows your Language settings: your Pinyin format if Pinyin display is on, otherwise **No Pinyin**. See
[Language and Pinyin](LANGUAGE_AND_PINYIN_GUIDE.md).

### Formatting options

| Checkbox | Default | Effect |
|---|---|---|
| **Mandarin before English** | from your display-order setting | Order of the two languages in AI blocks |
| **Timestamps** | on | Time from the session start (`mm:ss`, or `h:mm:ss` after the first hour) before each spoken line. Mock answers have no timestamps |
| **Speaker labels** | on | `Interviewer:` / `Candidate:` before spoken lines |
| **Technical concepts / vocabulary** | on | Sessions: a "Technical concepts mentioned" table (English, Mandarin, Pinyin) for the complete report, complete conversation and technical Q&A. Mock: the vocabulary table |
| **Knowledge source references** | on | Sessions: a "Knowledge sources" list (`K1 Title — Collection, location`) after each AI suggestion. Sources exist only if *Store which sources each suggestion used* was on |
| **Session metadata** | on | Title, date, start, end, duration, session type, candidate and job profile, company, position, AI provider, tags and transcript state. Mock: title, date, role, level, mode, interviewer model, profiles. When off, only the title is kept |
| **Evaluation scores** | on | Mock only: overall, per-dimension and per-category scores, and per-answer scores with evidence. When off, mock feedback is still exported without scores |
| **Table of contents (Markdown, Word, PDF, text)** | off | A list of sections. JSON, CSV and SRT have no table of contents |
| **Your notes on transcript lines** | on | Sessions only: your notes on lines, shown as "Note: …" |
| **Use corrected transcript (off = exactly as transcribed)** | on | Sessions only, see below |

### Corrected or original transcript

If you corrected the transcript in Session History, **Use corrected transcript** decides which version is
exported.

| | Corrected (on) | Original (off) |
|---|---|---|
| Text and speaker | Your corrected text and speaker | Exactly what the transcription provider produced |
| Corrected lines | Marked "(corrected by user)" (TXT), "*(corrected)*" (Markdown), "(corrected)" (Word, PDF), `corrected` column / field (CSV, JSON) | Not marked |
| Lines you removed | Left out | Included (they were transcribed) |
| Lines you added | Included | Left out |
| Notes on lines | Included if **Your notes on transcript lines** is on | Not included |
| Metadata "Transcript" | "user-corrected (corrected lines are marked)" if any line was edited | "as transcribed" |

### Live preview

The preview shows the text of the export as it will be written. For Markdown, CSV and SRT it shows that
exact format. For TXT, JSON, Word and PDF it shows the plain-text rendering, because Word and PDF add
formatting on top. Long previews are cut at 20,000 characters with "… (preview truncated)". The file
itself is not truncated.

---

## Saving

1. Click **Export…**. A Windows Save dialog opens with a suggested name.
2. Choose a folder and name and click **Save**.
3. When the export finishes, the dialog shows `Saved <name> (<size> KB) in <time> ms.` and an **Open folder**
   button. While an export runs, **Cancel export** stops it, and "Export cancelled; no file was written."
   is shown.

### Default file name

The name is built by `ExportBuilder.DefaultFileName`: the session's start date (local time,
`yyyy-MM-dd`), an underscore, then up to the first 8 words of the title joined with underscores, then the
extension. Spaces, `·`, `—`, `-`, `.`, `,` and characters that Windows doesn't allow in file names separate
words. The title part is limited to 80 characters, and is `Session` if nothing is left.

Example: a session titled "Unity Multiplayer Interview" on 2 December 2026 →
`2026-12-02_Unity_Multiplayer_Interview.docx`.

If the name you type has no extension or a different one, the format's extension is appended.

### Existing files

Existing files are **never overwritten silently**.

* The Save dialog asks before you pick an existing file. The app overwrites a file only after you confirm
  replacing it there.
* The export service itself refuses to replace an existing file unless it was told the user confirmed it.
  In that case the message is `"<name>" already exists. Choose another name or confirm replacing it.`

### Safe writing

The file is first written to a temporary file in the destination folder, named
`.<file name>.<random id>.partial`. Only when it has been written completely is it moved into place. If
the export fails or is cancelled, the temporary file is deleted. You never get a half-written document, and
an existing file you chose to replace stays intact until the new one is complete.

### Error messages

| Message | Cause |
|---|---|
| `Choose where to save the export.` | No path was given |
| `The file name is not valid.` | Invalid characters, or a name made only of dots and spaces |
| `That file name is reserved by Windows.` | `CON`, `PRN`, `AUX`, `NUL`, or `COM` / `LPT` followed by a digit, as the name before the extension (for example `CON.txt`) |
| `Exports cannot be written to device paths.` | A `\\.\…` or `\\?\…` path |
| `The destination folder does not exist.` | The folder was removed or renamed |
| `Windows denied access to "<folder>". Choose a folder you can write to (for example Documents).` | No write permission |
| `There is not enough free disk space for the export.` | Disk full |
| `"<name>" is open in another program. Close it and try again.` | The file is locked, for example open in Word or Excel |
| `The export could not be written: …` / `The export failed: …` | Any other error, with the system's message |
| PDF font messages | See [PDF](#pdf) below |

---

## How AI content is kept separate from spoken dialogue

* Spoken lines are only what was transcribed (or your correction of it), with the speaker label. AI text
  is never presented as something anyone said.
* Every AI block carries a label:
  * TXT: `[AI suggestion] AI suggestion for: <question>`
  * Markdown: a quote block starting `**AI suggestion** — …`
  * Word: a shaded block with a coloured left border
  * PDF: a coloured label and a vertical bar
  * JSON and CSV: a type or kind field

  The labels are *AI suggestion*, *AI summary* and *AI-assisted evaluation*, plus *Your note* and *Source*
  for notes and knowledge sources.
* Mock interview questions are labelled "(interviewer question, AI-written)". Evaluations are labelled
  "AI-assisted", and the report starts with the practice-assessment notice: *AI-assisted practice
  assessment … not a hiring evaluation; they can be wrong. Accent and pronunciation are not scored.*
* Session summaries start with "Generated by <provider> <model> … Summaries describe the conversation; they
  do not judge hiring outcomes."
* **AI disclaimer.** TXT, Markdown, JSON (`notice` field), Word and PDF exports include: *"Sections marked AI
  are generated by a language model. They are suggestions, not statements anyone made in the interview."*
  CSV and SRT have no header for it. SRT never contains AI text, and CSV marks every row with its kind.

---

## Format notes

| Format | Encoding | Notes |
|---|---|---|
| TXT | UTF-8 with BOM | Sections as `== Heading ==`. Pinyin on an indented line under the Mandarin line |
| Markdown | UTF-8 (no BOM) | Metadata as a table. Pinyin in `<sub>` under the Mandarin line. Table of contents as links. `|` in table cells is escaped |
| JSON | UTF-8 | Indented. Chinese and tone marks are written as-is (not `\u` escaped) |
| CSV | UTF-8 with BOM, CRLF | So Excel shows Chinese correctly |
| SRT | UTF-8 with BOM, CRLF | Spoken dialogue only |
| DOCX | | A4. See below |
| PDF | | A4. See below |

### SRT

Contains **spoken dialogue only**. AI suggestions, summaries and evaluations are never turned into
subtitles. Each cue is a spoken line with `Speaker: text` (or just the text when **Speaker labels** is off)
and Pinyin on a second line when enabled. A line without an end time is shown for 2 seconds. Mock
interview answers have no timing, so every cue in an SRT export of a mock report starts at `00:00:00,000`.
SRT is meant for recorded sessions.

### CSV

One row per spoken line, AI sentence, list item or table row. Columns:

`section, kind, speaker, start, end, language, text, mandarin, pinyin, english, corrected, note`

`kind` is `spoken`, `AI suggestion`, `AI summary`, `AI-assisted evaluation`, `Your note`, `Source`, `text`,
`item` or `table`. Fields are quoted per RFC 4180. **Formula-injection guard:** a value starting with `=`,
`+`, `-`, `@`, a tab or a carriage return gets a leading apostrophe (`'`), so a spreadsheet never runs
transcribed or generated text as a formula.

### JSON

```json
{
  "format": "gdia-export",
  "version": 1,
  "title": "...",
  "exportedUtc": "...",
  "notice": "Sections marked AI are generated by a language model. ...",
  "metadata": { "Title": "...", "Date": "..." },
  "sections": [
    {
      "key": "transcript",
      "heading": "Transcript",
      "blocks": [
        { "type": "spoken", "speaker": "Interviewer", "startMs": 0, "endMs": 4200,
          "language": "...", "text": "...", "pinyin": "...", "corrected": false }
      ]
    }
  ]
}
```

Every block has a `type` tag:

| `type` | Content |
|---|---|
| `spoken` | `speaker`, `startMs`, `endMs`, `language`, `text`, `pinyin`, `corrected`, `note` |
| `ai-suggestion`, `ai-summary`, `ai-evaluation` | Bilingual blocks: `label` and `lines` (`english`, `mandarin`, `pinyin`). Paragraphs: `text`. Lists: `title`, `items`. Tables: `headers`, `rows` |
| `user-note`, `knowledge-sources`, `metadata`, `notice` | As above, by block shape |

Section `key` values include `summary`, `transcript`, `conversation`, `suggestions`, `concepts`,
`evaluation`, `notice` and `turns`. Empty (null) fields are left out.

### DOCX (Word)

* Paragraph styles: **Title**, **heading 1**, **heading 2**, **Pinyin**, **List item** and **AI block**. You
  can restyle the document in Word.
* Fonts: Calibri for Latin text and Microsoft YaHei for Chinese. Fonts are **not embedded**: Word uses the
  fonts installed on the PC that opens the file.
* AI blocks are **shaded** with a coloured left border and start with their label, for example
  `AI suggestion — AI suggestion for: …`.
* Speaker labels are bold and coloured. Corrected lines show "(corrected)".
* **Table of contents:** a Word TOC field (heading levels 1–2), and the document asks Word to update fields
  when it is opened, so Word may ask to update it. Until it is updated it shows "Right-click and choose
  Update Field to build the table of contents."

### PDF

* The PDF uses one installed Windows font that covers Latin, Simplified Chinese and tone-marked Pinyin.
  The first match is used, in this order: **Microsoft YaHei, DengXian, SimHei, SimSun, Noto Sans SC**. Only
  a **subset** of the font (the characters used) is embedded.
* **Fonts whose license restricts embedding are skipped**, and the next candidate is tried.
* If none of these fonts is usable, the export is **refused** rather than producing a PDF with missing
  characters:
  * with Chinese text: "No installed font that can embed Simplified Chinese was found (looked for Microsoft
    YaHei, DengXian, SimHei, SimSun, Noto Sans SC). Export as DOCX, Markdown or TXT instead."
  * otherwise: "No usable font was found for PDF export."

  A PDF export therefore needs one of these fonts even for an English-only document.
* Chinese text wraps between characters, and Latin text wraps between words. Very long words or URLs are
  split.
* The table of contents is a plain numbered list of sections, without page numbers or links.

---

## Measured export times

The following is **one measurement on one PC**: the development PC (Intel i7-10700F, Debug build),
exporting a 2,400-line transcript. Times on other PCs and in Release builds will differ.

| Format | Time | File size |
|---|---|---|
| TXT | 31 ms | 418 KB |
| Markdown | 19 ms | 418 KB |
| JSON | 41 ms | 914 KB |
| CSV | 19 ms | 441 KB |
| SRT | 19 ms | 438 KB |
| DOCX | 298 ms | 47 KB |
| PDF | 493 ms | 367 KB |

The export dialog shows the time and size of each export you make.
