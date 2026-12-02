# Troubleshooting

Start with **Diagnostics**. It shows versions, startup time, audio and transcription status, provider
health and latency. **Prepare diagnostic report** creates a sanitized report (no keys, prompts, transcripts or
profile text) that you can review and save to attach to a bug report. Nothing is uploaded.

Logs are in `%LOCALAPPDATA%\GameDevInterviewAssistant\logs\`, or `Data\logs\` in portable mode. Set the log
level on **Diagnostics**.

## Installing and starting

| Symptom | Cause / fix |
|---|---|
| "Windows protected your PC" | The beta is unsigned. Verify the SHA-256 checksum, then **More info → Run anyway**. See [Installation](INSTALLATION_GUIDE.md#windows-smartscreen-and-antivirus). |
| First start is slow (3–5 s) | Antivirus scans the new files on first start. Later starts took about 1.2 s on the build PC. |
| The window is gone but the app still runs / "already running" | Closing the window hides it to the tray. Left-click the tray icon (or right-click → **Open**); starting the app again also brings it back. To exit, right-click the tray icon → **Quit**. |
| "could not start … Your data was not deleted" | Usually a failed database upgrade or a locked or damaged file. The message names the pre-upgrade copy (`sessions.pre-v5-….bak`). Check the log. You can restore a backup (see [Backup and recovery](BACKUP_AND_RECOVERY.md)). Do not delete the data folder. |
| "Database schema version N is newer than this application supports" | The data was used by a newer version. Install that version again, or restore a backup made with this one. |
| A message about interrupted sessions | The app closed unexpectedly during a session. Saved lines and completed suggestions were kept, and recording was **not** resumed. Review them in **Session History** (Interrupted badge). |

## Audio

| Symptom | Fix |
|---|---|
| No interviewer captions | **Audio → Capture mode** must be Windows audio devices, not Mock. The loopback device must be the one your meeting plays to. Play something and watch the Interviewer meter. |
| Interviewer meter flat while a video plays | Wrong output device, or the app/tab is playing to another device. With per-application capture, check that the app is running; for browsers, all tabs are included. |
| My own voice appears as "Interviewer" | You chose output-device loopback and your voice is being played back (for example a "listen to this device" setting). Turn that off. |
| Interviewer speech appears as "You" | Playback leaks into the microphone (echo). Use headphones with a separate mic, or lower the volume. See [Audio setup → Known issues](AUDIO_SETUP_GUIDE.md#known-issues). |
| "Disconnected — retrying" | The device was removed or failed. Capture resumes automatically when it returns. |
| Microphone silent | Windows privacy settings: *Settings → Privacy & security → Microphone* must allow desktop apps. Check the device is not muted and not in exclusive use. |

## Transcription and AI answers

| Symptom | Fix |
|---|---|
| Captions but no suggestions | Live answers need **recording consent** and **AI assistance is authorized**, and **Transcription-only** must be off. A provider must be active (**AI Providers**). Only questions from the interviewer produce answers. |
| "Authentication failed" / 401 | Wrong or revoked key. Paste it again and use **Test connection**. Keys are never shown in logs. |
| "Insufficient balance" / quota | Top up your provider account. The app has no built-in prices; cost estimates use the prices you enter. |
| "… retrying in X s" | A temporary network, server or timeout error before any text arrived. The app retries once on the same provider, then tries the fallback provider if one is set. It never mixes text from two attempts. |
| Answer stops mid-way with an error | A failure after text arrived is not retried, to avoid splicing two answers. Use **Alternative** or ask again. |
| Slow answers | Check **Diagnostics** latency (first token, first sentence). Lower the context budget or answer length, or keep Claude's effort at *low*. Run **Diagnostics → Run benchmark** (costs tokens). |
| Mock answers ("MOCK RESPONSE") | The active provider is the offline mock. Configure a real provider. |
| Real provider never tested? | See [AI provider compatibility](AI_PROVIDER_COMPATIBILITY.md#real-provider-verification-status). Beta testers' reports are welcome. |

## Language and Pinyin

| Symptom | Fix |
|---|---|
| Pinyin shows "(?)" | The reading is ambiguous (for example 行 háng/xíng). Hover for the alternatives. |
| Wrong tone for 一 / 不 or a neutral tone | Known limitation of the Pinyin dictionary. See [Language and Pinyin](LANGUAGE_AND_PINYIN_GUIDE.md). |
| Chinese shows as boxes | Install a Chinese font (Windows "Chinese (Simplified) supplemental fonts" optional feature). |

## Overlay

| Symptom | Fix |
|---|---|
| Overlay is off-screen | **Overlay → Reset position**, or **Restore defaults**. It also moves back automatically when a monitor is removed. |
| Can't move or resize it | It is locked: click the lock icon on the overlay, or turn off **Lock position and size**. |
| Overlay visible in screen sharing | Expected: the app does not hide itself from capture. Turn on presentation privacy mode (`Ctrl+Alt+P`) or hide the overlay (`Ctrl+Alt+O`), and share a single window. |
| Hotkeys show "Not registered" | Another app uses the same combination. Choose another one on **Overlay**. |
| Answer scrolls away while streaming | **Follow streaming answers** is on. Scroll up to pause it, or turn it off. |

## Export

| Symptom | Fix |
|---|---|
| PDF: "No installed font that can embed Simplified Chinese was found …" | Install a Simplified Chinese font (Microsoft YaHei, DengXian, SimHei, SimSun or Noto Sans SC; Windows *Optional features → Chinese (Simplified) Supplemental Fonts*), or export DOCX, Markdown or TXT. |
| "… already exists" | Choose another name, or confirm replacing it in the Save dialog. The app never overwrites silently. |
| "is open in another program" | Close the file in Word or your PDF viewer and export again. |
| "Windows denied access" | Choose a folder you can write to, such as Documents. Controlled Folder Access may block unknown apps. |
| "not enough free disk space" | Free space and retry. A partial file is never left behind. |

More in [Transcript export](TRANSCRIPT_EXPORT_GUIDE.md).

## Backup and restore

| Symptom | Fix |
|---|---|
| "Wrong password, or the backup was modified." | Encrypted backups cannot be opened without the exact password, and it cannot be recovered. |
| "… is damaged (checksum mismatch)", "The backup archive is damaged.", "The backup is truncated." | The file was changed or cut short (for example an incomplete copy). Use another backup. |
| "… made by a newer version …" | Update the app first. |
| After restoring, keys are missing | Expected: keys are never in backups. Enter them again. |

## For developers

* Build from an **upper-case** drive path (`D:\…`). WPF's markup compiler breaks if the casing changes
  between builds (`BG1002`); a second build, or deleting `src/InterviewAssistant.App/obj`, fixes it.
* If the app is running, its `bin` folder is locked. Build with `-p:BaseOutputPath=<other folder>\`.
* Stop MSBuild worker nodes after scripted builds (`-nodeReuse:false` or `dotnet build-server shutdown`).
