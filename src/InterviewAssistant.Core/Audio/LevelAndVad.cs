namespace InterviewAssistant.Core.Audio;

/// <summary>RMS / peak level in dBFS with clipping detection, over a block of mono float samples.</summary>
public readonly record struct AudioLevel(double RmsDbfs, double PeakDbfs, int ClippedSamples)
{
    public const double Floor = -100;
    public static readonly AudioLevel Silence = new(Floor, Floor, 0);

    public static AudioLevel Measure(ReadOnlySpan<float> samples, float clipThreshold = 0.999f)
    {
        if (samples.IsEmpty) return Silence;
        double sumSquares = 0;
        float peak = 0;
        var clipped = 0;
        foreach (var s in samples)
        {
            var a = MathF.Abs(s);
            sumSquares += s * (double)s;
            if (a > peak) peak = a;
            if (a >= clipThreshold) clipped++;
        }
        var rms = Math.Sqrt(sumSquares / samples.Length);
        return new AudioLevel(ToDb(rms), ToDb(peak), clipped);
    }

    public static double ToDb(double amplitude) => amplitude <= 1e-5 ? Floor : Math.Max(Floor, 20 * Math.Log10(amplitude));
}

public enum VadTransition { None, SpeechStarted, SpeechEnded }

public readonly record struct VadResult(bool IsSpeech, VadTransition Transition, double LevelDbfs, double NoiseFloorDbfs);

public sealed record VadOptions
{
    /// <summary>How far (dB) above the adaptive noise floor a frame must be to count as speech. Lower = more sensitive.</summary>
    public double SensitivityDb { get; init; } = 10;
    /// <summary>Frames quieter than this absolute level are always silence.</summary>
    public double SilenceThresholdDbfs { get; init; } = -50;
    /// <summary>Continuous speech needed before speech start is declared (debounce clicks).</summary>
    public int MinSpeechMs { get; init; } = 120;
    /// <summary>Continuous silence needed before speech end is declared.</summary>
    public int SpeechEndSilenceMs { get; init; } = 700;
    public int FrameMs { get; init; } = 20;
}

/// <summary>Replaceable voice activity detector (energy-based today; Silero/ONNX could implement this later).</summary>
public interface IVoiceActivityDetector
{
    VadOptions Options { get; }
    bool IsSpeech { get; }
    /// <summary>Processes mono float samples in order; may span several internal frames. Returns the last result and any transition.</summary>
    VadResult Process(ReadOnlySpan<float> samples, int sampleRate);
    void Reset();
}

/// <summary>
/// Energy VAD with an adaptive noise floor, start debounce and end hangover.
/// Limitations: it detects loudness, not speech — music, typing, or a loud fan can trigger it, and
/// very quiet speakers near the floor can be missed. It is used for meters, local segmentation and
/// diagnostics; when a provider runs its own server-side VAD, this detector is advisory only.
/// </summary>
public sealed class EnergyVoiceActivityDetector(VadOptions? options = null) : IVoiceActivityDetector
{
    private float[] _frame = [];
    private int _frameFill;
    private double _noiseFloor = -60;
    private int _speechMs;
    private int _silenceMs;
    private bool _isSpeech;
    private double _lastLevel = AudioLevel.Floor;

    public VadOptions Options { get; } = options ?? new VadOptions();
    public bool IsSpeech => _isSpeech;

    public void Reset()
    {
        _frameFill = 0;
        _noiseFloor = -60;
        _speechMs = _silenceMs = 0;
        _isSpeech = false;
    }

    public VadResult Process(ReadOnlySpan<float> samples, int sampleRate)
    {
        var frameLen = Math.Max(1, sampleRate * Options.FrameMs / 1000);
        if (_frame.Length != frameLen)
        {
            _frame = new float[frameLen];
            _frameFill = 0;
        }

        var transition = VadTransition.None;
        var i = 0;
        while (i < samples.Length)
        {
            var take = Math.Min(frameLen - _frameFill, samples.Length - i);
            samples.Slice(i, take).CopyTo(_frame.AsSpan(_frameFill));
            _frameFill += take;
            i += take;
            if (_frameFill < frameLen) break;
            _frameFill = 0;
            var t = ProcessFrame(AudioLevel.Measure(_frame).RmsDbfs);
            if (t != VadTransition.None) transition = t;
        }
        return new VadResult(_isSpeech, transition, _lastLevel, _noiseFloor);
    }

    private VadTransition ProcessFrame(double level)
    {
        _lastLevel = level;
        var loud = level > Options.SilenceThresholdDbfs && level > _noiseFloor + Options.SensitivityDb;

        // Noise floor tracks quiet frames quickly downward and slowly upward; frozen during speech.
        if (!loud)
        {
            var rate = level < _noiseFloor ? 0.3 : 0.02;
            _noiseFloor += (Math.Max(level, -90) - _noiseFloor) * rate;
        }

        if (loud)
        {
            _speechMs += Options.FrameMs;
            _silenceMs = 0;
            if (!_isSpeech && _speechMs >= Options.MinSpeechMs)
            {
                _isSpeech = true;
                return VadTransition.SpeechStarted;
            }
        }
        else
        {
            _silenceMs += Options.FrameMs;
            if (!_isSpeech) _speechMs = 0;
            if (_isSpeech && _silenceMs >= Options.SpeechEndSilenceMs)
            {
                _isSpeech = false;
                _speechMs = 0;
                return VadTransition.SpeechEnded;
            }
        }
        return VadTransition.None;
    }
}

public static class VadOptionsFactory
{
    public static VadOptions FromSettings(Settings.AudioSettings s) => new()
    {
        SensitivityDb = s.VadSensitivityDb,
        SilenceThresholdDbfs = s.SilenceThresholdDbfs,
        SpeechEndSilenceMs = s.SpeechEndSilenceMs,
    };
}
