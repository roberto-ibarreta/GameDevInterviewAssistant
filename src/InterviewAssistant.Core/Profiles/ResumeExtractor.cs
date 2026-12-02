using System.Text.RegularExpressions;
using InterviewAssistant.Core.Knowledge;

namespace InterviewAssistant.Core.Profiles;

/// <summary>
/// Local, deterministic resume parsing. Produces <see cref="VerificationStatus.Unverified"/> facts with the
/// excerpt they came from; nothing is used as personal experience until the candidate approves it.
/// Recognizes English and Chinese section headings, date ranges, known languages / engines / frameworks /
/// tools, education, certifications and spoken languages. It never guesses missing information.
/// </summary>
public static partial class ResumeExtractor
{
    public static readonly IReadOnlyList<string> ProgrammingLanguages =
        ["C#", "C++", "C", "Python", "GDScript", "Java", "JavaScript", "TypeScript", "Lua", "Go", "Rust", "Kotlin", "Swift", "HLSL", "GLSL", "SQL", "Objective-C"];
    public static readonly IReadOnlyList<string> Engines = ["Unity", "Godot", "Unreal Engine", "Unreal", "Cocos", "GameMaker", "Bevy", "MonoGame", "Stride"];
    public static readonly IReadOnlyList<string> Tools =
        ["Git", "Perforce", "Plastic SCM", "Unity Version Control", "Jira", "Confluence", "Rider", "Visual Studio", "VS Code", "Blender", "Maya", "Docker", "Kubernetes",
         "Jenkins", "GitHub Actions", "TeamCity", "Azure", "AWS", "PlayFab", "Firebase", "Steamworks", "Addressables", "DOTS", "ECS", "Burst", "Zenject", "VContainer",
         "Photon", "Mirror", "FishNet", "Netcode for GameObjects", "Netcode for Entities", "Unity Netcode", "Nakama", "Steam", "Epic Online Services", "Wwise", "FMOD",
         "Shader Graph", "URP", "HDRP", "Profiler", "RenderDoc"];
    private static readonly string[] SpokenLanguages = ["English", "Mandarin", "Chinese", "Cantonese", "Japanese", "Korean", "Spanish", "French", "German", "Russian", "Portuguese", "Vietnamese", "Thai", "Indonesian", "Malay", "普通话", "英语", "粤语", "日语"];

    private enum Section { Unknown, Summary, Experience, Education, Skills, Projects, Certifications, Languages, Achievements }

    private static readonly (Section Section, string[] Cues)[] SectionCues =
    [
        (Section.Summary, ["summary", "profile", "about me", "objective", "个人简介", "自我评价", "个人总结"]),
        (Section.Experience, ["experience", "employment", "work history", "professional experience", "career", "工作经历", "工作经验", "职业经历"]),
        (Section.Education, ["education", "academic", "教育背景", "教育经历", "学历"]),
        (Section.Skills, ["skills", "technical skills", "technologies", "tech stack", "competencies", "专业技能", "技能", "技术栈"]),
        (Section.Projects, ["projects", "project experience", "portfolio", "shipped titles", "项目经验", "项目经历", "作品"]),
        (Section.Certifications, ["certifications", "certificates", "licenses", "证书", "资格证书"]),
        (Section.Languages, ["languages", "language skills", "语言能力", "语言"]),
        (Section.Achievements, ["achievements", "awards", "accomplishments", "honors", "获奖", "荣誉"]),
    ];

    [GeneratedRegex(@"(?i)((19|20)\d{2}(\s*[./\-年]\s*\d{1,2}\s*月?)?|(jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*\.?\s+(19|20)\d{2})\s*(-|–|—|to|至|~)\s*((19|20)\d{2}(\s*[./\-年]\s*\d{1,2}\s*月?)?|(jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*\.?\s+(19|20)\d{2}|present|current|now|today|至今|现在|今)")]
    private static partial Regex DateRange();

    [GeneratedRegex(@"(?i)(\d{1,2})\+?\s*(years?|yrs?)\b|(\d{1,2})\s*年(以上)?(工作)?经验")]
    private static partial Regex YearsOfExperience();

    [GeneratedRegex(@"^\s*([-•*·▪●◦]|\d+[.)])\s+")]
    private static partial Regex Bullet();

