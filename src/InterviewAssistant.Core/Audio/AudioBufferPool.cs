using System.Buffers;

namespace InterviewAssistant.Core.Audio;

/// <summary>Source of pooled byte buffers. The tracking implementation lets tests prove every buffer is returned.</summary>
public interface IAudioBufferPool
{
    IMemoryOwner<byte> Rent(int minimumLength);
    /// <summary>Buffers rented and not yet returned.</summary>
    long Outstanding { get; }
}

/// <summary>ArrayPool-backed pool that counts outstanding rentals. Double dispose is a no-op.</summary>
public sealed class AudioBufferPool : IAudioBufferPool
{
    public static readonly AudioBufferPool Shared = new();
    private long _outstanding;

    public long Outstanding => Interlocked.Read(ref _outstanding);

    public IMemoryOwner<byte> Rent(int minimumLength)
    {
        Interlocked.Increment(ref _outstanding);
        return new Owner(this, ArrayPool<byte>.Shared.Rent(Math.Max(1, minimumLength)));
    }

    private sealed class Owner(AudioBufferPool pool, byte[] array) : IMemoryOwner<byte>
    {
        private byte[]? _array = array;

        public Memory<byte> Memory => _array ?? throw new ObjectDisposedException(nameof(Owner));

        public void Dispose()
        {
            var a = Interlocked.Exchange(ref _array, null);
            if (a is null) return;
            ArrayPool<byte>.Shared.Return(a);
            Interlocked.Decrement(ref pool._outstanding);
        }
    }
}

/// <summary>A pooled block of raw native-format bytes handed from the capture callback to the processing thread.</summary>
public sealed class RawAudioBlock(IMemoryOwner<byte> owner, int length, NativeAudioFormat format, TimeSpan capturedAt) : IDisposable
{
    private IMemoryOwner<byte>? _owner = owner;

    public int Length { get; } = length;
    public NativeAudioFormat Format { get; } = format;
    /// <summary>Session-clock time when the callback delivered this block (end of the block).</summary>
    public TimeSpan CapturedAt { get; } = capturedAt;
    /// <summary>WASAPI AUDCLNT_BUFFERFLAGS_SILENT: the data must be treated as silence.</summary>
    public bool DeviceReportedSilent { get; init; }
    public ReadOnlySpan<byte> Span => (_owner ?? throw new ObjectDisposedException(nameof(RawAudioBlock))).Memory.Span[..Length];

    public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Dispose();
}
