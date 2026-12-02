using System.Runtime.CompilerServices;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Audio;

/// <summary>
/// Mock / demo capture mode: produces no audio and completes on cancellation. Used with the scripted
/// mock transcription provider, and whenever no real capture should happen.
/// </summary>
public sealed class IdleAudioStreamSource : IAudioStreamSource
{
    public async IAsyncEnumerable<AudioChunk> ReadAsync(AudioStreamRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        yield break;
    }
}

/// <summary>
/// Routes each capture request to mock (idle) or real WASAPI capture according to the current
/// audio settings, read at the moment the stream starts.
/// </summary>
public sealed class AudioStreamSourceRouter(ISettingsService settings, IdleAudioStreamSource idle, CaptureAudioStreamSource devices)
    : IAudioStreamSource, IAudioDiagnostics
{
    public IAsyncEnumerable<AudioChunk> ReadAsync(AudioStreamRequest request, CancellationToken ct) =>
        settings.Current.Audio.CaptureMode == AudioCaptureMode.WindowsDevices
            ? devices.ReadAsync(request, ct)
            : idle.ReadAsync(request, ct);

    public AudioChannelStatus GetStatus(AudioChannel channel) => devices.GetStatus(channel);
}