    public static IReadOnlyList<CandidateFact> Extract(ExtractedDocument resume, string profileId, string documentId, DateTimeOffset now)
    {
        var facts = new List<CandidateFact>();
        var source = $"resume:{documentId}";
        void Add(FactCategory cat, string value, string excerpt, string details = "")
        {
            value = value.Trim().Trim(',', ';', '.', '|');
            if (value.Length < 2 || value.Length > 400) return;
            if (facts.Any(f => f.Category == cat && f.Value.Equals(value, StringComparison.OrdinalIgnoreCase))) return;
            facts.Add(new CandidateFact
            {
                Id = Guid.NewGuid().ToString("N"), ProfileId = profileId, Category = cat, Value = value, Details = details,
                Source = source, SourceExcerpt = excerpt.Length > 300 ? excerpt[..300] + "…" : excerpt.Trim(),
                Status = VerificationStatus.Unverified, UpdatedUtc = now,
            });
        }

        // Markdown headings arrive as paths ("Name › Experience"): the last segment is the section name.
        var lines = resume.Sections.SelectMany(s => (s.Heading.Length > 0 ? new[] { s.Heading.Split('›')[^1].Trim() } : []).Concat(s.Text.Split('\n')))
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var full = string.Join("\n", lines);

        // Section-aware pass.
        var current = Section.Unknown;
        CandidateFact? currentJob = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (DetectSection(line) is { } heading)
            {
                current = heading;
                currentJob = null;
                continue;
            }
            switch (current)
            {
                case Section.Summary:
                    if (!facts.Any(f => f.Category == FactCategory.Summary)) Add(FactCategory.Summary, line, line);
                    break;
                case Section.Experience:
                {
                    var range = DateRange().Match(line);
                    if (range.Success)
                    {
                        // "Senior Gameplay Programmer, Studio X  2019 – Present" (or the title on the previous line).
                        var title = line.Replace(range.Value, "").Trim(' ', '|', ',', '-', '–', '—', '(', ')');
                        if (title.Length < 3 && i > 0 && DetectSection(lines[i - 1]) is null) title = lines[i - 1];
                        Add(FactCategory.Employment, $"{title} ({Normalize(range.Value)})", line);
                        currentJob = facts[^1].Category == FactCategory.Employment ? facts[^1] : null;
                    }
                    else if (currentJob is not null && Bullet().IsMatch(line))
                    {
                        var idx = facts.IndexOf(currentJob);
                        var bullet = "- " + Bullet().Replace(line, "");
                        currentJob = currentJob with { Details = currentJob.Details.Length == 0 ? bullet : currentJob.Details + "\n" + bullet };
                        facts[idx] = currentJob;
                    }
                    break;
                }
                case Section.Education:
                    if (line.Length >= 6) Add(FactCategory.Education, line, line);
                    break;
                case Section.Certifications:
                    Add(FactCategory.Certification, Bullet().Replace(line, ""), line);
                    break;
                case Section.Achievements:
                    Add(FactCategory.Achievement, Bullet().Replace(line, ""), line);
                    break;
                case Section.Languages:
                    foreach (var lang in SpokenLanguages.Where(l => line.Contains(l, StringComparison.OrdinalIgnoreCase)))
                        Add(FactCategory.SpokenLanguage, LanguageWithLevel(line, lang), line);
                    break;
                case Section.Skills:
                    foreach (var part in Regex.Split(Bullet().Replace(line, ""), @"[,;，、|/]| and "))
                    {
                        var skill = part.Split(':').Last().Trim();
                        if (skill.Length is >= 2 and <= 40 && !Known(skill)) Add(FactCategory.Skill, skill, line);
                    }
                    break;
            }
        }

