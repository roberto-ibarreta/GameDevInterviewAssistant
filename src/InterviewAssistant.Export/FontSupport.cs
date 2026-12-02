using System.Buffers.Binary;

namespace InterviewAssistant.Export;

/// <summary>Raised when a document cannot be exported correctly (message is user-facing).</summary>
public sealed class ExportException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Minimal TrueType / TrueType-collection reader: extracts one face of a .ttc as a standalone font
/// (PDF writers embed single fonts) and reads the OS/2 embedding permissions (fsType). Fonts whose
/// license forbids embedding are never embedded.
/// </summary>
public static class TrueTypeFonts
{
    /// <summary>Returns a standalone TrueType font for face <paramref name="index"/> of a .ttc, or the bytes unchanged for a .ttf.</summary>
    public static byte[] ExtractFace(byte[] data, int index = 0)
    {
        if (data.Length < 12) throw new InvalidDataException("Not a font file.");
        if (BinaryPrimitives.ReadUInt32BigEndian(data) != 0x74746366) return data; // not 'ttcf'
        var numFonts = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
        if (index < 0 || index >= numFonts) throw new ArgumentOutOfRangeException(nameof(index));
        var faceOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12 + 4 * index));
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(faceOffset + 4));
        var records = new List<(uint Tag, uint Checksum, int Offset, int Length)>();
        for (var i = 0; i < numTables; i++)
        {
            var r = faceOffset + 12 + 16 * i;
            records.Add((BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(r)), BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(r + 4)),
                (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(r + 8)), (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(r + 12))));
        }
        var headerSize = 12 + 16 * numTables;
        var total = headerSize + records.Sum(r => (r.Length + 3) & ~3);
        var output = new byte[total];
        Array.Copy(data, faceOffset, output, 0, 12); // sfnt version, numTables, search params
        var dataOffset = headerSize;
        for (var i = 0; i < records.Count; i++)
        {
            var (tag, checksum, offset, length) = records[i];
            var r = 12 + 16 * i;
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(r), tag);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(r + 4), checksum);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(r + 8), (uint)dataOffset);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(r + 12), (uint)length);
            Array.Copy(data, offset, output, dataOffset, length);
            dataOffset += (length + 3) & ~3;
        }
        return output;
    }

    /// <summary>OS/2 fsType: embedding allowed unless the "restricted license" bit (0x0002) is set alone.</summary>
    public static bool EmbeddingAllowed(byte[] ttf)
    {
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(ttf.AsSpan(4));
        for (var i = 0; i < numTables; i++)
        {
            var r = 12 + 16 * i;
            if (BinaryPrimitives.ReadUInt32BigEndian(ttf.AsSpan(r)) != 0x4F532F32) continue; // 'OS/2'
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(ttf.AsSpan(r + 8));
            var fsType = BinaryPrimitives.ReadUInt16BigEndian(ttf.AsSpan(offset + 8));
            // Bit 1 = restricted license embedding; bits 2/3 (preview & print / editable) override it.
            return (fsType & 0x0002) == 0 || (fsType & 0x000C) != 0;
        }
        return true; // no OS/2 table: no restriction declared
    }

    /// <summary>Candidate Windows fonts covering Latin, Simplified Chinese and tone-marked Pinyin.</summary>
    public static readonly IReadOnlyList<(string Regular, string? Bold, string Name)> CjkCandidates =
    [
        ("msyh.ttc", "msyhbd.ttc", "Microsoft YaHei"),
        ("Deng.ttf", "Dengb.ttf", "DengXian"),
        ("simhei.ttf", null, "SimHei"),
        ("simsun.ttc", null, "SimSun"),
        ("NotoSansSC-Regular.ttf", "NotoSansSC-Bold.ttf", "Noto Sans SC"),
    ];

    public static string FontsFolder => Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

    /// <summary>The first installed CJK font whose license allows embedding, or null.</summary>
    public static (byte[] Regular, byte[]? Bold, string Name)? FindCjkFont(string? folder = null)
    {
        folder ??= FontsFolder;
        foreach (var (regular, bold, name) in CjkCandidates)
        {
            var path = Path.Combine(folder, regular);
            if (!File.Exists(path)) continue;
            try
            {
                var face = ExtractFace(File.ReadAllBytes(path));
                if (!EmbeddingAllowed(face)) continue;
                byte[]? boldFace = null;
                if (bold is not null && File.Exists(Path.Combine(folder, bold)))
                {
                    var b = ExtractFace(File.ReadAllBytes(Path.Combine(folder, bold)));
                    if (EmbeddingAllowed(b)) boldFace = b;
                }
                return (face, boldFace, name);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentOutOfRangeException or UnauthorizedAccessException)
            {
                // try the next candidate
            }
        }
        return null;
    }
}
