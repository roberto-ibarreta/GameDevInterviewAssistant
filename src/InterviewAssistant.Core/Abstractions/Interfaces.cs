using System.Buffers;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Abstractions;

/// <summary>
/// A chunk of pipeline audio: mono, signed 16-bit little-endian PCM at <see cref="SampleRate"/>
/// (chosen by the transcription provider, e.g. 16 kHz for Whisper, 24 kHz for OpenAI Realtime).
/// The buffer is pooled; whoever holds the chunk last must dispose it — including chunks that are
/// dropped, cancelled or never consumed.
/// </summary>
public sealed class AudioChunk : IDisposable
{
    private IMemoryOwner<byte>? _owner;

    public AudioChunk(AudioChannel channel, TimeSpan timestamp, IMemoryOwner<byte> owner, int length, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1000);
        if (length > owner.Memory.Length) throw new ArgumentOutOfRangeException(nameof(length));
        if (length % 2 != 0) throw new ArgumentException("PCM16 length must be even.", nameof(length));
        Channel = channel;
        Timestamp = timestamp;
        _owner = owner;
        Length = length;
        SampleRate = sampleRate;
    }

    public AudioChannel Channel { get; }
    /// <summary>Session-clock time of the first sample in the chunk.</summary>
    public TimeSpan Timestamp { get; }
    public int Length { get; }
    public int SampleRate { get; }
    /// <summary>True when the chunk was synthesized to fill a gap with no device callbacks (silent loopback).</summary>
    public bool IsSynthesizedSilence { get; init; }
    public bool IsDisposed => Volatile.Read(ref _owner) is null;
    public ReadOnlyMemory<byte> Pcm => _owner is { } o ? o.Memory[..Length] : throw new ObjectDisposedException(nameof(AudioChunk));
    public int SampleCount => Length / 2;
    public TimeSpan Duration => TimeSpan.FromSeconds(SampleCount / (double)SampleRate);

    public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Dispose();
}

/// <summary>Monotonic clock shared by every stream of one session so timestamps are comparable.</summary>
public interface ISessionClock
{
    TimeSpan Elapsed { get; }
}

public sealed class SessionClock(TimeProvider time) : ISessionClock
{
    private readonly long _start = time.GetTimestamp();
    public TimeSpan Elapsed => time.GetElapsedTime(_start);
}

/// <param name="SampleRate">Output sample rate required by the consumer (provider-specific).</param>
public sealed record AudioStreamRequest(AudioChannel Channel, int SampleRate, ISessionClock Clock);

/// <summary>
/// Provides the audio for one channel, already converted to mono PCM16 at the requested rate.
/// Capture runs only while the returned sequence is being enumerated; cancelling it stops the device.
/// Implemented by WASAPI capture, the idle/mock source and test fakes.
/// </summary>
public interface IAudioStreamSource
{
    IAsyncEnumerable<AudioChunk> ReadAsync(AudioStreamRequest request, CancellationToken ct);
}

public enum TranscriptionConnectionState { Idle, Connecting, Connected, Reconnecting, Failed, Closed }

/// <summary>Provider health / latency report. Latencies are measured on the session clock.</summary>
public sealed record TranscriptionStatus(
    AudioChannel Channel,
    TranscriptionConnectionState State,
    string Message,
    int ReconnectAttempts = 0,
    double? FirstPartialLatencyMs = null,
    double? FinalLatencyMs = null,
    bool IsError = false);

public interface ITranscriptionProvider
{
    string Name { get; }
    bool SupportsPartialResults { get; }
    bool SupportsVocabularyHints { get; }
    /// <summary>Mono PCM16 sample rate this provider needs (e.g. 16000 Whisper, 24000 OpenAI Realtime).</summary>
    int InputSampleRate { get; }
    /// <summary>True when audio leaves this computer; requires explicit user confirmation per session.</summary>
    bool SendsAudioExternally { get; }

    /// <summary>
    /// Cheap local pre-flight check (no network, no audio): returns a user-facing reason why a session
    /// cannot transcribe — e.g. a missing API key — or null when ready.
    /// </summary>
    Task<string?> CheckReadyAsync(CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>
    /// Transcribes one channel. Implementations must dispose every consumed <see cref="AudioChunk"/>,
    /// honour cancellation, and complete (rather than throw) when the audio stream ends.
    /// </summary>
    IAsyncEnumerable<TranscriptUpdate> TranscribeAsync(
        AudioChannel channel,
        IAsyncEnumerable<AudioChunk> audio,
        TranscriptionOptions options,
        CancellationToken ct);
}

public interface ITranscriptionProviderFactory
{
    bool IsSupported(TranscriptionProviderKind kind);
    ITranscriptionProvider Create(Settings.TranscriptionSettings settings);
}

public sealed record LlmMessage(LlmRole Role, string Content)
{
    /// <summary>
    /// Images sent before the text of a user message (e.g. screenshots). Untrusted content, like transcripts.
    /// Adapters that cannot send images refuse the request (<see cref="LlmErrorKind.Configuration"/>) instead of
    /// silently dropping them.
    /// </summary>
    public IReadOnlyList<LlmImage> Images { get; init; } = [];
}

/// <summary>An encoded image (PNG or JPEG) attached to a message.</summary>
public sealed record LlmImage(byte[] Data, string MediaType)
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
}

public enum LlmRole { User, Assistant }

public sealed record LlmRequest(
    string SystemPrompt,
    IReadOnlyList<LlmMessage> Messages,
    string Model,
    double Temperature,
    int MaxOutputTokens,
    bool Stream);

public abstract record LlmStreamItem;
public sealed record LlmTextDelta(string Text) : LlmStreamItem;
public sealed record LlmUsage(int? InputTokens, int? OutputTokens, decimal? EstimatedCostUsd) : LlmStreamItem;
/// <summary>Emitted once when the provider has accepted the request (HTTP headers / first event), before any text.</summary>
public sealed record LlmResponseStarted : LlmStreamItem;

public sealed record ProviderHealth(bool IsHealthy, string Message, TimeSpan? Latency);

public interface ILlmProvider
{
    string Name { get; }
    LlmProviderKind Kind { get; }

    /// <summary>Streams the model output as text deltas, optionally followed by usage.</summary>
    IAsyncEnumerable<LlmStreamItem> StreamAsync(LlmRequest request, CancellationToken ct);

    Task<ProviderHealth> TestConnectionAsync(CancellationToken ct);

    /// <summary>Model identifiers the account can use, where the provider lists them; empty otherwise.</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
}

public interface ILlmProviderFactory
{
    /// <summary>True when an adapter for this kind exists in the current build.</summary>
    bool IsSupported(LlmProviderKind kind);
    ILlmProvider Create(Settings.ProviderProfile profile);
}

public interface ISecretStore
{
    Task SetAsync(string name, string secret, CancellationToken ct = default);
    Task<string?> GetAsync(string name, CancellationToken ct = default);
    Task<bool> ExistsAsync(string name, CancellationToken ct = default);
    Task DeleteAsync(string name, CancellationToken ct = default);
}

/// <summary>
/// A transcription failure the user must fix (missing / rejected API key, invalid endpoint, provider
/// error). Logged as a one-line warning, not an application error.
/// </summary>
public sealed class TranscriptionFatalException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A session cannot start until the user fixes its configuration. The message is user-facing.</summary>
public sealed class SessionNotReadyException(string message) : InvalidOperationException(message);
