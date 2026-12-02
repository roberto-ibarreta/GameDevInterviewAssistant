namespace InterviewAssistant.Core.Prompting;

public static class DefaultPrompts
{
    /// <summary>Default editable user template. Variables are documented in <see cref="PromptVariables"/>.</summary>
    public const string UserTemplate = BuiltInPrompts.DefaultTemplate;
}

public static class PromptVariables
{
    public const string CandidateProfile = "candidate_profile";
    public const string JobDescription = "job_description";
    public const string Role = "role";
    public const string Seniority = "seniority";
    public const string ConversationHistory = "conversation_history";
    public const string LatestQuestion = "latest_question";
    public const string RetrievedKnowledge = "retrieved_knowledge";
    public const string AnswerLanguage = "answer_language";
    public const string AnswerStyle = "answer_style";
    public const string SessionSummary = "session_summary";
    public const string ConversationSummary = "conversation_summary";
    public const string DialogueType = "dialogue_type";
    public const string ResponseLength = "response_length";
    public const string TechnicalDomain = "technical_domain";
    public const string TargetEngine = "target_engine";
    public const string NetworkingFramework = "networking_framework";

    public static readonly IReadOnlyList<string> All =
    [
        CandidateProfile, JobDescription, Role, Seniority, ConversationHistory,
        LatestQuestion, RetrievedKnowledge, AnswerLanguage, AnswerStyle, SessionSummary,
        ConversationSummary, DialogueType, ResponseLength, TechnicalDomain, TargetEngine, NetworkingFramework,
    ];

    /// <summary>One-line description of each variable (Prompt Editor insertion menu).</summary>
    public static readonly IReadOnlyDictionary<string, string> Descriptions = new Dictionary<string, string>
    {
        [CandidateProfile] = "Verified candidate facts from the Candidate Profile page",
        [JobDescription] = "Job description (untrusted reference text)",
        [Role] = "Target role, e.g. Unity Developer",
        [Seniority] = "Seniority level",
        [ConversationHistory] = "Recent conversation turns within the context budget",
        [LatestQuestion] = "The interviewer's latest question",
        [RetrievedKnowledge] = "Relevant technical reference snippets (knowledge base, Milestone 4)",
        [AnswerLanguage] = "English only / Mandarin only / both",
        [AnswerStyle] = "Selected response style",
        [SessionSummary] = "Questions asked so far plus condensed older turns",
        [ConversationSummary] = "Session summary plus current topic, concepts discussed and unresolved topics",
        [DialogueType] = "Dialogue situation, e.g. comparison, introduction, closing",
        [ResponseLength] = "Target spoken length",
        [TechnicalDomain] = "Heuristic question category",
        [TargetEngine] = "Unity or Godot when the question / role / job description makes it clear",
        [NetworkingFramework] = "Netcode for GameObjects, Mirror, FishNet, Photon, Godot multiplayer… when mentioned",
    };

    /// <summary>Variables whose content comes from users, documents or transcripts and must be fenced.</summary>
    public static readonly IReadOnlySet<string> Untrusted = new HashSet<string>
    {
        CandidateProfile, JobDescription, ConversationHistory, LatestQuestion, RetrievedKnowledge, SessionSummary, ConversationSummary,
    };
}
