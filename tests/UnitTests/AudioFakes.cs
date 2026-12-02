using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace UnitTests;

internal static class Signal
{
    public static float[] Sine(int sampleRate, double seconds, double freq, float amplitude)
    {
        var n = (int)(sampleRate * seconds);
        var s = new float[n];
        for (var i = 0; i < n; i++) s[i] = amplitude * MathF.Sin((float)(2 * Math.PI * freq * i / sampleRate));
        return s;
    }

    /// <summary>Encodes mono float to interleaved bytes in the given format (same signal on every channel).</summary>
    public static byte[] Encode(float[] mono, NativeAudioFormat f)
    {
        var bytes = new byte[mono.Length * f.BlockAlign];
        for (var i = 0; i < mono.Length; i++)
        {
            for (var c = 0; c < f.Channels; c++)
            {
                var span = bytes.AsSpan(i * f.BlockAlign + c * f.BytesPerSample, f.BytesPerSample);
                var v = mono[i];
                if (f.Encoding == SampleEncoding.IeeeFloat) BinaryPrimitives.WriteSingleLittleEndian(span, v);
                else if (f.BitsPerSample == 16) BinaryPrimitives.WriteInt16LittleEndian(span, (short)Math.Round(v * 32767));
                else if (f.BitsPerSample == 24)
                {
                    var iv = (int)Math.Round(v * 8388607);
                    span[0] = (byte)iv; span[1] = (byte)(iv >> 8); span[2] = (byte)(iv >> 16);
                }
                else if (f.BitsPerSample == 32) BinaryPrimitives.WriteInt32LittleEndian(span, (int)Math.Round(v * 2147483647.0));
                else span[0] = (byte)Math.Round(v * 127 + 128);
            }
        }
        return bytes;
    }

    public static float[] Decode(IEnumerable<AudioChunk> chunks)
    {
        var all = new List<float>();
        foreach (var c in chunks)
        {
            var f = new float[c.SampleCount];
            PcmConverter.Pcm16ToFloat(c.Pcm.Span, f);
            all.AddRange(f);
        }
        return [.. all];
    }

    /// <summary>Dominant frequency estimate from zero crossings (ignores edges).</summary>
    public static double ZeroCrossingFrequency(float[] s, int sampleRate)
    {
        var start = s.Length / 10;
        var end = s.Length - s.Length / 10;
        var crossings = 0;
        for (var i = start + 1; i < end; i++) if ((s[i - 1] < 0) != (s[i] < 0)) crossings++;
        return crossings / 2.0 / ((end - start) / (double)sampleRate);
    }

    public static double Rms(ReadOnlySpan<float> s)
    {
        double sum = 0;
        foreach (var v in s) sum += v * (double)v;
        return Math.Sqrt(sum / Math.Max(1, s.Length));
    }
}

internal sealed class FakeCaptureDevice(string name, NativeAudioFormat format, bool followsDefault = false) : ICaptureDevice
{
    public string Name { get; } = name;
    public NativeAudioFormat Format { get; } = format;
    public double? ReportedLatencyMs => 10;
    public bool FollowsDefault { get; } = followsDefault;
    public bool Started { get; private set; }
    public bool StoppedCalled { get; private set; }
    public bool Disposed { get; private set; }
    public event CaptureDataHandler? DataAvailable;
    public event Action<Exception?>? Stopped;

    public void Start() => Started = true;
    public void Stop() => StoppedCalled = true;
    public void Dispose() => Disposed = true;

    public void Push(byte[] data, bool silent = false) => DataAvailable?.Invoke(data, silent);
    public void Disconnect() => Stopped?.Invoke(new IOException("Device invalidated (simulated unplug)"));
}

internal sealed class FakeCaptureDeviceFactory : ICaptureDeviceFactory
{
    private readonly Func<AudioChannel, int, ICaptureDevice> _open;
    private readonly ConcurrentDictionary<AudioChannel, int> _opens = new();
    public ConcurrentQueue<FakeCaptureDevice> Opened { get; } = new();

    public FakeCaptureDeviceFactory(Func<AudioChannel, int, ICaptureDevice>? open = null)
    {
        _open = open ?? ((ch, _) => new FakeCaptureDevice($"Fake {ch}", new NativeAudioFormat(48000, 2, 32, SampleEncoding.IeeeFloat)));
    }

    public event EventHandler? DevicesChanged;

    public int OpenCount(AudioChannel ch) => _opens.GetValueOrDefault(ch);

    public ICaptureDevice Open(AudioChannel channel, AudioSettings settings)
    {
        var n = _opens.AddOrUpdate(channel, 1, (_, v) => v + 1);
        var d = _open(channel, n);
        if (d is FakeCaptureDevice f) Opened.Enqueue(f);
        return d;
    }

    public void RaiseDevicesChanged() => DevicesChanged?.Invoke(this, EventArgs.Empty);

    public FakeCaptureDevice Latest(AudioChannel ch) =>
        Opened.Last(d => d.Name.Contains(ch.ToString(), StringComparison.Ordinal));
}

/// <summary>Audio source that tracks how many captures are active (to prove devices stop).</summary>
internal sealed class CountingAudioSource : IAudioStreamSource
{
    private int _active;
    public int Active => Volatile.Read(ref _active);
    public int Starts;
    public IAudioBufferPool Pool { get; } = new AudioBufferPool();

    public async IAsyncEnumerable<AudioChunk> ReadAsync(AudioStreamRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        Interlocked.Increment(ref _active);
        Interlocked.Increment(ref Starts);
        try
        {
            var n = 0;
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(20, ct); } catch (OperationCanceledException) { yield break; }
                var owner = Pool.Rent(640);
                yield return new AudioChunk(request.Channel, request.Clock.Elapsed, owner, 640, request.SampleRate);
                n++;
            }
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }
}

internal static class AsyncTestExtensions
{
    public static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) return false;
            await Task.Delay(10);
        }
        return true;
    }
}
