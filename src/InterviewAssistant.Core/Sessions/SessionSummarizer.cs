using System.Text;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Sessions;

public sealed record SummaryItemJson(string? English, string? Mandarin);

public sealed record SummaryJson(
    SummaryItemJson? Overview, List<SummaryItemJson>? Topics, List<SummaryItemJson>? QuestionsAsked, List<SummaryItemJson>? CandidateAnswers,
    List<SummaryItemJson>? DiscussionPoints, List<SummaryItemJson>? UnansweredQuestions, List<SummaryItemJson>? KnowledgeGaps,
    List<SummaryItemJson>? Improvements, List<SummaryItemJson>? StudyTopics, List<SummaryItemJson>? FollowUpNotes);

/// <summary>
/// Post-interview summary. Only the spoken transcript is summarized (the AI suggestions shown during the
/// session are not "what was said" and are left out). Short sessions are summarized in one request; long
/// ones hierarchically: each ~<see cref="PartTokens"/>-token part becomes notes, then the notes are merged,
/// so no single request carries the whole transcript. The caller must have the user's confirmation that the
/// transcript may be sent to the selected provider. Hiring outcomes are never inferred.
/// </summary>
public sealed class SessionSummarizer(GenerationRunner runner)
{
    public const int PartTokens = 2500;
    public const int MaxParts = 48;

    public static string Transcript(IReadOnlyList<TranscriptLine> lines) =>
        string.Join("\n", lines.Where(l => !l.Removed && l.Text.Length > 0)
            .Select(l => $"[{(int)l.Start.TotalMinutes:00}:{l.Start.Seconds:00}] {(l.Channel == Models.AudioChannel.Interviewer ? "Interviewer" : "Candidate")}: {l.Text}"));

    /// <summary>Splits the transcript into parts of about <see cref="PartTokens"/> tokens on line boundaries.</summary>
    public static List<string> Parts(string transcript)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        var tokens = 0;
        foreach (var line in transcript.Split('\n'))
        {
            var t = TokenEstimator.Estimate(line) + 1;
            if (tokens + t > PartTokens && sb.Length > 0)
            {
                parts.Add(sb.ToString());
                sb.Clear();
                tokens = 0;
            }
            sb.AppendLine(line.Length > 4000 ? line[..4000] + "…" : line);
            tokens += t;
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        return parts;
    }

    private static string LanguageRule(string language) => language switch
    {
        "Mandarin" => "Write every item in natural Simplified Chinese in \"mandarin\" and leave \"english\" empty. Keep common English technical terms.",
        "Both" => "Write every item in English (\"english\") and the same item in natural Simplified Chinese (\"mandarin\"), keeping common English technical terms.",
        _ => "Write every item in English in \"english\" and leave \"mandarin\" empty.",
    };

    private const string Shape = """
        {"overview":{"english":"...","mandarin":"..."},"topics":[{"english":"...","mandarin":"..."}],"questions_asked":[],"candidate_answers":[],
         "discussion_points":[],"unanswered_questions":[],"knowledge_gaps":[],"improvements":[],"study_topics":[],"follow_up_notes":[]}
        """;

    public async Task<SessionSummary> SummarizeAsync(SessionRecord session, IReadOnlyList<TranscriptLine> lines, string language, AppSettings settings,
        DateTimeOffset now, IProgress<string>? progress, CancellationToken ct)
    {
        var transcript = Transcript(lines);
        if (transcript.Length == 0) throw new InvalidOperationException("The session has no transcript to summarize.");
        var parts = Parts(transcript);
        if (parts.Count > MaxParts) throw new InvalidOperationException($"The transcript is too long to summarize ({parts.Count} parts, limit {MaxParts}).");

        string material;
        string method;
        GenerationResult? last = null;
        if (parts.Count == 1)
        {
            material = "Transcript:\n" + StructuredTasks.Fence("transcript", parts[0]);
            method = "single pass";
        }
        else
        {
            var notes = new List<string>();
            for (var i = 0; i < parts.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"Summarizing part {i + 1} of {parts.Count}…");
                var system = StructuredTasks.SystemPrompt(StructuredTaskNames.SummaryPart,
                    """
                    Write concise English notes about this part of an interview transcript: technical topics, questions the interviewer asked,
                    what the candidate actually said in answer, important points, and questions left unanswered. Only use what is in the transcript.
                    """,
                    """{"notes":"- ...\n- ..."}""");
                var (result, text) = await StructuredTasks.RunAsync(runner, settings, LlmTask.ConversationSummarization, system,
                    $"Part {i + 1} of {parts.Count}:\n" + StructuredTasks.Fence("transcript", parts[i]), ct, 700).ConfigureAwait(false);
                last = result;
                if (result.Outcome != GenerationOutcome.Completed) throw new InvalidOperationException($"Summarizing part {i + 1} failed: {result.Error}");
                notes.Add($"Part {i + 1}:\n" + (StructuredTasks.Parse<PartJson>(text)?.Notes ?? text.Trim()));
            }
            material = "Notes on the consecutive parts of the interview:\n" + StructuredTasks.Fence("notes", string.Join("\n\n", notes));
            method = $"hierarchical ({parts.Count} parts)";
        }

