namespace InterviewAssistant.Core.Mock;

public enum MockInterviewMode { Text = 0, Voice = 1, Coaching = 2 }

public enum InterviewLanguage { English = 0, Mandarin = 1, Mixed = 2 }

public enum CoachingLanguage { English = 0, Mandarin = 1, Both = 2 }

public enum SeniorityLevel { Junior = 0, MidLevel = 1, Senior = 2, Lead = 3, Principal = 4 }

public enum MockSessionStatus { InProgress = 0, Completed = 1, Abandoned = 2 }

/// <summary>Kinds of help a candidate can ask for in coaching mode (each one is recorded as assistance).</summary>
public enum AssistanceKind { Hint = 0, KeyConcepts = 1, Clarification = 2, Example = 3, Simpler = 4, MoreDetailed = 5 }

public static class MockInterviewCatalog
{
    public static readonly IReadOnlyList<string> Roles =
    [
        "Unity Developer", "Senior Unity Developer", "Godot C# Developer", "Senior Godot Developer", "C# Developer",
        "Multiplayer Game Developer", "Network Gameplay Engineer", "Gameplay Programmer", "Game Systems Engineer",
        "Technical Lead",
    ];

    /// <summary>Question categories (stable keys).</summary>
    public static readonly IReadOnlyList<string> Categories =
    [
        "C# fundamentals", "Unity engine", "Godot engine", "Gameplay programming", "Multiplayer networking",
        "Software architecture", "Performance optimization", "Debugging", "System design", "Data structures & algorithms",
        "Testing", "Behavioral", "Project deep dive", "Coding exercise",
    ];

    public static readonly IReadOnlyList<int> Durations = [15, 30, 45, 60, 90];

    /// <summary>Roughly one main question per 5 minutes; follow-ups do not count.</summary>
    public static int QuestionCountFor(int minutes) => Math.Clamp(minutes / 5, 2, 20);

    public static readonly IReadOnlyList<string> ScoreDimensions =
    [
        "Technical accuracy", "Depth", "Problem solving", "Structure", "Communication", "Use of examples",
    ];
}

public sealed record MockInterviewConfig
{
    public string Role { get; init; } = "Unity Developer";
    public SeniorityLevel Level { get; init; } = SeniorityLevel.MidLevel;
    public IReadOnlyList<string> Categories { get; init; } = ["C# fundamentals", "Unity engine"];
    public int DurationMinutes { get; init; } = 30;
    public MockInterviewMode Mode { get; init; } = MockInterviewMode.Text;
    public InterviewLanguage InterviewLanguage { get; init; } = InterviewLanguage.English;
    public CoachingLanguage CoachingLanguage { get; init; } = CoachingLanguage.English;
    public bool ShowPinyin { get; init; } = true;
    /// <summary>Read questions aloud with the local Windows speech synthesizer (no audio leaves the PC).</summary>
    public bool SpeakQuestions { get; init; }
    public string? CandidateProfileId { get; init; }
    public string? JobProfileId { get; init; }
    /// <summary>Use the knowledge base to ground questions and model answers.</summary>
    public bool UseKnowledge { get; init; } = true;
    public string CustomRole { get; init; } = "";

    public string EffectiveRole => string.IsNullOrWhiteSpace(CustomRole) ? Role : CustomRole.Trim();
    public int PlannedQuestions => MockInterviewCatalog.QuestionCountFor(DurationMinutes);
}

public sealed record MockInterviewSession
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required MockInterviewConfig Config { get; init; }
    public DateTimeOffset StartedUtc { get; init; }
    public DateTimeOffset? EndedUtc { get; init; }
    public MockSessionStatus Status { get; init; }
    /// <summary>0–10 average of answered, evaluated turns; null when nothing was evaluated.</summary>
    public double? OverallScore { get; init; }
    public string Provider { get; init; } = "";
    public string Model { get; init; } = "";
    /// <summary>Final report, null until generated.</summary>
    public MockInterviewReport? Report { get; init; }
}

public sealed record MockQuestion
{
    public required string Category { get; init; }
    /// <summary>1 (easiest) … 5 (hardest).</summary>
    public int Difficulty { get; init; } = 2;
    public required string English { get; init; }
    public string Mandarin { get; init; } = "";
    public string Pinyin { get; init; } = "";
    public bool IsFollowUp { get; init; }
    /// <summary>Coding exercise statement (no code is executed).</summary>
    public bool IsCodingExercise { get; init; }
    /// <summary>Knowledge citations used to write the question ("K1"…), for the source panel.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];
}

