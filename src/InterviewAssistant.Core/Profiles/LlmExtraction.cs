using System.Text.RegularExpressions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Profiles;

public sealed record LlmExtractionResult<T>(IReadOnlyList<T> Items, int Discarded, string? Error, string Provider);

/// <summary>
/// Optional AI-assisted extraction. Only runs when the user enabled it in Knowledge settings and confirmed
/// the provider that will receive the text (the UI does both). Output is validated against the source:
/// a resume fact whose quoted excerpt does not appear in the resume is discarded, so the model cannot add
/// experience. Everything returned is <see cref="VerificationStatus.Unverified"/> until reviewed.
/// </summary>
public static partial class LlmExtraction
{
    /// <summary>Upper bound of characters sent (the resume text is truncated, never the whole document collection).</summary>
    public const int MaxCharsSent = 12_000;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static async Task<LlmExtractionResult<CandidateFact>> ExtractResumeAsync(GenerationRunner runner, AppSettings settings, ExtractedDocument resume,
        string profileId, string documentId, DateTimeOffset now, CancellationToken ct)
    {
        if (!settings.Knowledge.AllowLlmExtraction) throw new InvalidOperationException("AI extraction is disabled in Knowledge settings.");
        var text = resume.FullText;
        if (text.Length > MaxCharsSent) text = text[..MaxCharsSent];
        var system = StructuredTasks.SystemPrompt(StructuredTaskNames.ResumeExtraction,
            """
            Extract structured facts from the resume in the reference block. Only extract what is explicitly written.
            For every fact include "excerpt": a short exact quote (copied verbatim) from the resume that states it.
            Do not infer, embellish, merge or complete anything. Skip anything you are unsure about.
            Categories: summary, skill, programming_language, engine, networking_framework, tool, employment, education, certification, spoken_language, achievement, expertise, other.
            For employment use value "Title at Organisation (dates)" and put responsibilities in details.
            """,
            """{"facts":[{"category":"employment","value":"...","details":"...","excerpt":"..."}]}""");
        var user = "Resume text:\n" + StructuredTasks.Fence("resume", text);
        var (result, output) = await StructuredTasks.RunAsync(runner, settings, LlmTask.DocumentExtraction, system, user, ct, 2500).ConfigureAwait(false);
        var provider = result.Profile is { } p ? $"{p.Name} ({p.Model})" : "";
        if (result.Outcome != GenerationOutcome.Completed) return new([], 0, result.Error ?? "Extraction did not complete.", provider);
        var parsed = StructuredTasks.Parse<ResumeExtractionJson>(output);
        if (parsed?.Facts is null) return new([], 0, "The AI response was not valid JSON; nothing was extracted.", provider);

        var haystack = Squash(resume.FullText);
        var facts = new List<CandidateFact>();
        var discarded = 0;
        foreach (var f in parsed.Facts)
        {
            var value = (f.Value ?? "").Trim();
            var excerpt = (f.Excerpt ?? "").Trim();
            // Anti-fabrication check: the quoted evidence (or the value itself) must occur in the resume.
            var evidence = excerpt.Length >= 3 ? excerpt : value;
            if (value.Length < 2 || evidence.Length < 2 || !haystack.Contains(Squash(evidence), StringComparison.OrdinalIgnoreCase))
            {
                discarded++;
                continue;
            }
            facts.Add(new CandidateFact
            {
                Id = Guid.NewGuid().ToString("N"), ProfileId = profileId, Category = ParseCategory(f.Category), Value = value.Length > 400 ? value[..400] : value,
                Details = (f.Details ?? "").Trim(), Source = $"resume-llm:{documentId}", SourceExcerpt = evidence.Length > 300 ? evidence[..300] : evidence,
                Status = VerificationStatus.Unverified, UpdatedUtc = now,
            });
        }
        return new(facts, discarded, null, provider);
    }

    public static async Task<LlmExtractionResult<JobRequirement>> ExtractRequirementsAsync(GenerationRunner runner, AppSettings settings, string jobDescription, string jobId, CancellationToken ct)
    {
        if (!settings.Knowledge.AllowLlmExtraction) throw new InvalidOperationException("AI extraction is disabled in Knowledge settings.");
        var text = jobDescription.Length > MaxCharsSent ? jobDescription[..MaxCharsSent] : jobDescription;
        var system = StructuredTasks.SystemPrompt(StructuredTaskNames.JobExtraction,
            """
            Extract the requirements stated in the job description in the reference block, each as a short phrase close to the original wording.
            Categories: required_technical, preferred_technical, experience, architecture, multiplayer, communication, leadership.
            Do not add requirements that are not written there.
            """,
            """{"requirements":[{"category":"required_technical","text":"..."}]}""");
        var (result, output) = await StructuredTasks.RunAsync(runner, settings, LlmTask.DocumentExtraction, system, "Job description:\n" + StructuredTasks.Fence("job_description", text), ct).ConfigureAwait(false);
        var provider = result.Profile is { } p ? $"{p.Name} ({p.Model})" : "";
        if (result.Outcome != GenerationOutcome.Completed) return new([], 0, result.Error ?? "Extraction did not complete.", provider);
        var parsed = StructuredTasks.Parse<JobExtractionJson>(output);
        if (parsed?.Requirements is null) return new([], 0, "The AI response was not valid JSON; nothing was extracted.", provider);

        var source = SearchText.Tokenize(jobDescription, includeTags: false).ToHashSet();
        var list = new List<JobRequirement>();
        var discarded = 0;
        foreach (var r in parsed.Requirements)
        {
            var t = (r.Text ?? "").Trim();
            var tokens = SearchText.Tokenize(t, includeTags: false);
            // Requirements must be grounded in the posting: most of their words must occur in it.
            if (t.Length < 3 || tokens.Count == 0 || tokens.Count(source.Contains) < Math.Ceiling(tokens.Count * 0.6))
            {
                discarded++;
                continue;
            }
            list.Add(new JobRequirement { Id = Guid.NewGuid().ToString("N"), JobId = jobId, Category = ParseRequirement(r.Category, t), Text = t, Status = VerificationStatus.Unverified, Source = "llm" });
        }
        return new(list, discarded, null, provider);
    }

    private static string Squash(string s) => Spaces().Replace(s, " ").Trim();

    internal static FactCategory ParseCategory(string? c) => (c ?? "").Replace("_", "").ToLowerInvariant() switch
    {
        "summary" => FactCategory.Summary,
        "skill" => FactCategory.Skill,
        "programminglanguage" => FactCategory.ProgrammingLanguage,
        "engine" => FactCategory.Engine,
        "networkingframework" => FactCategory.NetworkingFramework,
        "tool" => FactCategory.Tool,
        "employment" => FactCategory.Employment,
        "education" => FactCategory.Education,
        "certification" => FactCategory.Certification,
        "spokenlanguage" => FactCategory.SpokenLanguage,
        "achievement" => FactCategory.Achievement,
        "expertise" => FactCategory.Expertise,
        _ => FactCategory.Other,
    };

    internal static RequirementCategory ParseRequirement(string? c, string text) => (c ?? "").Replace("_", "").ToLowerInvariant() switch
    {
        "requiredtechnical" => RequirementCategory.RequiredTechnical,
        "preferredtechnical" => RequirementCategory.PreferredTechnical,
        "experience" => RequirementCategory.Experience,
        "architecture" => RequirementCategory.Architecture,
        "multiplayer" => RequirementCategory.Multiplayer,
        "communication" => RequirementCategory.Communication,
        "leadership" => RequirementCategory.Leadership,
        _ => JobRequirementExtractor.Categorize(text, preferred: false),
    };
}
