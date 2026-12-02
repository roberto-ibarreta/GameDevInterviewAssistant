using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Audio;

/// <summary>
/// Deterministic per-channel processing: native device bytes → mono float → level / VAD →
/// single stateful resample to the provider rate → pooled PCM16 <see cref="AudioChunk"/>s stamped on
/// the session clock. Gaps with no device data (silent WASAPI loopback delivers no callbacks, or
/// dropped blocks) are filled with synthesized silence so the provider sees a continuous stream and
/// server-side VAD can detect speech end. Not thread-safe: driven by one processing loop.
/// </summary>
public sealed class AudioChannelProcessor
{
    /// <summary>Gaps shorter than this are normal callback jitter and are not filled.</summary>
    public static readonly TimeSpan GapTolerance = TimeSpan.FromMilliseconds(250);
    private const int SilenceBlockFrames = 4800;

    private readonly AudioChannel _channel;
    private readonly int _outputRate;
    private readonly IAudioBufferPool _pool;
    private readonly IVoiceActivityDetector? _vad;
    private readonly Action<AudioChunk> _emit;

    private NativeAudioFormat? _format;
    private StreamResampler? _resampler;
    private float[] _mono = new float[4096];
    private float[] _resampled = new float[4096];
    private TimeSpan? _streamStart;
    private double _inputSeconds;   // native audio consumed (real + synthesized), defines the timeline
    private long _outputSamples;

    public AudioChannelProcessor(AudioChannel channel, int outputRate, IAudioBufferPool pool, IVoiceActivityDetector? vad, Action<AudioChunk> emit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(outputRate, 1000);
        _channel = channel;
        _outputRate = outputRate;
        _pool = pool;
        _vad = vad;
        _emit = emit;
    }

    public NativeAudioFormat? Format => _format;
    public int OutputRate => _outputRate;
    public bool ResamplingActive => _resampler is { IsPassThrough: false };
    public AudioLevel LastLevel { get; private set; } = AudioLevel.Silence;
    public bool VoiceActive => _vad?.IsSpeech ?? false;
    public VadTransition LastTransition { get; private set; }
    public double CapturedSeconds { get; private set; }
    public double SynthesizedSilenceSeconds { get; private set; }
    public long ClippedSamples { get; private set; }
    public long GapsFilled { get; private set; }
    public int FormatChanges { get; private set; }

    /// <summary>Session-clock time the stream has reached (end of the last processed sample).</summary>
    public TimeSpan? StreamPosition => _streamStart is { } s ? s + TimeSpan.FromSeconds(_inputSeconds) : null;

    /// <summary>Processes one native block. <paramref name="capturedAtEnd"/> is the session time when the block arrived.</summary>
    public void Process(ReadOnlySpan<byte> raw, NativeAudioFormat format, TimeSpan capturedAtEnd, bool deviceReportedSilent = false)
    {
        var frames = PcmConverter.FrameCount(raw.Length, format);
        if (frames == 0) return;
        EnsureFormat(format);
        var blockStart = capturedAtEnd - TimeSpan.FromSeconds(frames / (double)format.SampleRate);
        if (_streamStart is null)
        {
            _streamStart = blockStart;
        }
        else if (blockStart - StreamPosition!.Value > GapTolerance)
        {
            AppendSilence(blockStart - StreamPosition!.Value);
            GapsFilled++;
        }

        EnsureCapacity(ref _mono, frames);
        var mono = _mono.AsSpan(0, frames);
        if (deviceReportedSilent) mono.Clear();
        else PcmConverter.ToMonoFloat(raw, format, mono);

        CapturedSeconds += frames / (double)format.SampleRate;
        Consume(mono, format.SampleRate, synthesized: false);
    }

    /// <summary>
    /// Called periodically when no device data arrives. Extends the stream with silence up to
    /// <paramref name="now"/> (minus tolerance) so downstream sees continuous audio.
    /// </summary>
    public void FillSilenceUntil(TimeSpan now)
    {
        if (_streamStart is null || _format is null) return;
        var gap = now - StreamPosition!.Value;
        if (gap <= GapTolerance) return;
        AppendSilence(gap - TimeSpan.FromMilliseconds(50));
    }

    private void AppendSilence(TimeSpan duration)
    {
        var rate = _format!.Value.SampleRate;
        var frames = (int)Math.Min(int.MaxValue, Math.Round(duration.TotalSeconds * rate));
        EnsureCapacity(ref _mono, Math.Min(frames, SilenceBlockFrames));
        while (frames > 0)
        {
            var n = Math.Min(frames, SilenceBlockFrames);
            var block = _mono.AsSpan(0, n);
            block.Clear();
            Consume(block, rate, synthesized: true);
            SynthesizedSilenceSeconds += n / (double)rate;
            frames -= n;
        }
    }

    private void Consume(Span<float> mono, int inputRate, bool synthesized)
    {
        _inputSeconds += mono.Length / (double)inputRate;

        if (!synthesized)
        {
            var level = AudioLevel.Measure(mono);
            LastLevel = level;
            ClippedSamples += level.ClippedSamples;
        }
        else
        {
            LastLevel = AudioLevel.Silence;
        }
        if (_vad is not null)
        {
            var r = _vad.Process(mono, inputRate);
            LastTransition = r.Transition;
        }

        var resampler = _resampler!;
        EnsureCapacity(ref _resampled, resampler.MaxOutput(mono.Length));
        var produced = resampler.Process(mono, _resampled);
        if (produced == 0) return;

        var bytes = produced * 2;
        var owner = _pool.Rent(bytes);
        try
        {
            PcmConverter.ToPcm16(_resampled.AsSpan(0, produced), owner.Memory.Span);
            var timestamp = _streamStart!.Value + TimeSpan.FromSeconds(_outputSamples / (double)_outputRate);
            _outputSamples += produced;
            _emit(new AudioChunk(_channel, timestamp, owner, bytes, _outputRate) { IsSynthesizedSilence = synthesized });
        }
        catch
        {
            owner.Dispose();
            throw;
        }
    }

    private void EnsureFormat(NativeAudioFormat format)
    {
        if (_format == format) return;
        if (!format.IsSupported) throw new NotSupportedException($"Unsupported device format: {format}");
        if (_format is not null) FormatChanges++;
        _format = format;
        // Device switch / format change: new resampler; the session timeline continues.
        _resampler = new StreamResampler(format.SampleRate, _outputRate);
    }

    private static void EnsureCapacity(ref float[] buffer, int length)
    {
        if (buffer.Length < length) buffer = new float[Math.Max(length, buffer.Length * 2)];
    }
}