        // Whole-document pass for known technologies (with the line they appear on as evidence).
        foreach (var lang in ProgrammingLanguages)
            if (FindLine(lines, lang) is { } l) Add(FactCategory.ProgrammingLanguage, lang, l);
        foreach (var engine in Engines.Where(e => e != "Unreal"))
            if (FindLine(lines, engine) is { } l) Add(FactCategory.Engine, engine, l);
        if (FindLine(lines, "Unreal") is { } ul && !facts.Any(f => f.Value == "Unreal Engine")) Add(FactCategory.Engine, "Unreal Engine", ul);
        foreach (var (name, _, aliases) in TechMentions.Frameworks)
            if (aliases.Concat([name]).Select(a => FindLine(lines, a, caseSensitiveShortWords: true)).FirstOrDefault(x => x is not null) is { } fl)
                Add(FactCategory.NetworkingFramework, name, fl);
        if (FindLine(lines, "Photon") is { } pl && !facts.Any(f => f.Category == FactCategory.NetworkingFramework && f.Value.StartsWith("Photon", StringComparison.Ordinal)))
            Add(FactCategory.NetworkingFramework, "Photon", pl);
        foreach (var tool in Tools.Where(t => !TechMentions.Frameworks.Any(f => f.Name == t) && t is not "Photon" and not "Mirror" and not "FishNet"))
            if (FindLine(lines, tool) is { } l) Add(FactCategory.Tool, tool, l);
        if (!facts.Any(f => f.Category == FactCategory.SpokenLanguage))
            foreach (var lang in SpokenLanguages.Where(l => Regex.IsMatch(full, $@"\b{Regex.Escape(l)}\b\s*[:(\-–]\s*(native|fluent|professional|conversational|basic|母语|流利)", RegexOptions.IgnoreCase)))
                Add(FactCategory.SpokenLanguage, lang, FindLine(lines, lang) ?? lang);

        var years = YearsOfExperience().Match(full);
        if (years.Success)
            Add(FactCategory.Expertise, $"{(years.Groups[1].Success ? years.Groups[1].Value : years.Groups[3].Value)}+ years of experience (as stated in the resume)", FindLine(lines, years.Value) ?? years.Value);
        return facts;
    }

    /// <summary>Stated years of experience, when the resume states it.</summary>
    public static int? StatedYears(IReadOnlyList<CandidateFact> facts)
    {
        var f = facts.FirstOrDefault(x => x.Category == FactCategory.Expertise && x.Value.Contains("years of experience", StringComparison.Ordinal));
        return f is not null && int.TryParse(f.Value.Split('+')[0], out var y) ? y : null;
    }

    private static Section? DetectSection(string line)
    {
        var l = line.Trim().TrimEnd(':', '：').Trim('#', ' ', '*').ToLowerInvariant();
        if (l.Length > 40) return null;
        foreach (var (section, cues) in SectionCues)
            if (cues.Any(c => l == c || (l.StartsWith(c, StringComparison.Ordinal) && l.Length <= c.Length + 12)))
                return section;
        return null;
    }

    private static bool Known(string skill) =>
        ProgrammingLanguages.Concat(Engines).Concat(Tools).Any(k => k.Equals(skill, StringComparison.OrdinalIgnoreCase));

    private static string? FindLine(IReadOnlyList<string> lines, string term, bool caseSensitiveShortWords = false)
    {
        var pattern = term switch
        {
            "C#" => @"(?<![A-Za-z])C#",
            "C++" => @"(?<![A-Za-z])C\+\+",
            "C" => @"(?<![A-Za-z#+.])C(?![A-Za-z#+])(?=\s*[,/;|)]|\s+(and|or|programming)\b)",
            "Go" => @"(?<![A-Za-z])Go(lang)?(?=\s*[,/;|)])",
            _ => @"(?<![A-Za-z0-9])" + Regex.Escape(term) + @"(?![A-Za-z0-9])",
        };
        var options = term is "C" or "Go" || (caseSensitiveShortWords && term.Length <= 8) ? RegexOptions.None : RegexOptions.IgnoreCase;
        if (term is "mirror" or "fusion" or "quantum") options = RegexOptions.None;
        return lines.FirstOrDefault(l => Regex.IsMatch(l, pattern, options));
    }

    private static string LanguageWithLevel(string line, string lang)
    {
        var m = Regex.Match(line, Regex.Escape(lang) + @"\s*[:(\-–]\s*([A-Za-z一-鿿 ]{2,20})", RegexOptions.IgnoreCase);
        return m.Success ? $"{lang} ({m.Groups[1].Value.Trim().TrimEnd(')')})" : lang;
    }

    private static string Normalize(string range) => Regex.Replace(range, @"\s+", " ").Trim();
}
