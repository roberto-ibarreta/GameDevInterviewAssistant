# Audio setup guide

GameDev Interview Assistant captures two separate channels and never mixes them:

| Channel | Source | Used for |
|---|---|---|
| **Interviewer** | System audio: an output device (loopback) or one application | Interviewer captions and question detection |
| **Candidate (you)** | Your microphone | Your captions, voice answers in mock interviews |

Capture uses Windows WASAPI in shared mode. Audio is resampled once to the transcription provider's rate.
Raw audio is **never stored**. It goes only to the transcription provider you choose, and only after you
confirm recording consent.

## Quick setup

1. **Audio → Capture mode:** choose Windows audio devices. *Mock audio* is only for the scripted demo.
2. **Candidate — microphone:** pick your microphone. Turn off **Capture and transcribe my microphone** if you
   only need the interviewer.
3. **Interviewer — system audio:** pick the **Output device to capture (loopback)** that your meeting app plays
   to, usually your headphones. Alternatively, choose one application (see below).
4. Use the test buttons. Speak to move the Candidate meter, and play a video to move the Interviewer meter.
   Windows sends no loopback data while nothing is playing, so a silent output shows no level.
5. **Transcription:** choose a provider and enter its key. See the [User guide](USER_GUIDE.md).

## Output device vs. one application

| | Output-device loopback | One application (process loopback) |
|---|---|---|
| Captures | Everything played on that device: the meeting, notifications, videos, music | Only the chosen app's process tree |
| Windows | 10 and 11 | Build 20348+ (Windows 11); checked at runtime, never silently broadened |
| Choose when | You can keep other sounds quiet | Other apps make noise during the interview |
| Caveat | Mute other apps during the interview | A browser means **all tabs and windows** of that browser. If the app is not running, capture waits. |

**Running meeting apps** lists detected apps: Google Chrome, Microsoft Edge, Mozilla Firefox (all tabs),
Microsoft Teams (new and classic) and Zoom Workplace. Any other app can be entered by its executable name.

## Meeting-app compatibility

The app does not integrate with, inject into or modify any meeting app. It only captures audio that Windows
plays, as above. **Compatibility has not been verified with real meeting audio.** Only what is listed as
tested below was actually observed on the development PC (Windows 11 build 26200, Realtek audio).

| Meeting app | Output-device loopback | Per-application capture | What was actually tested |
|---|---|---|---|
| Microsoft Teams (new, `ms-teams`) | Expected to work (generic loopback) | Supported | Process-loopback **activation** succeeded (9 processes). No meeting audio was playing. **Not verified.** |
| Microsoft Teams (classic) | Expected to work | Supported | Not tested |
| Zoom Workplace | Expected to work | Supported | Not installed on the dev PC. **Not tested.** |
| Google Meet in Chrome | Expected to work | Chrome, all tabs | Activation succeeded (40 Chrome processes). No meeting audio. **Not verified.** |
| Google Meet in Edge | Expected to work | Edge, all tabs | Activation succeeded. No meeting audio. **Not verified.** |
| Firefox-based meetings | Expected to work | Firefox, all tabs | Not tested |
| Webex, Slack huddles, Discord, others | Expected to work | By executable name | Not tested |

What was verified on real hardware (opt-in hardware tests):
- endpoint loopback capture of real playback (−24.6 dBFS, no dropped chunks);
- process isolation: a tone from one process was captured at −22 dBFS while a silent sibling process
  captured −99 dBFS;
- microphone capture path. The dev PC's jack microphone delivered digital silence, so microphone *signal*
  quality is unverified.

Please report results from your setup during the beta, including the app, its version, the capture mode,
and whether captions arrived.

## Reliability and recovery

* **Device unplugged or failed:** the channel shows *Disconnected — retrying*. Capture retries every 2 s, or
  immediately when Windows reports a device change, and resumes when the device returns. The Diagnostics
  restart counter increases.
* **Default device changed** (for example headphones plugged in): capture follows the new default device if
  you selected "default".
* **Pause** stops the capture devices; the Windows microphone indicator disappears. **Stop** ends all capture.
* **Transcription connection lost** (OpenAI Realtime): up to 5 reconnection attempts with status shown, then
  a clear failure message. Captions already received are kept.
* **Back-pressure:** audio callbacks never block. When the transcription queue is full, the oldest chunks are
  dropped and counted in Diagnostics.

## Known issues

* **Echo: your playback leaking into the microphone.** On the dev PC (headset on one Realtek combo jack),
  about −33 dB of playback reached the microphone, and Windows echo cancellation was not available for that
  driver. Leaked interviewer audio is then also transcribed on *your* channel. Use headphones with a separate
  USB microphone, or lower the headphone volume.
* The local voice-activity detector is energy-based, so music, typing or fans can register as speech. It
  affects meters and local segmentation only.
* Bluetooth headsets switch to a low-quality "hands-free" profile when their microphone is in use. Prefer a
  separate microphone.
* Exclusive-mode audio (some pro-audio apps) can prevent shared-mode capture of that device.

## Troubleshooting

See [Troubleshooting → Audio](TROUBLESHOOTING.md#audio). **Diagnostics** shows formats, levels, voice
activity, queue depth, dropped chunks, restarts and transcription latency for each channel.
