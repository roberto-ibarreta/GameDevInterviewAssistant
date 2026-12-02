using System.Text.RegularExpressions;
using InterviewAssistant.Core.Knowledge;

namespace InterviewAssistant.Core.Profiles;

/// <summary>
/// Local, deterministic requirement extraction from a pasted job description. Bullet points under
/// "Requirements" / "Nice to have" style headings (English or Chinese) become requirements, categorized by
/// keywords. Results are suggestions (<see cref="VerificationStatus.Unverified"/>) for the user to review.
/// </summary>
public static partial class JobRequirementExtractor
{
    private enum Block { Unknown, Required, Preferred, Responsibilities, About }

    private static readonly (Block Block, string[] Cues)[] BlockCues =
    [
        (Block.Preferred, ["nice to have", "preferred", "bonus", "pluses", "a plus", "desirable", "good to have", "加分项", "优先"]),
        (Block.Required, ["requirements", "required", "qualifications", "must have", "what you need", "what we're looking for", "what we are looking for", "you have", "skills", "任职要求", "岗位要求", "职位要求", "要求"]),
        (Block.Responsibilities, ["responsibilities", "what you'll do", "what you will do", "the role", "your role", "duties", "岗位职责", "工作职责", "职责"]),
        (Block.About, ["about us", "about the company", "benefits", "perks", "we offer", "公司介绍", "福利"]),
    ];

    [GeneratedRegex(@"^\s*([-•*·▪●◦]|\d+[.)、])\s*")]
    private static partial Regex Bullet();

