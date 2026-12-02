using System.Text;
using System.Text.RegularExpressions;

namespace InterviewAssistant.Core.Answers;

public enum AnswerPartKind
{
    Answer,
    Concept,
    FollowUp,
    Clarification,
    /// <summary>Text that did not follow the protocol. Surfaced, never silently merged.</summary>
    Raw,
}

public enum AnswerLang { Unspecified, English, Mandarin }

public abstract record AnswerParseEvent(AnswerPartKind Kind, AnswerLang Lang, int Index, string Text);

/// <summary>A protocol line whose header is known but which is still streaming.</summary>
public sealed record AnswerLinePartial(AnswerPartKind Kind, AnswerLang Lang, int Index, string Text)
    : AnswerParseEvent(Kind, Lang, Index, Text);

/// <summary>A complete protocol line.</summary>
public sealed record AnswerLineCompleted(AnswerPartKind Kind, AnswerLang Lang, int Index, string Text)
    : AnswerParseEvent(Kind, Lang, Index, Text)
{
    /// <summary>The tag said one language but the text is clearly the other; <see cref="AnswerParseEvent.Lang"/> holds the corrected value.</summary>
    public bool LanguageCorrected { get; init; }
}

/// <summary>Protocol problems seen in one stream (diagnostics; nothing is silently mislabelled).</summary>
public sealed record AnswerParseStats(int CompletedLines, int RawLines, int DuplicateIndexes, int RelabelledLines);

/// <summary>
/// Incremental push parser for the tagged line protocol (see ARCHITECTURE.md §3):
/// <c>&lt;A|C|F|K&gt;|&lt;EN|ZH&gt;[|&lt;index&gt;]: text</c>.
/// Feed arbitrary text deltas with <see cref="Push"/> and call <see cref="Complete"/> at end of stream.
/// Not thread-safe; one instance per answer stream.
/// </summary>
public sealed partial class AnswerStreamParser
{
    private readonly StringBuilder _line = new();
    private readonly Dictionary<(AnswerPartKind, AnswerLang), int> _autoIndex = [];
    private readonly HashSet<(AnswerPartKind, AnswerLang, int)> _used = [];
    private int _completed, _raw, _duplicates, _relabelled;

    public AnswerParseStats Stats => new(_completed, _raw, _duplicates, _relabelled);
    private LineHeader? _header;
    private bool _headerRejected;
    private string? _lastPartialText;

    [GeneratedRegex(@"^\s*(?:[-*•]\s*)?\**\s*([ACFKacfk])\s*\|\s*(EN|ZH|en|zh|En|Zh)\s*(?:\|\s*(\d{1,3}))?\s*\**\s*[:：]\s*\**\s*", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderRegex();

    private sealed record LineHeader(AnswerPartKind Kind, AnswerLang Lang, int Index, int TextStart);

    public IReadOnlyList<AnswerParseEvent> Push(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return [];
        var events = new List<AnswerParseEvent>();
        foreach (var ch in delta)
        {
            if (ch == '\n')
            {
                CompleteLine(events);
            }
            else if (ch != '\r')
            {
                _line.Append(ch);
            }
        }

        TryParseHeader();
        if (_header is { } h)
        {
            var text = CleanText(_line.ToString(h.TextStart, _line.Length - h.TextStart));
            if (text.Length > 0 && text != _lastPartialText)
            {
                _lastPartialText = text;
                events.Add(new AnswerLinePartial(h.Kind, h.Lang, h.Index, text));
            }
        }
        return events;
    }

    /// <summary>Flushes a trailing line that was not newline-terminated.</summary>
    public IReadOnlyList<AnswerParseEvent> Complete()
    {
        var events = new List<AnswerParseEvent>();
        CompleteLine(events);
        return events;
    }

    // Header may match before trailing markdown emphasis ("**A|EN|1:** text") has arrived.
    private static string CleanText(string s) => s.Trim().TrimStart('*').Trim();

    private void TryParseHeader()
    {
        if (_header is not null || _headerRejected || _line.Length == 0) return;
        var s = _line.ToString();
        var m = HeaderRegex().Match(s);
        if (m.Success)
        {
            var kind = char.ToUpperInvariant(m.Groups[1].Value[0]) switch
            {
                'A' => AnswerPartKind.Answer,
                'C' => AnswerPartKind.Concept,
                'F' => AnswerPartKind.FollowUp,
                _ => AnswerPartKind.Clarification,
            };
            var lang = m.Groups[2].Value.Equals("ZH", StringComparison.OrdinalIgnoreCase) ? AnswerLang.Mandarin : AnswerLang.English;
            int index;
            if (m.Groups[3].Success && int.TryParse(m.Groups[3].Value, out var parsed) && parsed > 0)
            {
                index = parsed;
                if (_used.Contains((kind, lang, index)))
                {
                    // The model reused an index: number it after the last one instead of overwriting that sentence.
                    index = _autoIndex.GetValueOrDefault((kind, lang)) + 1;
                    _duplicates++;
                }
                _autoIndex[(kind, lang)] = Math.Max(_autoIndex.GetValueOrDefault((kind, lang)), index);
            }
            else
            {
                index = _autoIndex.GetValueOrDefault((kind, lang)) + 1;
                _autoIndex[(kind, lang)] = index;
            }
            _used.Add((kind, lang, index));
            _header = new LineHeader(kind, lang, index, m.Length);
            return;
        }

        // Decide early whether this line can still become a header, so Raw lines are not delayed forever.
        var trimmed = s.TrimStart(' ', '\t', '-', '*', '•');
        if (trimmed.Length >= 20 || (trimmed.Length > 0 && "ACFKacfk".IndexOf(trimmed[0]) < 0))
        {
            _headerRejected = true;
        }
    }

    private void CompleteLine(List<AnswerParseEvent> events)
    {
        TryParseHeader();
        if (_header is { } h)
        {
            var text = CleanText(_line.ToString(h.TextStart, _line.Length - h.TextStart));
            if (text.Length > 0)
            {
                // Never display a wrong language label: ZH-tagged text without Chinese, or EN-tagged text that is Chinese.
                var detected = Conversation.ScriptDetector.Detect(text);
                var lang = h.Lang switch
                {
                    AnswerLang.Mandarin when detected == Models.DetectedLanguage.English => AnswerLang.English,
                    AnswerLang.English when detected == Models.DetectedLanguage.Mandarin => AnswerLang.Mandarin,
                    _ => h.Lang,
                };
                if (lang != h.Lang) _relabelled++;
                _completed++;
                events.Add(new AnswerLineCompleted(h.Kind, lang, h.Index, text) { LanguageCorrected = lang != h.Lang });
            }
        }
        else
        {
            var raw = _line.ToString().Trim();
            if (raw.Length > 0 && raw != "```")
            {
                _raw++;
                events.Add(new AnswerLineCompleted(AnswerPartKind.Raw, AnswerLang.Unspecified, 0, raw));
            }
        }
        _line.Clear();
        _header = null;
        _headerRejected = false;
        _lastPartialText = null;
    }
}
