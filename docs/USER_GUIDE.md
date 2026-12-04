# User guide

GameDev Interview Assistant helps you prepare for Unity, Godot, C# and multiplayer game-development
interviews. It runs mock interviews, transcribes conversations, shows bilingual coaching suggestions
(English and Mandarin with Pinyin) and helps you review sessions afterwards. This guide covers the main
workflows of version 0.9.0-beta.1. Each topic links to a detailed guide.

> **Responsible use.** Use live assistance only where AI assistance is explicitly permitted. The app does not
> hide itself from screen sharing or proctoring, and it asks for recording consent every time.
> See [Privacy and security](PRIVACY_AND_SECURITY.md).

## 1. First start

The **setup guide** opens on first start. It has 11 steps: welcome, permissions, audio, transcription,
AI provider (with a test), answer language and Pinyin, overlay, prompt profile, candidate profile, job
profile, done. Every step can be skipped. Reopen it from **Dashboard → Setup guide**.

The app starts in **demo mode**: mock audio, mock transcription and a mock AI. You can try everything without
keys; mock answers are marked as such. For real use:

1. **AI Providers:** add Claude, OpenAI, DeepSeek, Ollama (local) or another OpenAI-compatible provider with
   your own API key, then **Test connection**, **Test generation** and **Set as active**. Consumer
   subscriptions (Claude Pro/Max, ChatGPT, Cursor) cannot be used: see
   [AI provider compatibility](AI_PROVIDER_COMPATIBILITY.md).
2. **Transcription:** choose OpenAI Realtime and enter a key, or keep the mock for demos.
3. **Audio:** pick your microphone and the playback device or meeting app. See [Audio setup](AUDIO_SETUP_GUIDE.md).

## 2. A live session

**Interview Session**

1. Tick **Everyone in this conversation has consented to it being recorded and transcribed.** For live
   suggestions, also tick **AI assistance is authorized for this session**. Without it, or with
   **Transcription only (no answers)**, no AI model is called.
2. **Start.** Interviewer and candidate captions appear separately. When the interviewer asks a question, a
   suggestion streams in: short spoken-style sentences in your chosen language(s), Pinyin under Mandarin, key
   concepts, possible follow-ups and (with a knowledge base) sources.
3. Use **Shorter**, **More detail**, **Alternative** or **Clarifying questions** on an answer, or type your
   own question and press **Ask**.
4. **Pause** releases the audio devices. **Stop** ends the session and saves it.

Suggestions are coaching material, not a script. They never invent experience: only facts you approved in
**Candidate Profile** are used as your background.

**Overlay** (`Ctrl+Alt+O`): a floating window with the current suggestion and captions.
- Opacity, background opacity, compact layout, lock, and following streaming answers are set on the
  **Overlay** page.
- **Presentation privacy mode** (`Ctrl+Alt+P`) hides captions and suggestions before you share your screen.
- The overlay *is* visible to full-desktop capture, so share a single application window.

## 3. After the interview

**Session History**

| Task | How |
|---|---|
| Find a session | Search (title, company, role, topic, tag or transcript text), **Filters and sorting**, **Favorites only**, paging |
| Organise | **★ Favorite**, tags, company and role under **Details** |
| Correct the transcript | Edit text, speaker or note; merge, split or remove lines. The original is kept: **Restore original transcript** undoes all corrections, and exports can use either version. |
| Summarise | **Generate / regenerate summary**: a structured summary of topics, questions, your answers, gaps and study topics. Long sessions are summarised in parts. The app names the provider and asks before sending the transcript. You can **Edit** the summary, **Revert to generated** or **Delete summary**. Summaries never assess hiring outcomes. |
| Review suggestions | **Suggestions & sources** tab, with the knowledge sources each one used |
| Export | **Export…** → TXT, Markdown, JSON, CSV, SRT, DOCX or PDF. See [Transcript export](TRANSCRIPT_EXPORT_GUIDE.md). |

Sessions interrupted by a crash have an **Interrupted** badge. Their saved content is kept, and recording is
never resumed automatically.

## Live Coding

Use **Workspace → Live Coding** during a coding exercise. It listens to both sides like an interview session.
When you capture the code or task on screen, it suggests:

- **Say · step by step**: what to say to explain your thinking, in order: clarify, simplest idea, chosen
  approach, how to walk through the code, complexity, then edge cases and tests.
