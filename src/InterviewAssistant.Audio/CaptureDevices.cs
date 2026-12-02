using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Audio;

/// <summary>Delivered on the device's callback thread. Must not block.</summary>
public delegate void CaptureDataHandler(ReadOnlySpan<byte> data, bool silentFlag);

/// <summary>An opened capture device (real WASAPI or fake). Started once, stopped once.</summary>
public interface ICaptureDevice : IDisposable
{
    string Name { get; }
    NativeAudioFormat Format { get; }
    /// <summary>Latency reported by WASAPI, if available (not measured by this app).</summary>
    double? ReportedLatencyMs { get; }
    /// <summary>True when this device follows the Windows default and should restart when it changes.</summary>
    bool FollowsDefault { get; }
    event CaptureDataHandler? DataAvailable;
    /// <summary>Raised when capture stops; non-null exception means the device failed or was disconnected.</summary>
    event Action<Exception?>? Stopped;
    void Start();
    void Stop();
}

public sealed class AudioDeviceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Opens the device appropriate for a channel and the current audio settings.</summary>
public interface ICaptureDeviceFactory
{
    /// <summary>Throws <see cref="AudioDeviceUnavailableException"/> when the device cannot be opened right now.</summary>
    ICaptureDevice Open(AudioChannel channel, AudioSettings settings);
    /// <summary>Raised when devices change, so waiting sessions can retry sooner than their backoff.</summary>
    event EventHandler? DevicesChanged;
}
