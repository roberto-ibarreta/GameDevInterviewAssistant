using System.Text;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Profiles;

/// <summary>
/// Converts between the database candidate profile and the compact <see cref="CandidateProfile"/> used by
/// prompts. Only approved facts and verified projects are projected — unverified and rejected data never
/// reaches a prompt as personal experience.
/// </summary>
public static class CandidateProjection
{
    public const string MigrationSource = "settings-migration";

    public static CandidateProfile ToPromptProfile(CandidateProfileRecord profile, IReadOnlyList<CandidateFact> facts, IReadOnlyList<ProjectRecord> projects)
    {
        var approved = facts.Where(f => f.Status == VerificationStatus.Approved).ToList();
        string Join(params FactCategory[] cats) =>
            string.Join(", ", approved.Where(f => cats.Contains(f.Category)).Select(f => f.EffectiveValue).Distinct(StringComparer.OrdinalIgnoreCase));

        var experience = new StringBuilder();
        if (profile.YearsOfExperience is { } y) experience.AppendLine($"{y} years of professional experience.");
        if (approved.FirstOrDefault(f => f.Category == FactCategory.Summary) is { } summary) experience.AppendLine(summary.EffectiveValue);
        else if (!string.IsNullOrWhiteSpace(profile.Summary)) experience.AppendLine(profile.Summary.Trim());
        foreach (var job in approved.Where(f => f.Category == FactCategory.Employment))
            experience.AppendLine("- " + job.EffectiveValue + (string.IsNullOrWhiteSpace(job.Details) ? ""
                : ": " + string.Join("; ", job.Details.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(d => d.TrimStart('-', ' ')))));
        foreach (var f in approved.Where(f => f.Category is FactCategory.Achievement or FactCategory.Expertise or FactCategory.Education or FactCategory.Certification))
            experience.AppendLine($"- {f.Category}: {f.EffectiveValue}");

        var skills = new List<string>();
        void AddGroup(string label, string values) { if (values.Length > 0) skills.Add($"{label}: {values}"); }
        AddGroup("Languages", Join(FactCategory.ProgrammingLanguage));
        AddGroup("Engines", Join(FactCategory.Engine));
        AddGroup("Networking", Join(FactCategory.NetworkingFramework));
        AddGroup("Tools", Join(FactCategory.Tool));
        AddGroup("Skills", Join(FactCategory.Skill));
        AddGroup("Spoken languages", Join(FactCategory.SpokenLanguage));

        var projectText = new StringBuilder();
        foreach (var p in projects.Where(p => p.Status == VerificationStatus.Approved))
        {
            projectText.Append("- ").Append(p.Name);
            var meta = new[] { p.Genre, p.Engine, p.NetworkingFramework, p.Platforms, p.Period }.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            if (meta.Count > 0) projectText.Append(" (").Append(string.Join(", ", meta)).Append(')');
            if (!string.IsNullOrWhiteSpace(p.Responsibilities)) projectText.Append(". My part: ").Append(p.Responsibilities.Trim());
            if (!string.IsNullOrWhiteSpace(p.Challenges)) projectText.Append(". Challenge: ").Append(p.Challenges.Trim());
            if (!string.IsNullOrWhiteSpace(p.Solutions)) projectText.Append(". Solution: ").Append(p.Solutions.Trim());
            if (!string.IsNullOrWhiteSpace(p.Results)) projectText.Append(". Result: ").Append(p.Results.Trim());
            projectText.AppendLine();
        }

        return new CandidateProfile
        {
            DisplayName = profile.Name,
            Headline = profile.ProfessionalTitle,
            VerifiedExperience = experience.ToString().Trim(),
            Skills = string.Join("\n", skills),
            Projects = projectText.ToString().Trim(),
        };
    }

    /// <summary>
    /// One-time migration of the pre-M4 single settings profile into a database profile. The user wrote
    /// that text as their own verified profile, so it is migrated as approved facts with source
    /// "settings-migration" (visible and editable in the review list).
    /// </summary>
    public static (CandidateProfileRecord Profile, IReadOnlyList<CandidateFact> Facts) FromSettings(CandidateProfile p, DateTimeOffset now)
    {
        var id = Guid.NewGuid().ToString("N");
        var profile = new CandidateProfileRecord
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(p.DisplayName) ? "My profile" : p.DisplayName.Trim(),
            ProfessionalTitle = p.Headline.Trim(),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        var facts = new List<CandidateFact>();
        void Add(FactCategory cat, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            facts.Add(new CandidateFact { Id = Guid.NewGuid().ToString("N"), ProfileId = id, Category = cat, Value = value.Trim(), Source = MigrationSource, Status = VerificationStatus.Approved, UpdatedUtc = now });
        }
        Add(FactCategory.Summary, p.VerifiedExperience);
        foreach (var skill in p.Skills.Split([',', ';', '\n', '，', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase))
            Add(FactCategory.Skill, skill);
        foreach (var project in p.Projects.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            Add(FactCategory.Achievement, project.TrimStart('-', '•', '*', ' '));
        return (profile, facts);
    }

    public static bool IsEmpty(CandidateProfile p) =>
        string.IsNullOrWhiteSpace(p.DisplayName) && string.IsNullOrWhiteSpace(p.Headline) && string.IsNullOrWhiteSpace(p.VerifiedExperience)
        && string.IsNullOrWhiteSpace(p.Skills) && string.IsNullOrWhiteSpace(p.Projects);

    /// <summary>Export format (JSON) for one profile with its facts and projects.</summary>
    public sealed record ExportedProfile(int Format, CandidateProfileRecord Profile, IReadOnlyList<CandidateFact> Facts, IReadOnlyList<ProjectRecord> Projects);
}