public sealed record MockTurn
{
    public long Id { get; init; }
    public required string SessionId { get; init; }
    public int Sequence { get; init; }
    public required MockQuestion Question { get; init; }
    public string Answer { get; init; } = "";
    /// <summary>"typed" or "voice".</summary>
    public string AnswerSource { get; init; } = "typed";
    /// <summary>Average transcription confidence for voice answers (null when unknown).</summary>
    public double? TranscriptConfidence { get; init; }
    public IReadOnlyList<AssistanceKind> AssistanceUsed { get; init; } = [];
    public bool Skipped { get; init; }
    public DateTimeOffset AskedUtc { get; init; }
    public DateTimeOffset? AnsweredUtc { get; init; }
    public TurnEvaluation? Evaluation { get; init; }
}

public sealed record DimensionScore(string Dimension, double Score, string Evidence);

/// <summary>AI-assisted practice assessment of one answer. Never a hiring decision.</summary>
public sealed record TurnEvaluation
{
    public IReadOnlyList<DimensionScore> Scores { get; init; } = [];
    public double Overall { get; init; }
    public IReadOnlyList<string> Strengths { get; init; } = [];
    public IReadOnlyList<string> Improvements { get; init; } = [];
    public IReadOnlyList<string> MissingConcepts { get; init; } = [];
    public string ModelAnswerOutline { get; init; } = "";
    /// <summary>Feedback in the coaching language (Mandarin when selected), may be empty.</summary>
    public string CoachingNote { get; init; } = "";
    public string CoachingNotePinyin { get; init; } = "";
    /// <summary>The evaluator was unsure (short answer, low transcript confidence…): scores are indicative only.</summary>
    public bool LowConfidence { get; init; }
    public string ConfidenceNote { get; init; } = "";
    public bool Assisted { get; init; }
}

public sealed record VocabularyItem(string English, string Mandarin, string Pinyin);

public sealed record CategoryScore(string Category, double Score, int Questions);

public sealed record MockInterviewReport
{
    public string Summary { get; init; } = "";
    public double? OverallScore { get; init; }
    public IReadOnlyList<DimensionScore> DimensionAverages { get; init; } = [];
    public IReadOnlyList<CategoryScore> CategoryScores { get; init; } = [];
    public IReadOnlyList<string> Strengths { get; init; } = [];
    public IReadOnlyList<string> Weaknesses { get; init; } = [];
    public IReadOnlyList<string> StudyRecommendations { get; init; } = [];
    public IReadOnlyList<VocabularyItem> Vocabulary { get; init; } = [];
    public int QuestionsAsked { get; init; }
    public int QuestionsAnswered { get; init; }
    public int AssistedAnswers { get; init; }
    public string Disclaimer { get; init; } = MockDisclaimer.Text;
    public DateTimeOffset GeneratedUtc { get; init; }
}

public static class MockDisclaimer
{
    public const string Text = "AI-assisted practice assessment. Scores are indicative coaching feedback from a language model, not a hiring evaluation; they can be wrong. Accent and pronunciation are not scored.";
}

public sealed record MockSessionFilter
{
    public string? Role { get; init; }
    public string? Category { get; init; }
    public DateTimeOffset? FromUtc { get; init; }
    public DateTimeOffset? ToUtc { get; init; }
    public string? CandidateProfileId { get; init; }
    public string? JobProfileId { get; init; }
}

public interface IMockInterviewRepository
{
    Task CreateSessionAsync(MockInterviewSession session, CancellationToken ct = default);
    Task UpdateSessionAsync(MockInterviewSession session, CancellationToken ct = default);
    Task<MockInterviewSession?> GetSessionAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<MockInterviewSession>> ListSessionsAsync(MockSessionFilter? filter = null, CancellationToken ct = default);
    Task DeleteSessionAsync(string id, CancellationToken ct = default);
    Task<long> AddTurnAsync(MockTurn turn, CancellationToken ct = default);
    Task UpdateTurnAsync(MockTurn turn, CancellationToken ct = default);
    Task<IReadOnlyList<MockTurn>> GetTurnsAsync(string sessionId, CancellationToken ct = default);
}

/// <summary>Kind of content in a preparation report section (facts vs AI recommendations are always distinguishable).</summary>
public enum ReportSectionKind { VerifiedFacts = 0, Analysis = 1, AiRecommendation = 2 }

public sealed record PreparationSection(string Key, string Title, string Content, ReportSectionKind Kind, string GeneratedBy, DateTimeOffset UpdatedUtc);

public sealed record PreparationReport
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? CandidateProfileId { get; init; }
    public string? JobProfileId { get; init; }
    public string Language { get; init; } = "English";
    public string Seniority { get; init; } = "";
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }
    public IReadOnlyList<PreparationSection> Sections { get; init; } = [];
}

public interface IPreparationReportRepository
{
    Task<IReadOnlyList<PreparationReport>> ListAsync(CancellationToken ct = default);
    Task<PreparationReport?> GetAsync(string id, CancellationToken ct = default);
    Task SaveAsync(PreparationReport report, CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);
}
