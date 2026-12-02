using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Abstractions;

public enum PinyinTokenKind
{
    Han,
    Latin,
    Number,
    Punctuation,
    Whitespace,
    Other,
}

/// <param name="Source">The original text of the token.</param>
/// <param name="Reading">For Han tokens: the syllable in tone-mark form (lower case). Otherwise the display text.</param>
/// <param name="IsUncertain">The reading could not be resolved reliably from context.</param>
/// <param name="Alternatives">All known readings (tone-mark form) when <paramref name="IsUncertain"/>.</param>
public sealed record PinyinToken(
    string Source,
    string Reading,
    PinyinTokenKind Kind,
    bool IsUncertain,
    IReadOnlyList<string> Alternatives);

public sealed record PinyinResult(string SourceText, IReadOnlyList<PinyinToken> Tokens)
{
    public bool HasUncertainReadings => Tokens.Any(t => t.IsUncertain);
}

public interface IPinyinService
{
    /// <summary>Converts mixed Chinese/English text to Pinyin tokens using phrase context.</summary>
    PinyinResult Convert(string text);

    /// <summary>Renders a result as a single display line in the requested format.</summary>
    string Render(PinyinResult result, PinyinFormat format);
}
