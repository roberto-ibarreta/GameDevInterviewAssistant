using NAudio.Dsp;

namespace InterviewAssistant.Audio;

/// <summary>
/// Continuous mono resampler. Keeps filter state across calls so chunk boundaries introduce no
/// clicks or phase jumps; resampling chunk-by-chunk yields the same output as one large call.
/// Uses NAudio's WDL windowed-sinc resampler in feed mode. When rates are equal it is a pass-through.
/// Not thread-safe: one instance per channel stream.
/// </summary>
public sealed class StreamResampler
{
    private readonly WdlResampler? _wdl;
    private readonly double _ratio;

    public StreamResampler(int inputRate, int outputRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(inputRate, 1000);
        ArgumentOutOfRangeException.ThrowIfLessThan(outputRate, 1000);
        InputRate = inputRate;
        OutputRate = outputRate;
        _ratio = outputRate / (double)inputRate;
        if (inputRate == outputRate) return;

        _wdl = new WdlResampler();
        _wdl.SetMode(true, 0, true, 64, 32); // windowed sinc: built-in anti-aliasing for downsampling
        _wdl.SetFeedMode(true);              // we push whatever input we have
        _wdl.SetRates(inputRate, outputRate);
    }

    public int InputRate { get; }
    public int OutputRate { get; }
    public bool IsPassThrough => _wdl is null;

    /// <summary>Upper bound on output samples for <paramref name="inputSamples"/> input samples.</summary>
    public int MaxOutput(int inputSamples) => (int)Math.Ceiling(inputSamples * _ratio) + 128;

    /// <summary>Resamples <paramref name="input"/>; returns the number of samples written to <paramref name="output"/>.</summary>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        if (_wdl is null)
        {
            input.CopyTo(output);
            return input.Length;
        }
        if (input.IsEmpty) return 0;
        var needed = _wdl.ResamplePrepare(input.Length, 1, out var inBuffer);
        var count = Math.Min(needed, input.Length);
        input[..count].CopyTo(inBuffer);
        return _wdl.ResampleOut(output, count, output.Length, 1);
    }
}