        progress?.Report("Writing the summary…");
        var finalSystem = StructuredTasks.SystemPrompt(StructuredTaskNames.SessionSummary,
            $"""
            Summarize this {(session.Kind == SessionKind.MockInterview ? "practice" : "")} interview for the candidate's own review.
            Report only what happened in the conversation. "candidate_answers" summarizes what the candidate actually said, never what they should have said.
            Do not infer or speculate about hiring outcomes, interviewer opinions or decisions unless they were explicitly stated in the transcript.
            "knowledge_gaps", "improvements" and "study_topics" are suggestions for practice, clearly based on the conversation.
            Keep each item to one or two sentences. {LanguageRule(language)}
            """, Shape);
        var (final, output) = await StructuredTasks.RunAsync(runner, settings, LlmTask.ConversationSummarization, finalSystem, material, ct, 2500).ConfigureAwait(false);
        last = final;
        if (final.Outcome != GenerationOutcome.Completed) throw new InvalidOperationException($"The summary could not be generated: {final.Error}");
        var json = StructuredTasks.Parse<SummaryJson>(output) ?? throw new InvalidOperationException("The AI response was not a valid summary.");
        return new SessionSummary
        {
            SessionId = session.Id,
            Generated = ToContent(json, language),
            Language = language,
            Provider = last.Profile?.Name ?? "",
            Model = last.Profile?.Model ?? "",
            Method = method,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
    }

    private sealed record PartJson(string? Notes);

    internal static SummaryContent ToContent(SummaryJson j, string language)
    {
        SummaryItem Item(SummaryItemJson? x) => new(language == "Mandarin" ? "" : (x?.English ?? "").Trim(), language == "English" ? "" : (x?.Mandarin ?? "").Trim());
        IReadOnlyList<SummaryItem> Items(List<SummaryItemJson>? xs) =>
            (xs ?? []).Select(Item).Where(i => i.English.Length > 0 || i.Mandarin.Length > 0).Take(25).ToList();
        return new SummaryContent
        {
            Overview = Item(j.Overview),
            Topics = Items(j.Topics),
            QuestionsAsked = Items(j.QuestionsAsked),
            CandidateAnswers = Items(j.CandidateAnswers),
            DiscussionPoints = Items(j.DiscussionPoints),
            UnansweredQuestions = Items(j.UnansweredQuestions),
            KnowledgeGaps = Items(j.KnowledgeGaps),
            Improvements = Items(j.Improvements),
            StudyTopics = Items(j.StudyTopics),
            FollowUpNotes = Items(j.FollowUpNotes),
        };
    }

    /// <summary>Editable Markdown rendering of a summary (the starting point when the user edits it).</summary>
    public static string ToMarkdown(SummaryContent c)
    {
        var sb = new StringBuilder();
        void Line(SummaryItem i) => sb.AppendLine(string.Join(" / ", new[] { i.English, i.Mandarin }.Where(x => x.Length > 0)));
        void Section(string title, IReadOnlyList<SummaryItem> items)
        {
            if (items.Count == 0) return;
            sb.AppendLine().AppendLine($"## {title}");
            foreach (var i in items) { sb.Append("- "); Line(i); }
        }
        sb.AppendLine("## Overview");
        Line(c.Overview);
        Section("Major technical topics", c.Topics);
        Section("Questions asked", c.QuestionsAsked);
        Section("Candidate answers", c.CandidateAnswers);
        Section("Important discussion points", c.DiscussionPoints);
        Section("Unanswered questions", c.UnansweredQuestions);
        Section("Technical knowledge gaps", c.KnowledgeGaps);
        Section("Potential improvements", c.Improvements);
        Section("Recommended study topics", c.StudyTopics);
        Section("Follow-up notes", c.FollowUpNotes);
        return sb.ToString().Trim();
    }
}
