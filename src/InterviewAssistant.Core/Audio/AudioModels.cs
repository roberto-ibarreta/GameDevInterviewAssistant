using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Audio;

public enum AudioDeviceFlow { Capture, Render }

/// <summary>An audio endpoint. <see cref="Id"/> is the stable WASAPI endpoint id and is what settings persist.</summary>
public sealed record AudioDeviceInfo(
    string Id,
    string Name,
    AudioDeviceFlow Flow,
    bool IsAvailable,
    string State,
    bool IsDefault,
    bool IsDefaultCommunications,
    string? MixFormat);

/// <summary>Special device selections stored in settings instead of a concrete endpoint id.</summary>
public static class AudioDeviceSelection
{
    /// <summary>Follow the Windows default multimedia/console device, switching when it changes.</summary>
    public const string FollowDefault = "";
    /// <summary>Follow the Windows default communications device (headsets usually).</summary>
    public const string FollowDefaultCommunications = "default:communications";

    public static bool IsFollowDefault(string? id) => string.IsNullOrEmpty(id) || id == FollowDefaultCommunications;
}

public sealed class AudioDevicesChangedEventArgs(string reason) : EventArgs
{
    public string Reason { get; } = reason;
}

public interface IAudioDeviceService
{
    IReadOnlyList<AudioDeviceInfo> GetDevices(AudioDeviceFlow flow);
    /// <summary>True when the OS supports per-process loopback (Windows 10 build 20348+ / Windows 11).</summary>
    bool IsProcessLoopbackSupported { get; }
    /// <summary>Raised on a background thread when devices are added, removed, change state or the default changes.</summary>
    event EventHandler<AudioDevicesChangedEventArgs>? DevicesChanged;
}

public enum AudioCaptureState { Stopped, Starting, Capturing, Silent, Disconnected, Unavailable, Error }

/// <summary>
/// Snapshot of one channel's capture pipeline. Values marked "reported" come from the driver /
/// WASAPI; the rest are measured by the application.
/// </summary>
public sealed record AudioChannelStatus(
    AudioChannel Channel,
    AudioCaptureState State,
    string Source,
    string? NativeFormat,
    string? OutputFormat,
    double CapturedSeconds,
    double SynthesizedSilenceSeconds,
    double QueuedMilliseconds,
    int QueueDepth,
    long DroppedRawBlocks,
    long DroppedChunks,
    long Discontinuities,
    double RmsDbfs,
    double PeakDbfs,
    long ClippedSamples,
    bool VoiceActive,
    double? ReportedDeviceLatencyMs,
    double? MeasuredQueueLatencyMs,
    int Restarts,
    string? LastError)
{
    public static AudioChannelStatus Idle(AudioChannel channel) =>
        new(channel, AudioCaptureState.Stopped, "", null, null, 0, 0, 0, 0, 0, 0, 0, double.NegativeInfinity, double.NegativeInfinity, 0, false, null, null, 0, null);
}

public interface IAudioDiagnostics
{
    AudioChannelStatus GetStatus(AudioChannel channel);
}
