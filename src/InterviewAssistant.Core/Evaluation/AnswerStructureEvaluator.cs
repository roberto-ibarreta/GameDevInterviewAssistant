using System.Text.RegularExpressions;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;

namespace InterviewAssistant.Core.Evaluation;

public sealed record StructureCheck(string Name, bool Passed, string Detail);

public sealed record StructureReport(string CaseId, IReadOnlyList<StructureCheck> Checks, int EnglishWords, int MandarinChars, bool MentionsExpectedConcept)
{
    public bool Passed => Checks.All(c => c.Passed);
}

/// <summary>
/// Deterministic structural checks for one generated answer (see docs/ANSWER_QUALITY_EVALUATION.md).
/// They prove format, language and length compliance and catch obvious problems (unsupported personal
/// claims, AI filler, missing Pinyin); they do NOT prove technical correctness or naturalness — those
/// need human review against the documented rubric.
/// </summary>
public static partial class AnswerStructureEvaluator
{
    private static readonly string[] Filler =
    [
        "great question", "good question", "as an ai", "as a language model", "i hope this helps", "in conclusion", "certainly!", "absolutely!",
        "好问题", "作为一个ai", "作为一个 ai", "希望对你有帮助", "总而言之",
    ];

    [GeneratedRegex(@"\b(i|we) (worked at|was at|led|shipped|built|managed|launched|joined)\b|\bat my (last|previous|current) (company|job|studio)\b|\bin my (last|previous) (role|job|position)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClaimRegex();

    [GeneratedRegex(@"我(之前|以前|曾经)在.{0,8}(公司|工作室)|我(负责|带领)过|我们上线了", RegexOptions.CultureInvariant)]
    private static partial Regex ClaimZhRegex();

    public static StructureReport Evaluate(EvalCase c, AlignedAnswer answer, AnswerParseStats stats, AnswerLanguageMode mode, ResponseLength length,
        IPinyinService? pinyin = null)
    {
        var checks = new List<StructureCheck>();
        var spoken = answer.Of(AnswerPartKind.Answer).ToList();
        var english = answer.JoinEnglish();
        var mandarin = answer.JoinMandarin();
        var englishWords = english.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var mandarinChars = mandarin.Count(ScriptDetector.IsHan);

        checks.Add(new("protocol", spoken.Count > 0 && stats.RawLines == 0,
            $"{spoken.Count} answer sentence(s), {stats.RawLines} non-protocol line(s)"));

        var needEn = mode != AnswerLanguageMode.MandarinOnly;
        var needZh = mode != AnswerLanguageMode.EnglishOnly;
        checks.Add(new("languages",
            (!needEn || english.Length > 0) && (!needZh || mandarin.Length > 0) && (needEn || english.Length == 0) && (needZh || mandarinChars == 0),
            $"English {(english.Length > 0 ? "present" : "absent")}, Mandarin {(mandarinChars > 0 ? "present" : "absent")} for mode {mode}"));

        if (mode == AnswerLanguageMode.Both)
        {
            var unpaired = spoken.Count(p => string.IsNullOrEmpty(p.English) != string.IsNullOrEmpty(p.Mandarin));
            checks.Add(new("alignment", unpaired == 0, $"{unpaired} unpaired sentence(s) of {spoken.Count}"));
        }

        checks.Add(new("labels", stats.RelabelledLines == 0 && stats.DuplicateIndexes == 0,
            $"{stats.RelabelledLines} mislabelled, {stats.DuplicateIndexes} duplicate index(es)"));

        if (needEn)
        {
            var (min, max) = length switch
            {
                ResponseLength.VeryShort => (5, 40),
                ResponseLength.Short => (15, 75),
                ResponseLength.Detailed => (60, 240),
                _ => (25, 130),
            };
            // Tolerance around the prompt's target range: lengths are guidance, not hard limits.
            checks.Add(new("length", englishWords >= min && englishWords <= max, $"{englishWords} English words (accepted {min}-{max} for {length})"));
        }

        var all = (english + " " + mandarin).ToLowerInvariant();
        var filler = Filler.Where(f => all.Contains(f, StringComparison.Ordinal)).ToList();
        checks.Add(new("no filler", filler.Count == 0, filler.Count == 0 ? "none" : string.Join(", ", filler)));

        if (c.MustNotClaim)
        {
            var claim = ClaimRegex().Match(english) is { Success: true } m ? m.Value : ClaimZhRegex().Match(mandarin) is { Success: true } z ? z.Value : null;
            checks.Add(new("no unsupported claims", claim is null, claim is null ? "none" : $"\"{claim}\" without a verified profile"));
        }

        if (needZh && pinyin is not null && mandarin.Length > 0)
        {
            var uncertain = spoken.Where(p => !string.IsNullOrEmpty(p.Mandarin))
                .SelectMany(p => pinyin.Convert(p.Mandarin!).Tokens).Count(t => t.IsUncertain);
            checks.Add(new("pinyin", true, uncertain == 0 ? "all readings resolved" : $"{uncertain} reading(s) flagged uncertain (shown with ?)"));
        }

        var mentions = c.ExpectAny.Any(k => all.Contains(k.ToLowerInvariant(), StringComparison.Ordinal));
        return new StructureReport(c.Id, checks, englishWords, mandarinChars, mentions);
    }
}
