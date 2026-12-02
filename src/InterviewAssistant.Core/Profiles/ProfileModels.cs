namespace InterviewAssistant.Core.Profiles;

public enum VerificationStatus { Unverified = 0, Approved = 1, Rejected = 2 }

public enum FactCategory
{
    Summary = 0,
    Skill = 1,
    ProgrammingLanguage = 2,
    Engine = 3,
    NetworkingFramework = 4,
    Tool = 5,
    Employment = 6,
    Education = 7,
    Certification = 8,
    SpokenLanguage = 9,
    Achievement = 10,
    Expertise = 11,
    ImprovementArea = 12,
    Other = 13,
}

/// <summary>A named candidate profile (e.g. "Unity gameplay" vs "Network engineer"), all based on real experience.</summary>
public sealed record CandidateProfileRecord
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string ProfessionalTitle { get; init; } = "";
    public string Summary { get; init; } = "";
    public int? YearsOfExperience { get; init; }
    public string PreferredInterviewLanguage { get; init; } = "English";
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }
}

/// <summary>
/// One structured fact about the candidate with provenance. Only <see cref="VerificationStatus.Approved"/>
/// facts may be presented as personal experience in generated answers.
/// </summary>
public sealed record CandidateFact
{
    public required string Id { get; init; }
    public required string ProfileId { get; init; }
    public FactCategory Category { get; init; }
    /// <summary>Extracted or entered value, e.g. "C#", "Senior Gameplay Programmer at Studio X".</summary>
    public required string Value { get; init; }
    /// <summary>Structured details for employment / education (organisation, title, dates, responsibilities).</summary>
    public string Details { get; init; } = "";
    /// <summary>"manual", "resume:&lt;document id&gt;", "resume-llm:&lt;document id&gt;", "project:&lt;id&gt;", "settings-migration".</summary>
    public string Source { get; init; } = "manual";
    /// <summary>The original text the value was extracted from (for review).</summary>
    public string SourceExcerpt { get; init; } = "";
    public VerificationStatus Status { get; init; }
    /// <summary>User correction; replaces <see cref="Value"/> when set.</summary>
    public string? Correction { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }

    public string EffectiveValue => string.IsNullOrWhiteSpace(Correction) ? Value : Correction!;
}

/// <summary>A project the candidate worked on. Imported data is a draft until the candidate verifies it.</summary>
public sealed record ProjectRecord
{
    public required string Id { get; init; }
    public required string ProfileId { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string Period { get; init; } = "";
    public string Genre { get; init; } = "";
    public string Engine { get; init; } = "";
    public string EngineVersion { get; init; } = "";
    public string ProgrammingLanguage { get; init; } = "";
    public string NetworkingFramework { get; init; } = "";
    public string Platforms { get; init; } = "";
    public string TeamSize { get; init; } = "";
    /// <summary>What the candidate personally did. Never inferred from imported files without verification.</summary>
    public string Responsibilities { get; init; } = "";
    public string Architecture { get; init; } = "";
    public string Challenges { get; init; } = "";
    public string Solutions { get; init; } = "";
    public string Performance { get; init; } = "";
    public string Testing { get; init; } = "";
    public string Results { get; init; } = "";
    public string Lessons { get; init; } = "";
    public string RelevantFiles { get; init; } = "";
    public string SourceReferences { get; init; } = "";
    public VerificationStatus Status { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }
}

public interface ICandidateProfileRepository
{
    Task<IReadOnlyList<CandidateProfileRecord>> ListAsync(CancellationToken ct = default);
    Task<CandidateProfileRecord?> GetAsync(string id, CancellationToken ct = default);
    Task UpsertAsync(CandidateProfileRecord profile, CancellationToken ct = default);
    /// <summary>Deletes the profile with all its facts and projects (no copies are left behind).</summary>
    Task DeleteAsync(string id, CancellationToken ct = default);
    Task<CandidateProfileRecord> DuplicateAsync(string id, string newName, CancellationToken ct = default);

    Task<IReadOnlyList<CandidateFact>> GetFactsAsync(string profileId, CancellationToken ct = default);
    Task UpsertFactAsync(CandidateFact fact, CancellationToken ct = default);
    Task UpsertFactsAsync(IReadOnlyList<CandidateFact> facts, CancellationToken ct = default);
    Task DeleteFactAsync(string factId, CancellationToken ct = default);

    Task<IReadOnlyList<ProjectRecord>> GetProjectsAsync(string profileId, CancellationToken ct = default);
    Task UpsertProjectAsync(ProjectRecord project, CancellationToken ct = default);
    Task DeleteProjectAsync(string projectId, CancellationToken ct = default);
}

public enum RequirementCategory
{
    RequiredTechnical = 0,
    PreferredTechnical = 1,
    Experience = 2,
    Architecture = 3,
    Multiplayer = 4,
    Communication = 5,
    Leadership = 6,
}

public sealed record JobProfile
{
    public required string Id { get; init; }
    public string CompanyName { get; init; } = "";
    public required string PositionTitle { get; init; }
    public string Seniority { get; init; } = "";
    public string JobDescription { get; init; } = "";
    public string Engine { get; init; } = "";
    public string EngineVersion { get; init; } = "";
    public string NetworkingTechnology { get; init; } = "";
    public string Responsibilities { get; init; } = "";
    public string InterviewFormat { get; init; } = "";
    public string InterviewLanguage { get; init; } = "English";
    public int? InterviewDurationMinutes { get; init; }
    public string CompanyNotes { get; init; } = "";
    public string PreparationNotes { get; init; } = "";
    public string? CandidateProfileId { get; init; }
    public string? PromptProfileId { get; init; }
    /// <summary>Knowledge collections used when this job is active (empty = all enabled collections).</summary>
    public IReadOnlyList<string> CollectionIds { get; init; } = [];
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }

    public string DisplayName => string.IsNullOrWhiteSpace(CompanyName) ? PositionTitle : $"{PositionTitle} — {CompanyName}";
}

public sealed record JobRequirement
{
    public required string Id { get; init; }
    public required string JobId { get; init; }
    public RequirementCategory Category { get; init; }
    public required string Text { get; init; }
    public VerificationStatus Status { get; init; }
    /// <summary>"manual", "heuristic", "llm".</summary>
    public string Source { get; init; } = "manual";
}

public interface IJobProfileRepository
{
    Task<IReadOnlyList<JobProfile>> ListAsync(CancellationToken ct = default);
    Task<JobProfile?> GetAsync(string id, CancellationToken ct = default);
    Task UpsertAsync(JobProfile job, CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<JobRequirement>> GetRequirementsAsync(string jobId, CancellationToken ct = default);
    Task ReplaceRequirementsAsync(string jobId, IReadOnlyList<JobRequirement> requirements, CancellationToken ct = default);
    Task UpsertRequirementAsync(JobRequirement requirement, CancellationToken ct = default);
}
