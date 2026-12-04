using System.Text;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Coding;

/// <summary>Output of <see cref="CodingStreamParser"/>: talk-track lines, or the code block.</summary>
public abstract record CodingParseEvent;

/// <summary>A talk-track / note / clarifying-question line in the normal answer protocol.</summary>
public sealed record CodingProseEvent(AnswerParseEvent Line) : CodingParseEvent;

/// <summary>A code block started (<paramref name="Language"/> is the model's tag, normalised when known).</summary>
public sealed record CodeBlockStarted(string Language) : CodingParseEvent;

/// <summary>One complete line of code (may be empty).</summary>
public sealed record CodeLineCompleted(string Text) : CodingParseEvent;

public sealed record CodeBlockEnded : CodingParseEvent;

/// <summary>
/// Incremental parser for the Live Coding protocol (<see cref="CodingProtocol"/>): talk-track lines use the normal
/// tagged line protocol (parsed by an inner <see cref="AnswerStreamParser"/>), followed by a code block between
/// <c>CODE|&lt;language&gt;</c> and <c>END_CODE</c>. Markdown fences (<c>```lang</c> … <c>```</c>) are accepted as well,
/// because models sometimes fall back to them. Code is text for display only; nothing here executes it.
/// Not thread-safe; one instance per stream.
/// </summary>
public sealed class CodingStreamParser
{
    /// <summary>Code longer than this is cut (protects the UI); the cut is reported as a code line.</summary>
    public const int MaxCodeLines = 400;

    private readonly AnswerStreamParser _prose = new();
    private readonly StringBuilder _line = new();
    private bool _inCode;
    private bool _fenceStyle;
    private bool _lineFedToProse;
    private int _codeLines;

    public AnswerParseStats ProseStats => _prose.Stats;
    public bool InCode => _inCode;

    public IReadOnlyList<CodingParseEvent> Push(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return [];
        var events = new List<CodingParseEvent>();
        var proseChunk = new StringBuilder();
        foreach (var ch in delta)
        {
            if (ch == '\r') continue;
            if (ch == '\n')
            {
                FlushProse(proseChunk, events);
                CompleteLine(events);
                continue;
            }
            _line.Append(ch);
            if (_inCode) continue;
            if (_lineFedToProse)
            {
                proseChunk.Append(ch);
            }
            else if (!CouldBeCodeMarker(_line.ToString()))
            {
                // Clearly not a code-block marker: stream it through the prose parser for live partial updates.
                _lineFedToProse = true;
                proseChunk.Append(_line);
            }
        }
        FlushProse(proseChunk, events);
        return events;
    }

    /// <summary>Flushes a trailing line and closes an unterminated code block.</summary>
    public IReadOnlyList<CodingParseEvent> Complete()
    {
        var events = new List<CodingParseEvent>();
        if (_line.Length > 0) CompleteLine(events);
        foreach (var e in _prose.Complete()) events.Add(new CodingProseEvent(e));
        if (_inCode)
        {
            _inCode = false;
            events.Add(new CodeBlockEnded());
        }
        return events;
    }

    private void FlushProse(StringBuilder chunk, List<CodingParseEvent> events)
    {
        if (chunk.Length == 0) return;
        foreach (var e in _prose.Push(chunk.ToString())) events.Add(new CodingProseEvent(e));
        chunk.Clear();
    }

    private void CompleteLine(List<CodingParseEvent> events)
    {
        var line = _line.ToString();
        _line.Clear();
        var fed = _lineFedToProse;
        _lineFedToProse = false;

        if (_inCode)
        {
            var t = line.Trim();
            if (IsEndMarker(t) || (_fenceStyle && t.StartsWith("```", StringComparison.Ordinal)))
            {
                _inCode = false;
                events.Add(new CodeBlockEnded());
                return;
            }
            // Models sometimes wrap the protocol block in a markdown fence as well: drop the fence lines.
            if (!_fenceStyle && t.StartsWith("```", StringComparison.Ordinal)) return;
            if (_codeLines == MaxCodeLines) events.Add(new CodeLineCompleted("// … (code cut: longer than " + MaxCodeLines + " lines)"));
            if (_codeLines++ >= MaxCodeLines) return;
            events.Add(new CodeLineCompleted(line.TrimEnd()));
            return;
        }

        if (!fed && TryParseCodeStart(line.Trim(), out var language, out var fence))
        {
            _inCode = true;
            _fenceStyle = fence;
            events.Add(new CodeBlockStarted(language));
            return;
        }
        if (!fed)
        {
            // A short line that looked like a marker prefix but was not one ("C", "CO…"): hand it to the prose parser.
            foreach (var e in _prose.Push(line)) events.Add(new CodingProseEvent(e));
        }
        foreach (var e in _prose.Push("\n")) events.Add(new CodingProseEvent(e));
    }

    private static bool IsEndMarker(string t) =>
        t.Equals("END_CODE", StringComparison.OrdinalIgnoreCase) || t.Equals("END CODE", StringComparison.OrdinalIgnoreCase)
        || t.Equals("END|CODE", StringComparison.OrdinalIgnoreCase);

    /// <summary>True while the (unfinished) line may still turn out to be <c>CODE|lang</c> or <c>```lang</c>.</summary>
    private static bool CouldBeCodeMarker(string partial)
    {
        var t = partial.TrimStart();
        if (t.Length == 0) return true;
        if (t.StartsWith("```", StringComparison.Ordinal) || "```".StartsWith(t, StringComparison.Ordinal)) return true;
        var upper = t.ToUpperInvariant();
        return upper.StartsWith("CODE|", StringComparison.Ordinal) || "CODE|".StartsWith(upper, StringComparison.Ordinal);
    }

    internal static bool TryParseCodeStart(string t, out string language, out bool fence)
    {
        language = "";
        fence = false;
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            fence = true;
            language = NormalizeLanguageTag(t[3..].Trim());
            return true;
        }
        if (t.StartsWith("CODE|", StringComparison.OrdinalIgnoreCase))
        {
            language = NormalizeLanguageTag(t[5..].Trim().TrimEnd(':').Trim());
            return true;
        }
        return false;
    }

    /// <summary>Maps the model's tag to the protocol name (csharp, hlsl, cpp, python, gdscript); unknown tags are kept.</summary>
    public static string NormalizeLanguageTag(string tag) => tag.ToLowerInvariant() switch
    {
        "c#" or "cs" or "csharp" or "c-sharp" => "csharp",
        "hlsl" or "shader" or "fx" => "hlsl",
        "c++" or "cpp" or "cxx" or "cc" or "h" or "hpp" => "cpp",
        "py" or "python" or "python3" => "python",
        "gd" or "gdscript" or "godot" => "gdscript",
        var other => new string(other.Where(c => char.IsLetterOrDigit(c) || c is '+' or '#' or '-').Take(20).ToArray()),
    };

    /// <summary>Display name for a protocol language tag.</summary>
    public static string DisplayName(string tag) => tag switch
    {
        "csharp" => "C#",
        "hlsl" => "HLSL",
        "cpp" => "C++",
        "python" => "Python",
        "gdscript" => "GDScript",
        "" => "Code",
        var other => other,
    };

    public static string Tag(CodeLanguage language) => language switch
    {
        CodeLanguage.CSharp => "csharp",
        CodeLanguage.Hlsl => "hlsl",
        CodeLanguage.Cpp => "cpp",
        CodeLanguage.Python => "python",
        CodeLanguage.GDScript => "gdscript",
        _ => "",
    };
}
