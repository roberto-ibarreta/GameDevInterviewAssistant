using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Sessions;

/// <summary>
/// Settings combinations that would start a session which can never produce a transcript. Checked by the app before
/// starting (the coordinator itself is audio-source agnostic, so it cannot see the capture mode's effect).
/// </summary>
public static class SessionReadiness
{
    /// <summary>
    /// Mock capture produces no audio at all; only the scripted Mock transcriber works with it. A real transcription
    /// provider would sit silently for the whole session.
    /// </summary>
    public static string? CheckCapture(AppSettings settings) =>
        settings.Transcription.Provider != TranscriptionProviderKind.Mock && settings.Audio.CaptureMode == AudioCaptureMode.Mock
            ? $"Audio capture is set to Mock, so nothing would be recorded and {settings.Transcription.Provider.DisplayName()} would receive only silence. " +
              "Choose \"Windows audio devices (WASAPI)\" on the Audio page."
            : null;
}
