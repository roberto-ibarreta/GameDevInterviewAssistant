using System.Text;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Profiles;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Mock;

public sealed record PreparationInput
{
    public CandidateProfileRecord? Candidate { get; init; }
    public IReadOnlyList<CandidateFact> Facts { get; init; } = [];
    public IReadOnlyList<ProjectRecord> Projects { get; init; } = [];
    public JobProfile? Job { get; init; }
    public IReadOnlyList<JobRequirement> Requirements { get; init; } = [];
    public string Language { get; init; } = "English";
    public string Seniority { get; init; } = "";
    /// <summary>Knowledge collections to ground the study plan (null = enabled / job collections).</summary>
    public IReadOnlyCollection<string>? CollectionIds { get; init; }
}

/// <summary>
/// Interview preparation report. Sections are either computed locally from verified data
/// (<see cref="ReportSectionKind.VerifiedFacts"/>, <see cref="ReportSectionKind.Analysis"/>) or written by the
/// AI provider (<see cref="ReportSectionKind.AiRecommendation"/>), and the kind is shown next to every section.
/// Each section can be regenerated on its own.
/// </summary>
public sealed class PreparationReportGenerator(GenerationRunner runner, IPinyinService pinyin, IKnowledgeContextBuilder? knowledge = null, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public static readonly IReadOnlyList<(string Key, string Title, ReportSectionKind Kind)> Sections =
    [
        ("candidate", "Your verified background", ReportSectionKind.VerifiedFacts),
        ("job", "Role summary", ReportSectionKind.Analysis),
        ("fit", "Requirements vs. your verified experience", ReportSectionKind.Analysis),
        ("likely-questions", "Likely interview questions", ReportSectionKind.AiRecommendation),
        ("talking-points", "Talking points from your verified experience", ReportSectionKind.AiRecommendation),
        ("study-plan", "Study plan", ReportSectionKind.AiRecommendation),
        ("vocabulary", "Mandarin technical vocabulary (with Pinyin)", ReportSectionKind.Analysis),
        ("questions-to-ask", "Questions to ask the interviewer", ReportSectionKind.AiRecommendation),
    ];

    public async Task<PreparationReport> GenerateAsync(PreparationInput input, AppSettings settings, IProgress<string>? progress, CancellationToken ct)
    {
        var title = input.Job is { } j ? $"Preparation: {j.DisplayName}" : "Interview preparation";
        var report = new PreparationReport
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = title,
            CandidateProfileId = input.Candidate?.Id,
            JobProfileId = input.Job?.Id,
            Language = input.Language,
            Seniority = input.Seniority,
            CreatedUtc = _time.GetUtcNow(),
        };
        var sections = new List<PreparationSection>();
        foreach (var (key, _, _) in Sections)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(key);
            sections.Add(await GenerateSectionAsync(key, input, settings, ct).ConfigureAwait(false));
        }
        return report with { Sections = sections, UpdatedUtc = _time.GetUtcNow() };
    }

    public async Task<PreparationReport> RegenerateSectionAsync(PreparationReport report, string key, PreparationInput input, AppSettings settings, CancellationToken ct)
    {
        var section = await GenerateSectionAsync(key, input, settings, ct).ConfigureAwait(false);
        var list = report.Sections.ToList();
        var idx = list.FindIndex(s => s.Key == key);
        if (idx >= 0) list[idx] = section; else list.Add(section);
        return report with { Sections = list, UpdatedUtc = _time.GetUtcNow() };
    }

    public async Task<PreparationSection> GenerateSectionAsync(string key, PreparationInput input, AppSettings settings, CancellationToken ct)
    {
        var (_, title, kind) = Sections.First(s => s.Key == key);
        var now = _time.GetUtcNow();
        string content;
        var generatedBy = "Computed locally from your profile and the job";
        switch (key)
        {
            case "candidate":
                content = CandidateSection(input);
                break;
            case "job":
                content = JobSection(input);
                break;
            case "fit":
                content = FitSection(input);
                break;
            case "vocabulary":
                content = VocabularySection(input, settings);
                break;
            default:
                (content, generatedBy) = await AiSectionAsync(key, input, settings, ct).ConfigureAwait(false);
                break;
        }
        return new PreparationSection(key, title, content, kind, generatedBy, now);
    }

    private static string CandidateSection(PreparationInput input)
    {
        if (input.Candidate is null) return "No candidate profile selected.";
        var approved = input.Facts.Where(f => f.Status == VerificationStatus.Approved).ToList();
        var projects = input.Projects.Where(p => p.Status == VerificationStatus.Approved).ToList();
        if (approved.Count == 0 && projects.Count == 0)
            return "No approved facts or verified projects yet. Review your profile so the assistant can use your real experience.";
        var p = CandidateProjection.ToPromptProfile(input.Candidate, input.Facts, input.Projects);
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(p.Headline)) sb.AppendLine(p.Headline).AppendLine();
        if (!string.IsNullOrWhiteSpace(p.VerifiedExperience)) sb.AppendLine(p.VerifiedExperience).AppendLine();
        if (!string.IsNullOrWhiteSpace(p.Skills)) sb.AppendLine(p.Skills).AppendLine();
        if (!string.IsNullOrWhiteSpace(p.Projects)) sb.AppendLine("Projects:").AppendLine(p.Projects);
        var pending = input.Facts.Count(f => f.Status == VerificationStatus.Unverified);
        if (pending > 0) sb.AppendLine().AppendLine($"{pending} extracted fact(s) are still unverified and are not used.");
        return sb.ToString().Trim();
    }

    private static string JobSection(PreparationInput input)
    {
        if (input.Job is null) return "No job profile selected.";
        var sb = new StringBuilder(MockInterviewEngine.JobSummary(input.Job with { JobDescription = "" }));
        foreach (var group in input.Requirements.Where(r => r.Status != VerificationStatus.Rejected).GroupBy(r => r.Category).OrderBy(g => g.Key))
        {
            sb.AppendLine().AppendLine(group.Key switch
            {
                RequirementCategory.RequiredTechnical => "Required technical skills:",
                RequirementCategory.PreferredTechnical => "Preferred technical skills:",
                RequirementCategory.Experience => "Experience:",
                RequirementCategory.Architecture => "Architecture:",
                RequirementCategory.Multiplayer => "Multiplayer:",
                RequirementCategory.Communication => "Communication:",
                _ => "Leadership:",
            });
            foreach (var r in group) sb.AppendLine("- " + r.Text);
        }
        if (input.Requirements.Count == 0) sb.AppendLine().AppendLine("No requirements extracted yet: use \"Extract requirements\" on the Job Profiles page.");
        return sb.ToString().Trim();
    }

    private static string FitSection(PreparationInput input)
    {
        if (input.Job is null || input.Requirements.Count == 0) return "Select a job profile with requirements to compare.";
        var cmp = CandidateJobComparer.Compare(input.Requirements, input.Facts, input.Projects);
        var sb = new StringBuilder();
        void List(string heading, IEnumerable<RequirementMatch> items, bool evidence)
        {
            var l = items.ToList();
            if (l.Count == 0) return;
            sb.AppendLine(heading);
            foreach (var m in l)
            {
                sb.Append("- ").Append(m.Requirement.Text);
                if (evidence && m.Evidence.Count > 0) sb.Append(" — evidence: ").Append(string.Join("; ", m.Evidence));
                if (m.UnverifiedEvidence.Count > 0) sb.Append(" — needs your confirmation: ").Append(string.Join("; ", m.UnverifiedEvidence));
                sb.AppendLine();
            }
            sb.AppendLine();
        }
        List("Strong matches:", cmp.Strong, true);
        List("Partial matches:", cmp.Partial, true);
        List("Not found in your verified experience:", cmp.Missing, false);
        if (cmp.TopicsToStudy.Count > 0) sb.AppendLine("Topics to study: " + string.Join(", ", cmp.TopicsToStudy)).AppendLine();
        sb.AppendLine(CandidateJobComparison.Disclaimer);
        return sb.ToString().Trim();
    }

    private string VocabularySection(PreparationInput input, AppSettings settings)
    {
        var text = $"{input.Job?.JobDescription}\n{input.Job?.Responsibilities}\n{input.Job?.NetworkingTechnology}\n{string.Join("\n", input.Requirements.Select(r => r.Text))}";
        var terms = TechnicalTerminology.Default.Find(text);
        if (terms.Count == 0) terms = TechnicalTerminology.Default.Entries.Where(e => e.Domain is "networking" or "csharp").Take(12).ToList();
        var sb = new StringBuilder();
        foreach (var t in terms.Take(30))
            sb.AppendLine($"- {t.English} — {t.Mandarin} ({pinyin.Render(pinyin.Convert(t.Mandarin), settings.Language.PinyinFormat)})");
        return sb.ToString().Trim();
    }

    private async Task<(string Content, string GeneratedBy)> AiSectionAsync(string key, PreparationInput input, AppSettings settings, CancellationToken ct)
    {
        var instruction = key switch
        {
            "likely-questions" => "List 10 likely interview questions for this role and seniority, grouped by topic, each with one line on what a strong answer covers.",
            "talking-points" => "Suggest 5-8 talking points the candidate can use. Use ONLY the verified candidate facts; for each, name the requirement it supports. If the verified facts do not cover a requirement, say so instead of inventing experience.",
            "study-plan" => "Write a prioritized study plan for the gaps and weak areas (topics, what to practice, and which reference snippets K1… are relevant). Do not claim the candidate lacks or has experience beyond the comparison given.",
            _ => "Suggest 6-8 thoughtful questions the candidate could ask the interviewer about the team, technology and role.",
        };
        var language = input.Language switch
        {
            "Mandarin" => "Write in Simplified Chinese, keeping common English technical terms.",
            "Both" => "Write in English, and add the Simplified Chinese version after each item.",
            _ => "Write in English.",
        };
        var system = StructuredTasks.SystemPrompt(StructuredTaskNames.PreparationSection,
            $"You help a candidate prepare for an interview. {instruction} {language} Use plain text with '-' bullets inside \"content\".",
            """{"content":"..."}""");
        var user = new StringBuilder();
        if (input.Job is not null) user.AppendLine("Job:").AppendLine(StructuredTasks.Fence("job", MockInterviewEngine.JobSummary(input.Job)));
        if (input.Requirements.Count > 0) user.AppendLine("Requirements:").AppendLine(StructuredTasks.Fence("requirements", string.Join("\n", input.Requirements.Select(r => $"- [{r.Category}] {r.Text}"))));
        if (input.Candidate is not null)
            user.AppendLine("Verified candidate facts (the only personal experience you may use):")
                .AppendLine(StructuredTasks.Fence("candidate_profile", MockInterviewEngine.CandidateSummary(CandidateProjection.ToPromptProfile(input.Candidate, input.Facts, input.Projects))));
        if (key == "study-plan" && input.Requirements.Count > 0)
            user.AppendLine("Comparison (computed locally):").AppendLine(StructuredTasks.Fence("comparison", FitSection(input)));
        if (!string.IsNullOrWhiteSpace(input.Seniority)) user.AppendLine($"Seniority: {Prompting.PromptComposer.Plain(input.Seniority)}");
        if (knowledge is not null && key is "study-plan" or "likely-questions" && input.Job is not null)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(2000);
                var kc = await knowledge.BuildAsync(new KnowledgeRequest
                {
                    Question = $"{input.Job.PositionTitle} {input.Job.Engine} {input.Job.NetworkingTechnology} {string.Join(" ", input.Requirements.Take(10).Select(r => r.Text))}",
                    Engine = string.IsNullOrWhiteSpace(input.Job.Engine) ? null : input.Job.Engine,
                    Framework = string.IsNullOrWhiteSpace(input.Job.NetworkingTechnology) ? null : input.Job.NetworkingTechnology,
                    CollectionIds = input.CollectionIds,
                    ActiveProfileId = input.Candidate?.Id,
                }, settings.Knowledge, timeout.Token).ConfigureAwait(false);
                if (kc.Snippets.Count > 0) user.AppendLine("Reference snippets:").AppendLine(StructuredTasks.Fence("retrieved_knowledge", MockInterviewEngine.FormatSnippets(kc)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Grounding is optional; the section is still generated.
            }
        }

        var (result, text) = await StructuredTasks.RunAsync(runner, settings, LlmTask.InterviewPreparation, system, user.ToString(), ct, 1500).ConfigureAwait(false);
        var by = result.Profile is { } p ? $"AI recommendation · {p.Name} ({p.Model})" : "AI recommendation";
        if (result.Outcome != GenerationOutcome.Completed) return ($"Not generated: {result.Error}", by);
        var json = StructuredTasks.Parse<SectionJson>(text);
        var content = json?.Content ?? text.Trim();
        return (string.IsNullOrWhiteSpace(content) ? "The AI provider returned no content." : content.Trim(), by);
    }
}