    public static IReadOnlyList<JobRequirement> Extract(string jobDescription, string jobId)
    {
        var list = new List<JobRequirement>();
        var block = Block.Unknown;
        foreach (var raw in (jobDescription ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (DetectBlock(line) is { } b) { block = b; continue; }
            var isBullet = Bullet().IsMatch(line);
            var text = Bullet().Replace(line, "").Trim();
            if (text.Length < 4 || text.Length > 300) continue;
            var category = block switch
            {
                Block.Preferred => Categorize(text, preferred: true),
                Block.Required => Categorize(text, preferred: false),
                Block.Unknown when isBullet && LooksLikeRequirement(text) => Categorize(text, preferred: false),
                _ => (RequirementCategory?)null,
            };
            if (category is null) continue;
            if (list.Any(r => r.Text.Equals(text, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(new JobRequirement { Id = Guid.NewGuid().ToString("N"), JobId = jobId, Category = category.Value, Text = text, Status = VerificationStatus.Unverified, Source = "heuristic" });
        }
        return list;
    }

    public static RequirementCategory Categorize(string text, bool preferred)
    {
        var t = text.ToLowerInvariant();
        if (Regex.IsMatch(t, @"multiplayer|network|netcode|photon|mirror|fishnet|server|latency|replication|rpc|多人|联机|网络|同步")
            || TechnicalTerminology.Default.Find(text).Any(e => e.Domain == "networking")) return RequirementCategory.Multiplayer;
        if (Regex.IsMatch(t, @"lead|mentor|manag|ownership of the team|coach|带领|管理|指导")) return RequirementCategory.Leadership;
        if (Regex.IsMatch(t, @"communicat|english|mandarin|chinese|team player|collaborat|stakeholder|沟通|英语|中文|协作")) return RequirementCategory.Communication;
        if (Regex.IsMatch(t, @"architect|design pattern|scalab|maintainab|solid|systems design|框架设计|架构")) return RequirementCategory.Architecture;
        if (Regex.IsMatch(t, @"\d+\+?\s*(years?|yrs)|shipped|experience (with|in|of)|track record|\d+\s*年")) return RequirementCategory.Experience;
        return preferred ? RequirementCategory.PreferredTechnical : RequirementCategory.RequiredTechnical;
    }

    private static Block? DetectBlock(string line)
    {
        var l = line.Trim().TrimEnd(':', '：').Trim('#', '*', ' ').ToLowerInvariant();
        if (l.Length > 45) return null;
        foreach (var (b, cues) in BlockCues)
            if (cues.Any(c => l == c || l.StartsWith(c + " ", StringComparison.Ordinal) || l.EndsWith(" " + c, StringComparison.Ordinal) || (l.Contains(c, StringComparison.Ordinal) && l.Length <= c.Length + 15)))
                return b;
        return null;
    }

    private static bool LooksLikeRequirement(string text) =>
        Regex.IsMatch(text, @"(?i)experience|knowledge|proficien|familiar|understanding|ability|years|degree|skill|熟悉|掌握|精通|了解|经验");
}

public enum MatchStrength { Strong = 0, Partial = 1, Missing = 2 }

/// <param name="Evidence">Approved facts / verified projects supporting the match. Empty for Missing.</param>
/// <param name="UnverifiedEvidence">Matches found only in unverified data: the candidate must confirm them first.</param>
public sealed record RequirementMatch(JobRequirement Requirement, MatchStrength Strength, IReadOnlyList<string> Evidence, IReadOnlyList<string> UnverifiedEvidence, IReadOnlyList<string> KeyTerms);

public sealed record CandidateJobComparison(
    IReadOnlyList<RequirementMatch> Matches,
    IReadOnlyList<string> TopicsToStudy,
    IReadOnlyList<string> Gaps)
{
    public IEnumerable<RequirementMatch> Strong => Matches.Where(m => m.Strength == MatchStrength.Strong);
    public IEnumerable<RequirementMatch> Partial => Matches.Where(m => m.Strength == MatchStrength.Partial);
    public IEnumerable<RequirementMatch> Missing => Matches.Where(m => m.Strength == MatchStrength.Missing);

    public const string Disclaimer = "Automatic keyword comparison against approved profile facts and verified projects only. It does not judge suitability, and it never adds experience you have not confirmed.";
}

/// <summary>
/// Compares job requirements with the candidate's <b>approved</b> facts and <b>verified</b> projects using
/// the same tokenizer and bilingual terminology as retrieval. Unverified data is reported separately as
/// "needs confirmation" and never counted as a match. Deterministic; no AI call.
/// </summary>
public static class CandidateJobComparer
{
    private static readonly HashSet<string> Generic =
    [
        "experience", "year", "strong", "knowledge", "understanding", "ability", "skill", "good", "excellent", "proficiency", "proficient", "familiarity",
        "familiar", "working", "work", "game", "games", "development", "developer", "develop", "plus", "including", "solid", "deep", "least", "team", "using",
        "required", "preferred", "must", "have", "bonus", "great", "professional", "modern", "related", "field", "similar", "other", "etc", "level",
    ];

    public static CandidateJobComparison Compare(IReadOnlyList<JobRequirement> requirements, IReadOnlyList<CandidateFact> facts, IReadOnlyList<ProjectRecord> projects, TechnicalTerminology? terminology = null)
    {
        var terms = terminology ?? TechnicalTerminology.Default;
        var approved = facts.Where(f => f.Status == VerificationStatus.Approved)
            .Select(f => (Label: $"{f.Category}: {f.EffectiveValue}", Text: $"{f.EffectiveValue} {f.Details}")).ToList();
        approved.AddRange(projects.Where(p => p.Status == VerificationStatus.Approved)
            .Select(p => (Label: $"Project: {p.Name}", Text: $"{p.Name} {p.Description} {p.Engine} {p.ProgrammingLanguage} {p.NetworkingFramework} {p.Responsibilities} {p.Architecture} {p.Challenges} {p.Solutions} {p.Performance}")));
        var unverified = facts.Where(f => f.Status == VerificationStatus.Unverified)
            .Select(f => (Label: $"{f.Category}: {f.EffectiveValue} (unverified)", Text: $"{f.EffectiveValue} {f.Details}")).ToList();
        unverified.AddRange(projects.Where(p => p.Status == VerificationStatus.Unverified)
            .Select(p => (Label: $"Project: {p.Name} (unverified)", Text: $"{p.Name} {p.Description} {p.Engine} {p.NetworkingFramework} {p.Responsibilities}")));

        var approvedTokens = approved.Select(a => (a.Label, Tokens: SearchText.Tokenize(a.Text, terms).ToHashSet())).ToList();
        var unverifiedTokens = unverified.Select(a => (a.Label, Tokens: SearchText.Tokenize(a.Text, terms).ToHashSet())).ToList();

        var matches = new List<RequirementMatch>();
        foreach (var req in requirements.Where(r => r.Status != VerificationStatus.Rejected))
        {
            var key = KeyTerms(req.Text, terms);
            if (key.Count == 0)
            {
                matches.Add(new RequirementMatch(req, MatchStrength.Missing, [], [], []));
                continue;
            }
            var best = approvedTokens.Select(a => (a.Label, Hit: key.Count(k => a.Tokens.Contains(k)))).Where(x => x.Hit > 0).OrderByDescending(x => x.Hit).ToList();
            var covered = key.Count(k => approvedTokens.Any(a => a.Tokens.Contains(k)));
            var ratio = (double)covered / key.Count;
            var strength = ratio >= 0.6 || (covered >= 2 && ratio >= 0.4) ? MatchStrength.Strong : covered > 0 ? MatchStrength.Partial : MatchStrength.Missing;
            var unverifiedHits = unverifiedTokens.Where(u => key.Any(k => u.Tokens.Contains(k))).Select(u => u.Label).Take(3).ToList();
            matches.Add(new RequirementMatch(req, strength, best.Take(3).Select(b => b.Label).ToList(), strength == MatchStrength.Strong ? [] : unverifiedHits, key.Select(k => Display(k, terms)).ToList()));
        }

        var study = matches.Where(m => m.Strength != MatchStrength.Strong && m.Requirement.Category is RequirementCategory.RequiredTechnical or RequirementCategory.PreferredTechnical or RequirementCategory.Multiplayer or RequirementCategory.Architecture)
            .SelectMany(m => terms.Find(m.Requirement.Text).Select(t => t.English))
            .Concat(matches.Where(m => m.Strength == MatchStrength.Missing).SelectMany(m => TechMentions.Detect(m.Requirement.Text).Frameworks))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(15).ToList();
        var gaps = matches.Where(m => m.Strength == MatchStrength.Missing && m.Requirement.Category != RequirementCategory.PreferredTechnical)
            .Select(m => m.Requirement.Text).Take(10).ToList();
        return new CandidateJobComparison(matches, study, gaps);
    }

    /// <summary>Distinctive tokens of a requirement: technical terms (tags), framework / engine names and non-generic words.</summary>
    private static List<string> KeyTerms(string text, TechnicalTerminology terms)
    {
        var tokens = SearchText.Tokenize(text, terms);
        var tags = tokens.Where(t => t.StartsWith("zt", StringComparison.Ordinal)).ToList();
        var words = tokens.Where(t => !t.StartsWith("zt", StringComparison.Ordinal) && !Generic.Contains(t) && !t.All(char.IsDigit) && t.Length > 1).Distinct().ToList();
        // When technical terms were recognized, the words that formed them are redundant.
        var termWords = terms.Find(text).SelectMany(e => SearchText.Tokenize(e.English, includeTags: false)).ToHashSet();
        return tags.Concat(words.Where(w => !termWords.Contains(w))).Distinct().Take(8).ToList();
    }

    private static string Display(string token, TechnicalTerminology terms) =>
        token.StartsWith("zt", StringComparison.Ordinal) ? terms.Entries.FirstOrDefault(e => e.Tag == token)?.English ?? token : token;
}