- **Code**: a solution in C#, HLSL, C++, Python or GDScript, with a **Copy code** button. Code comments are in
  English. The app only displays code; it never runs it.

How to use it:

1. Tick the consent box, turn on **AI assistance is authorized** (only when the interviewer allowed it), and
   press **Start**.
2. Click the window with the task or code (editor, browser, shared screen) and press `Ctrl+Alt+K`. The app
   captures only that window.
3. If the code is longer than one screen, scroll and press `Ctrl+Alt+K` again for each page. Pages are sent
   together **3 seconds after the last capture**, or immediately with `Ctrl+Alt+L`. A capture of the same view
   replaces that page instead of adding a duplicate. Up to 10 pages are kept; beyond that the oldest is dropped.
   `Ctrl+Alt+Shift+K` clears the pages, and each page in the strip has a remove button.
4. When the interviewer asks something ("what if the array is sorted?"), the suggestion updates automatically.
   Turn off **Update on interviewer questions** to update only when you capture or press **Suggest now**.

The **Code language** option is **Auto** (follow the code on screen) or a fixed language. The talk track follows
the **What to say** language. You can add a request such as "make it iterative" before pressing **Suggest now**.

Screenshots are sent only to the AI provider named on the page, and are kept in memory only (never saved).
Claude accepts images. An OpenAI-compatible provider needs **Model accepts images** turned on (AI Providers page),
and only when the model supports vision; otherwise the app refuses to send instead of dropping the screenshots.
The talk track and code are stored with the session (Session History) like other suggestions.

## 4. Practice

* **Mock Interview:** an AI interviewer with adaptive difficulty and follow-ups. Answer by text or voice and get
  coaching and an "AI-assisted practice assessment". **Export report** saves the report.
  See [Mock interviews](MOCK_INTERVIEW_GUIDE.md).
* **Interview Preparation:** a report comparing your approved profile with a job profile.

## 5. Your background and knowledge

* **Candidate Profile:** import a resume and approve, correct or reject the extracted facts. Only approved
  facts and verified projects reach prompts.
* **Job Profiles:** paste a job description, extract requirements, compare and use the profile for sessions.
* **Knowledge Base:** 17 built-in packs plus your own notes, documents or project folders. Retrieval runs
  locally. See [Knowledge base guide](KNOWLEDGE_BASE_GUIDE.md).

## 6. Settings and maintenance

| Page | What it controls | Guide |
|---|---|---|
| Language & Dialogue | Answer languages, order, Pinyin format, font sizes | [Language and Pinyin](LANGUAGE_AND_PINYIN_GUIDE.md) |
| Prompt Editor | Coaching style profiles, versions, playground | [Prompt management](PROMPT_MANAGEMENT_GUIDE.md) |
| Privacy | Retention, what is sent where, backup/restore, clean-up, deletion | [Backup and recovery](BACKUP_AND_RECOVERY.md) |
| Diagnostics | Versions, startup time, latency, database check, diagnostic report, log level | [Troubleshooting](TROUBLESHOOTING.md) |
| All settings | Where settings live, portable mode | [Configuration](CONFIGURATION_GUIDE.md) |

## Closing and quitting

Closing the main window (the **X**) does not exit the app: it keeps running in the notification area (tray), and a
running session keeps recording. The first time, a notification says so.

- **Open** the window again: left-click the tray icon, or right-click it and choose **Open**. Starting the app
  again also brings the running copy back.
- **Quit**: right-click the tray icon and choose **Quit**. If a session is recording, you are asked first; the
  transcript and suggestions so far are saved.
- Windows signing out or shutting down closes the app normally.

## Keyboard shortcuts

| Shortcut | Action (global; change on the **Overlay** page) |
|---|---|
| `Ctrl+Alt+O` | Show / hide the overlay |
| `Ctrl+Alt+P` | Presentation privacy mode |
| `Ctrl+Alt+K` | Live Coding: capture the active window as a code page |
| `Ctrl+Alt+L` | Live Coding: send the captured pages now |
| `Ctrl+Alt+Shift+K` | Live Coding: clear the captured pages |

## Getting help

[Troubleshooting](TROUBLESHOOTING.md) · [Installation](INSTALLATION_GUIDE.md) · Diagnostics →
**Prepare diagnostic report** (sanitized, previewed, never uploaded).
