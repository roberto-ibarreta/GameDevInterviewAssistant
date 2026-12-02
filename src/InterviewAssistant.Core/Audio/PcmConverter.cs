using System.Buffers.Binary;

namespace InterviewAssistant.Core.Audio;

public enum SampleEncoding { Pcm, IeeeFloat }

/// <summary>Native device format as reported by WASAPI (mix format, or the extensible sub-format).</summary>
public readonly record struct NativeAudioFormat(int SampleRate, int Channels, int BitsPerSample, SampleEncoding Encoding)
{
    public int BytesPerSample => BitsPerSample / 8;
    public int BlockAlign => BytesPerSample * Channels;

    public bool IsSupported =>
        SampleRate >= 8000 && Channels >= 1 && Channels <= 32 &&
        (Encoding == SampleEncoding.IeeeFloat ? BitsPerSample is 32 or 64 : BitsPerSample is 8 or 16 or 24 or 32);

    public override string ToString() =>
        $"{SampleRate} Hz, {Channels} ch, {BitsPerSample}-bit {(Encoding == SampleEncoding.IeeeFloat ? "float" : "PCM")}";
}

/// <summary>Allocation-free conversion between device formats, mono float and PCM16.</summary>
public static class PcmConverter
{
    /// <summary>Number of whole frames contained in <paramref name="byteCount"/> bytes.</summary>
    public static int FrameCount(int byteCount, NativeAudioFormat format) => byteCount / format.BlockAlign;

    /// <summary>
    /// Converts interleaved native samples to mono float [-1, 1] by averaging channels.
    /// Writes <see cref="FrameCount"/> samples into <paramref name="destination"/>; trailing partial frames are ignored.
    /// </summary>
    public static int ToMonoFloat(ReadOnlySpan<byte> source, NativeAudioFormat format, Span<float> destination)
    {
        if (!format.IsSupported) throw new NotSupportedException($"Unsupported audio format: {format}");
        var frames = FrameCount(source.Length, format);
        if (destination.Length < frames) throw new ArgumentException("Destination too small.", nameof(destination));
        var channels = format.Channels;
        var bps = format.BytesPerSample;
        var inv = 1f / channels;

        for (var f = 0; f < frames; f++)
        {
            var frame = source.Slice(f * format.BlockAlign, format.BlockAlign);
            float sum = 0;
            for (var c = 0; c < channels; c++)
            {
                sum += ReadSample(frame.Slice(c * bps, bps), format);
            }
            destination[f] = sum * inv;
        }
        return frames;
    }

    private static float ReadSample(ReadOnlySpan<byte> s, NativeAudioFormat format)
    {
        if (format.Encoding == SampleEncoding.IeeeFloat)
        {
            return format.BitsPerSample == 32
                ? BinaryPrimitives.ReadSingleLittleEndian(s)
                : (float)BinaryPrimitives.ReadDoubleLittleEndian(s);
        }
        return format.BitsPerSample switch
        {
            8 => (s[0] - 128) / 128f, // 8-bit PCM is unsigned
            16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
            24 => ((s[2] << 24) | (s[1] << 16) | (s[0] << 8)) / 2147483648f, // sign-extend via top byte
            _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
        };
    }

    /// <summary>Converts mono float samples to signed 16-bit little-endian with clamping and rounding.</summary>
    public static void ToPcm16(ReadOnlySpan<float> source, Span<byte> destination)
    {
        if (destination.Length < source.Length * 2) throw new ArgumentException("Destination too small.", nameof(destination));
        for (var i = 0; i < source.Length; i++)
        {
            var v = source[i];
            if (float.IsNaN(v)) v = 0;
            var scaled = MathF.Round(Math.Clamp(v, -1f, 1f) * 32767f);
            BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i * 2, 2), (short)scaled);
        }
    }

    /// <summary>Reads PCM16 little-endian mono into float samples.</summary>
    public static int Pcm16ToFloat(ReadOnlySpan<byte> source, Span<float> destination)
    {
        var n = source.Length / 2;
        for (var i = 0; i < n; i++) destination[i] = BinaryPrimitives.ReadInt16LittleEndian(source.Slice(i * 2, 2)) / 32768f;
        return n;
    }
}
