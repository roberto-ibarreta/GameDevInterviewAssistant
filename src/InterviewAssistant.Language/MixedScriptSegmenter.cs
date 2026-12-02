using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Conversation;

namespace InterviewAssistant.Language;

public readonly record struct TextRun(string Text, PinyinTokenKind Kind);

/// <summary>
/// Splits mixed Chinese/English text into runs. Technical terms such as "C#", ".NET", "async/await",
/// "C++" or "UDP" stay intact as one Latin run.
/// </summary>
public static class MixedScriptSegmenter
{
    public static IReadOnlyList<TextRun> Segment(string? text)
    {
        var runs = new List<TextRun>();
        if (string.IsNullOrEmpty(text)) return runs;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var start = i;
            if (IsHanLike(c))
            {
                while (i < text.Length && IsHanLike(text[i])) i++;
                runs.Add(new(text[start..i], PinyinTokenKind.Han));
            }
            else if (IsLatinStart(text, i))
            {
                i++;
                while (i < text.Length && IsLatinContinue(text, i)) i++;
                var word = text[start..i];
                runs.Add(new(word, word.All(char.IsAsciiDigit) ? PinyinTokenKind.Number : PinyinTokenKind.Latin));
            }
            else if (char.IsWhiteSpace(c))
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                runs.Add(new(text[start..i], PinyinTokenKind.Whitespace));
            }
            else if (char.IsPunctuation(c) || char.IsSymbol(c))
            {
                i++;
                runs.Add(new(text[start..i], PinyinTokenKind.Punctuation));
            }
            else
            {
                i++;
                runs.Add(new(text[start..i], PinyinTokenKind.Other));
            }
        }
        return runs;
    }

    internal static bool IsHanLike(char c) => ScriptDetector.IsHan(c) || c == '〇';

    private static bool IsAsciiWordChar(char c) => char.IsAsciiLetterOrDigit(c) || (c > 0x7F && char.IsLetter(c) && !IsHanLike(c));

    private static bool IsLatinStart(string s, int i) =>
        IsAsciiWordChar(s[i]) || (s[i] == '.' && i + 1 < s.Length && char.IsAsciiLetter(s[i + 1]) && (i == 0 || !char.IsAsciiLetterOrDigit(s[i - 1])));

    private static bool IsLatinContinue(string s, int i)
    {
        var c = s[i];
        if (IsAsciiWordChar(c) || c is '#' or '+' or '_') return true;
        // Internal joiners only when followed by another word character: "async/await", "x.y", "client-side".
        return c is '.' or '-' or '/' or '\'' && i + 1 < s.Length && IsAsciiWordChar(s[i + 1]);
    }
}
