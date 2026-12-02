using System.Text;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Language;

/// <summary>
/// Phrase-aware Hanzi → Pinyin conversion for mixed Chinese/English text.
/// <list type="number">
/// <item>Segment into Han / Latin / number / punctuation / whitespace runs; Latin terms are preserved.</item>
/// <item>Apply the application override phrase dictionary (longest match).</item>
/// <item>Convert the remaining Han text with ToolGood using whole-run context.</item>
/// <item>Flag readings that cannot be resolved reliably instead of guessing silently.</item>
/// </list>
/// Thread-safe.
/// </summary>
public sealed class PinyinService : IPinyinService
{
    /// <summary>
    /// Characters whose readings are commonly confused in context. When no phrase entry confirms the
    /// reading of one of these, the token is marked uncertain. Extremely common particles with a
    /// dominant reading (了, 的, 着, 得, 都) are deliberately excluded to avoid noise.
    /// </summary>
    internal static readonly IReadOnlySet<char> HighAmbiguity = new HashSet<char>(
        "行重长还觉数调传差朝乐降种少处便角率相藏弹曾应干结空量难强假间背冲担倒号划将教解落模奇曲散似提转钻");

    private readonly ToolGoodPinyinEngine _engine = new();

    public bool PhraseSpansAvailable => _engine.PhraseSpansAvailable;

    public PinyinResult Convert(string text)
    {
        var tokens = new List<PinyinToken>();
        foreach (var run in MixedScriptSegmenter.Segment(text))
        {
            switch (run.Kind)
            {
                case PinyinTokenKind.Han:
                    ConvertHanRun(run.Text, tokens);
                    break;
                case PinyinTokenKind.Punctuation:
                    tokens.Add(new PinyinToken(run.Text, MapPunctuation(run.Text), run.Kind, false, []));
                    break;
                default:
                    tokens.Add(new PinyinToken(run.Text, run.Text, run.Kind, false, []));
                    break;
            }
        }
        return new PinyinResult(text ?? "", tokens);
    }

    private void ConvertHanRun(string run, List<PinyinToken> tokens)
    {
        var readings = new string?[run.Length];
        var fromOverride = new bool[run.Length];

        // 1. Application overrides, longest match first, left to right.
        for (var i = 0; i < run.Length;)
        {
            var matched = false;
            for (var len = Math.Min(PinyinOverrides.MaxPhraseLength, run.Length - i); len >= 2; len--)
            {
                if (!PinyinOverrides.Phrases.TryGetValue(run.Substring(i, len), out var value)) continue;
                var syllables = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (syllables.Length != len) continue; // malformed entry: ignore rather than misalign
                for (var k = 0; k < len; k++)
                {
                    readings[i + k] = syllables[k];
                    fromOverride[i + k] = true;
                }
                i += len;
                matched = true;
                break;
            }
            if (!matched) i++;
        }

        // 2. Library conversion with full run context.
        var library = _engine.ReadRun(run);
        var spans = _engine.FindPhrases(run);

        for (var i = 0; i < run.Length; i++)
        {
            var c = run[i];
            var source = c.ToString();
            if (fromOverride[i])
            {
                tokens.Add(new PinyinToken(source, readings[i]!, PinyinTokenKind.Han, false, []));
                continue;
            }

            if (PinyinOverrides.CharacterDefaults.TryGetValue(c, out var preferred))
            {
                tokens.Add(new PinyinToken(source, preferred, PinyinTokenKind.Han, false, []));
                continue;
            }

            var reading = library[i];
            if (!IsPinyinSyllable(reading))
            {
                // Library has no reading: mark, never invent.
                tokens.Add(new PinyinToken(source, source, PinyinTokenKind.Han, true, []));
                continue;
            }

            var all = _engine.AllReadings(c);
            var (uncertain, alternatives) = AssessUncertainty(run, i, c, reading, all, spans);
            tokens.Add(new PinyinToken(source, reading, PinyinTokenKind.Han, uncertain, uncertain ? alternatives : []));
        }
    }

    private (bool Uncertain, IReadOnlyList<string> Alternatives) AssessUncertainty(
        string run, int i, char c, string reading, IReadOnlyList<string> all, IReadOnlyList<(int Start, int End)> spans)
    {
        if (all.Count <= 1) return (false, []);

        if (_engine.PhraseSpansAvailable)
        {
            var covering = spans.Where(s => s.Start <= i && i <= s.End).ToList();
            if (covering.Count > 0)
            {
                // Overlapping dictionary phrases may imply different readings (器重 vs 重新).
                var candidates = covering
                    .Select(s => _engine.ReadRun(run.Substring(s.Start, s.End - s.Start + 1))[i - s.Start])
                    .Append(reading)
                    .Distinct()
                    .ToList();
                return candidates.Count > 1 ? (true, candidates) : (false, []);
            }
            return HighAmbiguity.Contains(c) ? (true, all) : (false, []);
        }

        // Fallback without phrase spans: a reading that differs from the isolated default was
        // necessarily chosen by a phrase entry; otherwise high-ambiguity characters are uncertain.
        if (reading != _engine.DefaultReading(c)) return (false, []);
        return HighAmbiguity.Contains(c) ? (true, all) : (false, []);
    }

    public string Render(PinyinResult result, PinyinFormat format)
    {
        var sb = new StringBuilder();
        var needSpace = false;
        foreach (var t in result.Tokens)
        {
            switch (t.Kind)
            {
                case PinyinTokenKind.Whitespace:
                    needSpace = sb.Length > 0;
                    continue;
                case PinyinTokenKind.Punctuation:
                    if (IsOpening(t.Reading))
                    {
                        if (sb.Length > 0) sb.Append(' ');
                        sb.Append(t.Reading);
                        needSpace = false;
                    }
                    else
                    {
                        sb.Append(t.Reading);
                        needSpace = true;
                    }
                    continue;
                case PinyinTokenKind.Han:
                    if (needSpace && sb.Length > 0) sb.Append(' ');
                    sb.Append(IsPinyinSyllable(t.Reading) ? ToneConverter.Format(t.Reading, format) : t.Source);
                    if (t.IsUncertain) sb.Append("(?)");
                    needSpace = true;
                    continue;
                default:
                    if (needSpace && sb.Length > 0) sb.Append(' ');
                    sb.Append(t.Reading);
                    needSpace = true;
                    continue;
            }
        }
        return sb.ToString().Trim();
    }

    private static bool IsOpening(string p) => p is "(" or "[" or "“" or "‘" or "«";

    internal static bool IsPinyinSyllable(string s) =>
        s.Length > 0 && s.All(ch => ch is >= 'a' and <= 'z' || (ch > 0x7F && char.IsLetter(ch) && !MixedScriptSegmenter.IsHanLike(ch)));

    internal static string MapPunctuation(string p) => p switch
    {
        "。" => ".", "，" => ",", "、" => ",", "？" => "?", "！" => "!", "：" => ":", "；" => ";",
        "（" => "(", "）" => ")", "【" => "[", "】" => "]", "“" => "“", "”" => "”",
        "‘" => "‘", "’" => "’", "《" => "«", "》" => "»", "…" => "...", "—" => "-", "～" => "~",
        "·" => "·",
        _ => p,
    };
}
