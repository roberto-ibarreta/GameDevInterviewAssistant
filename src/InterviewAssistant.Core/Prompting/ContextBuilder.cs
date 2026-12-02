using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Prompting;

/// <summary>
/// Rough token estimate used for context budgeting when the provider has not reported real counts:
/// about one token per Han character and one per four other characters. Always labelled an estimate.
/// </summary>
public static class TokenEstimator
{
    public static int Estimate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int han = 0, other = 0;
        foreach (var c in text)
        {
            if (ScriptDetector.IsHan(c)) han++;
            else other++;
        }
        return han + (other + 3) / 4;
    }

    /// <summary>Cuts text to about <paramref name="tokens"/> tokens, keeping the start (or the end when <paramref name="keepEnd"/>).</summary>
    public static string Truncate(string? text, int tokens, bool keepEnd = false)
    {
        if (string.IsNullOrEmpty(text) || tokens <= 0) return "";
        if (Estimate(text) <= tokens) return text;
        // Binary search on length: estimate is monotonic in length.
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            var part = keepEnd ? text[^mid..] : text[..mid];
            if (Estimate(part) <= tokens) lo = mid; else hi = mid - 1;
        }
        return keepEnd ? "…" + text[^lo..] : text[..lo] + "…";
    }
}

/// <summary>What went into a prompt, for diagnostics ("context size") and tests.</summary>
public sealed record ContextStats(
    int BudgetTokens,
    int EstimatedVariableTokens,
    int HistoryTurnsIncluded,
    int HistoryTurnsAvailable,
    IReadOnlyList<string> Truncated)
{
    /// <summary>Estimated tokens of the whole composed prompt (system + user), filled in after composition.</summary>
    public int EstimatedPromptTokens { get; init; }
}

/// <summary>
/// Builds a bounded <see cref="PromptContext"/> from session memory. The variable parts (profile, job
/// description, summary, suggestions, history) share a configurable token budget with per-part caps;
/// recent complete turns are preferred and older content is represented by the rolling summary.
/// </summary>
public static class ContextBuilder
{
    public static (PromptContext Context, ContextStats Stats) Build(
        DetectedQuestion question,
        ConversationState conversation,
        AppSettings settings,
        ResponseStyle? styleOverride = null,
        ResponseLength? lengthOverride = null,
        IReadOnlyList<KnowledgeSnippet>? knowledge = null)
    {
        var budget = settings.Conversation.ContextBudgetTokens;
        var truncated = new List<string>();
        string Cap(string label, string? text, double share, bool keepEnd = false)
        {
            var limit = (int)(budget * share);
            if (string.IsNullOrEmpty(text)) return "";
            if (TokenEstimator.Estimate(text) <= limit) return text;
            truncated.Add(label);
            return TokenEstimator.Truncate(text, limit, keepEnd);
        }

        var candidate = settings.Candidate;
        var cappedCandidate = candidate with
        {
            VerifiedExperience = Cap("verified experience", candidate.VerifiedExperience, 0.12),
            Projects = Cap("projects", candidate.Projects, 0.08),
            Skills = Cap("skills", candidate.Skills, 0.04),
        };
        var jobDescription = Cap("job description", settings.Prompt.JobDescription, 0.12);
        var summary = Cap("session summary", conversation.BuildSessionSummary(question.Id), 0.12, keepEnd: true);
        var suggestions = conversation.PreviousSuggestions(question.Id).ToList();
        while (suggestions.Count > 0 && suggestions.Sum(TokenEstimator.Estimate) > budget * 0.08)
        {
            suggestions.RemoveAt(0);
            if (!truncated.Contains("previous suggestions")) truncated.Add("previous suggestions");
        }
        var kb = (knowledge ?? []).ToList();
        while (kb.Count > 0 && kb.Sum(k => TokenEstimator.Estimate(k.Text)) > budget * 0.2)
        {
            kb.RemoveAt(kb.Count - 1);
            if (!truncated.Contains("knowledge")) truncated.Add("knowledge");
        }
        var concepts = conversation.ConceptsDiscussed.TakeLast(15).ToList();
        var unresolved = conversation.UnresolvedTopics(question.Id).ToList();
        var candidateSaid = question.Dialogue is DialogueType.ClarificationRequest or DialogueType.FollowUp or DialogueType.ExperienceQuestion or DialogueType.Behavioral
            ? conversation.CandidateStatements((int)(budget * 0.08 * 4)).ToList()
            : [];

        int used = TokenEstimator.Estimate(question.Text)
            + TokenEstimator.Estimate(cappedCandidate.DisplayName + cappedCandidate.Headline + cappedCandidate.VerifiedExperience + cappedCandidate.Skills + cappedCandidate.Projects)
            + TokenEstimator.Estimate(jobDescription) + TokenEstimator.Estimate(summary)
            + suggestions.Sum(TokenEstimator.Estimate) + kb.Sum(k => TokenEstimator.Estimate(k.Text))
            + concepts.Sum(TokenEstimator.Estimate) + unresolved.Sum(TokenEstimator.Estimate) + candidateSaid.Sum(TokenEstimator.Estimate);

        // Recent complete turns fill whatever budget is left (at least 20% of it).
        var historyBudget = Math.Max((int)(budget * 0.2), budget - used);
        var all = conversation.RecentHistory(int.MaxValue);
        var history = new List<ConversationTurn>();
        var historyTokens = 0;
        for (var i = all.Count - 1; i >= 0; i--)
        {
            var t = TokenEstimator.Estimate(all[i].Text) + 3;
            if (historyTokens + t > historyBudget) break;
            historyTokens += t;
            history.Insert(0, all[i]);
        }
        if (history.Count < all.Count) truncated.Add($"older turns ({all.Count - history.Count} left to the summary)");
        used += historyTokens;

        var engineText = $"{question.Text} {settings.Prompt.Role} {settings.Prompt.JobDescription}";
        var context = new PromptContext
        {
            LatestQuestion = question.Text,
            Category = question.Category,
            Dialogue = question.Dialogue,
            History = history,
            Knowledge = kb,
            Candidate = cappedCandidate,
            JobDescription = jobDescription,
            Role = settings.Prompt.Role,
            Seniority = settings.Prompt.Seniority,
            AnswerLanguage = settings.Language.AnswerLanguage,
            DisplayOrder = settings.Language.DisplayOrder,
            Style = styleOverride ?? settings.Language.ResponseStyle,
            Length = lengthOverride ?? settings.Language.ResponseLength,
            SessionSummary = summary,
            PreviousSuggestions = suggestions,
            FollowUpOf = question.ParentQuestionId is { } parent ? conversation.FindQuestion(parent)?.Text : null,
            ConceptsDiscussed = concepts,
            UnresolvedTopics = unresolved,
            CandidateStatements = candidateSaid,
            CurrentTopic = conversation.CurrentTopic,
            TechnicalDomain = question.Category.ToString(),
            TargetEngine = TechConcepts.DetectEngine(question.Text) ?? TechConcepts.DetectEngine(engineText) ?? "",
            NetworkingFramework = TechConcepts.DetectNetworkingFramework(question.Text) ?? TechConcepts.DetectNetworkingFramework(engineText) ?? "",
        };
        return (context, new ContextStats(budget, used, history.Count, all.Count, truncated));
    }
}
