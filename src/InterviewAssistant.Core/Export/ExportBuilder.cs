using System.Globalization;
using System.Text.RegularExpressions;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;

namespace InterviewAssistant.Core.Export;

public sealed record SessionExportData
{
    public required SessionRecord Session { get; init; }
    public required SessionMetadata Metadata { get; init; }
    public IReadOnlyList<TranscriptLine> Transcript { get; init; } = [];
    public IReadOnlyList<StoredSuggestion> Suggestions { get; init; } = [];
    public IReadOnlyList<StoredSuggestionSource> Sources { get; init; } = [];
    public SessionSummary? Summary { get; init; }
    public string? CandidateName { get; init; }
    public string? JobTitle { get; init; }
}

public sealed record MockExportData
{
    public required MockInterviewSession Session { get; init; }
    public IReadOnlyList<MockTurn> Turns { get; init; } = [];
    public string? CandidateName { get; init; }
    public string? JobTitle { get; init; }
}

/// <summary>
/// Builds the format-independent <see cref="ExportDocument"/>. Spoken lines are exported exactly as
/// transcribed (or as corrected by the user, marked), in their original language: the app does not
/// machine-translate what people said. AI output (suggestions, summaries, evaluations) is always in its
/// own labelled section, bilingual where the AI produced both languages. Pinyin is computed locally.
/// </summary>
public sealed partial class ExportBuilder(IPinyinService pinyin)
{
    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex EnglishSentences();

    [GeneratedRegex(@"(?<=[。！？!?])")]
    private static partial Regex MandarinSentences();

    public static string SpeakerLabel(AudioChannel c) => c == AudioChannel.Interviewer ? "Interviewer" : "Candidate";

    public static string Timestamp(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : t.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    private string? Pinyin(string? mandarin, ExportOptions o) =>
        o.Pinyin is { } f && !string.IsNullOrWhiteSpace(mandarin) && mandarin.Any(Conversation.ScriptDetector.IsHan) ? pinyin.Render(pinyin.Convert(mandarin), f) : null;

    private bool WantEnglish(ExportOptions o) => o.Language is ExportLanguage.English or ExportLanguage.Both or ExportLanguage.Original;
    private bool WantMandarin(ExportOptions o) => o.Language is ExportLanguage.Mandarin or ExportLanguage.Both or ExportLanguage.Original;

    /// <summary>Re-aligns stored English / Mandarin AI text sentence by sentence (equal counts); otherwise keeps them as two blocks.</summary>
    public IReadOnlyList<BilingualLine> Align(string english, string mandarin, ExportOptions o)
    {
        var en = WantEnglish(o) ? EnglishSentences().Split(english.Trim()).Where(s => s.Length > 0).ToList() : [];
        var zh = WantMandarin(o) ? MandarinSentences().Split(mandarin.Trim()).Select(s => s.Trim()).Where(s => s.Length > 0).ToList() : [];
        if (en.Count > 0 && zh.Count > 0 && en.Count == zh.Count)
            return en.Select((e, i) => new BilingualLine(e, zh[i], Pinyin(zh[i], o))).ToList();
        var lines = new List<BilingualLine>();
        if (zh.Count > 0) lines.AddRange(zh.Select(z => new BilingualLine(null, z, Pinyin(z, o))));
        if (en.Count > 0)
        {
            var englishLines = en.Select(e => new BilingualLine(e, null, null));
            lines = o.MandarinFirst ? [.. lines, .. englishLines] : [.. englishLines, .. lines];
        }
        return lines;
    }

    public ExportDocument Build(SessionExportData d, ExportOptions o, DateTimeOffset now)
    {
        var s = d.Session;
        var sections = new List<ExportSection>();
        var meta = new List<(string, string)>
        {
            ("Title", s.Name),
            ("Date", s.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("Start", s.StartedUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
            ("End", s.EndedUtc?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? (d.Metadata.Status == SessionStatus.Interrupted ? "interrupted" : "not ended")),
            ("Duration", s.Duration is { } du ? du.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture) : "unknown"),
            ("Session type", s.Kind.ToString()),
        };
        void AddMeta(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) meta.Add((k, v)); }
        AddMeta("Candidate profile", d.CandidateName);
        AddMeta("Job profile", d.JobTitle);
        AddMeta("Company", d.Metadata.Company);
        AddMeta("Position", d.Metadata.Role);
        AddMeta("AI provider", s.ProviderName.Length > 0 ? $"{s.ProviderName} {s.Model}".Trim() : null);
        AddMeta("Tags", string.Join(", ", d.Metadata.Tags));
        AddMeta("Transcript", o.UseCorrectedTranscript && d.Transcript.Any(t => t.IsEdited) ? "user-corrected (corrected lines are marked)" : "as transcribed");

        var lines = d.Transcript.Where(l => !(o.UseCorrectedTranscript && l.Removed) && !(!o.UseCorrectedTranscript && l.SourceSegmentId is null)).ToList();
        DialogueBlock Dialogue(TranscriptLine l)
        {
            var text = o.UseCorrectedTranscript ? l.Text : l.OriginalText;
            var channel = o.UseCorrectedTranscript ? l.Channel : l.OriginalChannel;
            var lang = o.UseCorrectedTranscript ? l.Language : Conversation.ScriptDetector.Detect(text);
            return new DialogueBlock(SpeakerLabel(channel), l.Start, l.End, text, lang, Pinyin(text, o), o.UseCorrectedTranscript && l.IsEdited,
                o.IncludeNotes && o.UseCorrectedTranscript ? l.Note : "");
        }

        var suggestions = d.Suggestions.Where(x => x.Status == SuggestionStatus.Completed).ToList();
        var sourcesBySuggestion = d.Sources.ToLookup(x => x.SuggestionId);
        ExportBlock SuggestionBlock(StoredSuggestion g)
        {
            var label = $"AI suggestion for: {g.Question}" + (g.Variant is { } v ? $" ({v})" : "");
            return new BilingualBlock(label, Align(g.EnglishText, g.MandarinText, o), o.MandarinFirst, BlockOrigin.AiSuggestion);
        }
        IEnumerable<ExportBlock> SourceBlocks(StoredSuggestion g)
        {
            if (!o.IncludeSources) yield break;
            var src = sourcesBySuggestion[g.Id].ToList();
            if (src.Count > 0)
                yield return new ListBlock("Knowledge sources", src.Select(x => $"{x.Citation} {x.Title} — {x.Collection}, {x.Location}").ToList(), BlockOrigin.Source);
        }

        bool Include(ExportContent c) => o.Content == c;
        var content = o.Content;

        if (content is ExportContent.CompleteReport or ExportContent.Summary && d.Summary is { } summary)
            sections.Add(new ExportSection("Interview summary (AI)", SummaryBlocks(summary, o)) { Key = "summary" });

        if (content is ExportContent.OriginalConversation or ExportContent.CompleteReport)
            sections.Add(new ExportSection("Transcript", lines.Select(Dialogue).ToList<ExportBlock>()) { Key = "transcript" });
        else if (Include(ExportContent.InterviewerQuestionsOnly))
            sections.Add(new ExportSection("Interviewer questions", lines.Where(l => (o.UseCorrectedTranscript ? l.Channel : l.OriginalChannel) == AudioChannel.Interviewer).Select(Dialogue).ToList<ExportBlock>()) { Key = "transcript" });
        else if (Include(ExportContent.CandidateAnswersOnly))
            sections.Add(new ExportSection("Candidate answers (as spoken)", lines.Where(l => (o.UseCorrectedTranscript ? l.Channel : l.OriginalChannel) == AudioChannel.Candidate).Select(Dialogue).ToList<ExportBlock>()) { Key = "transcript" });
        else if (Include(ExportContent.CompleteConversation))
        {
            // Dialogue in time order, each AI suggestion placed after its question's time (labelled as AI).
            var blocks = new List<ExportBlock>();
            var queue = new Queue<StoredSuggestion>(suggestions.OrderBy(x => x.CreatedUtc));
            foreach (var l in lines)
            {
                blocks.Add(Dialogue(l));
                var lineTime = s.StartedUtc + l.End;
                while (queue.Count > 0 && queue.Peek().CreatedUtc <= lineTime.AddSeconds(2))
                {
                    var g = queue.Dequeue();
                    blocks.Add(SuggestionBlock(g));
                    blocks.AddRange(SourceBlocks(g));
                }
            }
            foreach (var g in queue) { blocks.Add(SuggestionBlock(g)); blocks.AddRange(SourceBlocks(g)); }
            sections.Add(new ExportSection("Conversation with AI suggestions", blocks) { Key = "conversation" });
        }

        if (content is ExportContent.CoachingSuggestions or ExportContent.CompleteReport or ExportContent.TechnicalQuestionsAndAnswers)
        {
            var blocks = new List<ExportBlock>();
            var chosen = content == ExportContent.TechnicalQuestionsAndAnswers
                ? suggestions.Where(g => g.DialogueType is Conversation.DialogueType.TechnicalQuestion or Conversation.DialogueType.ArchitectureDesign or Conversation.DialogueType.Comparison or Conversation.DialogueType.Debugging
                    || g.Category is not (QuestionCategory.General or QuestionCategory.Behavioral)).ToList()
                : suggestions;
            foreach (var g in chosen)
            {
                if (content == ExportContent.TechnicalQuestionsAndAnswers)
                    blocks.Add(new ParagraphBlock($"Question ({g.Category}): {g.Question}", BlockOrigin.Spoken, Emphasis: true));
                blocks.Add(SuggestionBlock(g));
                blocks.AddRange(SourceBlocks(g));
            }
            if (blocks.Count == 0) blocks.Add(new ParagraphBlock("No AI suggestions were stored for this session.", BlockOrigin.Notice));
            sections.Add(new ExportSection(content == ExportContent.TechnicalQuestionsAndAnswers ? "Technical questions and AI suggestions" : "AI coaching suggestions", blocks) { Key = "suggestions" });
        }

        if (o.IncludeConcepts && content is ExportContent.CompleteReport or ExportContent.CompleteConversation or ExportContent.TechnicalQuestionsAndAnswers)
        {
            var terms = TechnicalTerminology.Default.Find(string.Join("\n", lines.Select(l => l.Text)));
            if (terms.Count > 0)
                sections.Add(new ExportSection("Technical concepts mentioned", [new TableBlock(["English", "Mandarin", "Pinyin"],
                    terms.Select(t => (IReadOnlyList<string>)[t.English, t.Mandarin, Pinyin(t.Mandarin, o) ?? ""]).ToList(), BlockOrigin.Metadata)]) { Key = "concepts" });
        }

        if (content == ExportContent.Summary && d.Summary is null)
            sections.Add(new ExportSection("Interview summary", [new ParagraphBlock("No summary has been generated for this session.", BlockOrigin.Notice)]) { Key = "summary" });
        if (content == ExportContent.MockEvaluation)
            sections.Add(new ExportSection("Mock interview evaluation", [new ParagraphBlock("This is a recorded session, not a mock interview. Export mock interview reports from the Mock Interview page.", BlockOrigin.Notice)]) { Key = "evaluation" });

        return new ExportDocument
        {
            Title = s.Name, GeneratedUtc = now, Options = o,
            Metadata = o.IncludeMetadata ? meta : [("Title", s.Name)],
            Sections = sections,
        };
    }

    private List<ExportBlock> SummaryBlocks(SessionSummary summary, ExportOptions o)
    {
        var blocks = new List<ExportBlock>
        {
            new ParagraphBlock($"Generated by {summary.Provider} {summary.Model} ({summary.Method}) on {summary.UpdatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}. Summaries describe the conversation; they do not judge hiring outcomes.", BlockOrigin.Notice),
        };
        if (!string.IsNullOrWhiteSpace(summary.EditedText))
        {
            blocks.Add(new ParagraphBlock("Edited by the user:", BlockOrigin.UserNote, Emphasis: true));
            blocks.Add(new ParagraphBlock(summary.EditedText!, BlockOrigin.UserNote));
            return blocks;
        }
        var c = summary.Generated;
        void Items(string title, IReadOnlyList<SummaryItem> items)
        {
            if (items.Count == 0) return;
            // One summary item = one aligned line (the model wrote both languages for the same item).
            blocks.Add(new BilingualBlock(title, items.Select(i => new BilingualLine(
                    WantEnglish(o) && i.English.Length > 0 ? i.English : null,
                    WantMandarin(o) && i.Mandarin.Length > 0 ? i.Mandarin : null,
                    WantMandarin(o) ? Pinyin(i.Mandarin, o) : null))
                .Where(l => l.English is not null || l.Mandarin is not null).ToList(),
                o.MandarinFirst, BlockOrigin.AiSummary));
        }
        Items("Overview", [c.Overview]);
        Items("Major technical topics", c.Topics);
        Items("Questions asked", c.QuestionsAsked);
        Items("Candidate answers (summarized)", c.CandidateAnswers);
        Items("Important discussion points", c.DiscussionPoints);
        Items("Unanswered questions", c.UnansweredQuestions);
        Items("Technical knowledge gaps", c.KnowledgeGaps);
        Items("Potential improvements", c.Improvements);
        Items("Recommended study topics", c.StudyTopics);
        Items("Follow-up notes", c.FollowUpNotes);
        return blocks;
    }

    public ExportDocument Build(MockExportData d, ExportOptions o, DateTimeOffset now)
    {
        var s = d.Session;
        var meta = new List<(string, string)>
        {
            ("Title", s.Title), ("Date", s.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
            ("Role", s.Config.EffectiveRole), ("Level", MockInterviewEngine.Level(s.Config.Level)), ("Mode", s.Config.Mode.ToString()),
            ("Interviewer model", $"{s.Provider} {s.Model}".Trim()),
        };
        if (!string.IsNullOrWhiteSpace(d.CandidateName)) meta.Add(("Candidate profile", d.CandidateName));
        if (!string.IsNullOrWhiteSpace(d.JobTitle)) meta.Add(("Job profile", d.JobTitle));
        var sections = new List<ExportSection>
        {
            new("Notice", [new ParagraphBlock(MockDisclaimer.Text, BlockOrigin.Notice)]) { Key = "notice" },
        };
        if (s.Report is { } r)
        {
            var blocks = new List<ExportBlock> { new ParagraphBlock(r.Summary, BlockOrigin.Evaluation) };
            if (o.IncludeScores)
            {
                if (r.OverallScore is { } overall) blocks.Add(new ParagraphBlock($"Overall: {overall:0.0}/10 · {r.QuestionsAnswered} of {r.QuestionsAsked} answered · {r.AssistedAnswers} assisted", BlockOrigin.Evaluation, true));
                if (r.DimensionAverages.Count > 0)
                    blocks.Add(new TableBlock(["Dimension", "Average"], r.DimensionAverages.Select(x => (IReadOnlyList<string>)[x.Dimension, x.Score.ToString("0.0", CultureInfo.InvariantCulture)]).ToList(), BlockOrigin.Evaluation));
                if (r.CategoryScores.Count > 0)
                    blocks.Add(new TableBlock(["Category", "Average", "Questions"], r.CategoryScores.Select(x => (IReadOnlyList<string>)[x.Category, x.Score.ToString("0.0", CultureInfo.InvariantCulture), x.Questions.ToString(CultureInfo.InvariantCulture)]).ToList(), BlockOrigin.Evaluation));
            }
            if (r.Strengths.Count > 0) blocks.Add(new ListBlock("Strengths", r.Strengths, BlockOrigin.Evaluation));
            if (r.Weaknesses.Count > 0) blocks.Add(new ListBlock("Weaknesses", r.Weaknesses, BlockOrigin.Evaluation));
            if (r.StudyRecommendations.Count > 0) blocks.Add(new ListBlock("Follow-up recommendations", r.StudyRecommendations, BlockOrigin.Evaluation));
            if (r.Vocabulary.Count > 0 && o.IncludeConcepts)
                blocks.Add(new TableBlock(["English", "Mandarin", "Pinyin"], r.Vocabulary.Select(v => (IReadOnlyList<string>)[v.English, v.Mandarin, Pinyin(v.Mandarin, o) ?? ""]).ToList(), BlockOrigin.Evaluation));
            sections.Add(new ExportSection("Practice assessment (AI-assisted)", blocks) { Key = "evaluation" });
        }
        var turnBlocks = new List<ExportBlock>();
        foreach (var t in d.Turns)
        {
            var q = t.Question;
            turnBlocks.Add(new BilingualBlock($"Q{t.Sequence} · {q.Category} · difficulty {q.Difficulty}/5{(q.IsFollowUp ? " · follow-up" : "")} (interviewer question, AI-written)",
                [new BilingualLine(WantEnglish(o) ? q.English : null, WantMandarin(o) && q.Mandarin.Length > 0 ? q.Mandarin : null, WantMandarin(o) ? Pinyin(q.Mandarin, o) : null)],
                o.MandarinFirst, BlockOrigin.AiSuggestion));
            turnBlocks.Add(new DialogueBlock("Candidate", TimeSpan.Zero, TimeSpan.Zero, t.Skipped ? "(skipped)" : t.Answer, Conversation.ScriptDetector.Detect(t.Answer), Pinyin(t.Answer, o), false,
                t.AssistanceUsed.Count > 0 ? $"assisted: {string.Join(", ", t.AssistanceUsed)}" : ""));
            if (t.Evaluation is { } e && (o.IncludeScores || e.Improvements.Count > 0))
            {
                var items = new List<string>();
                if (o.IncludeScores) items.AddRange(e.Scores.Select(x => $"{x.Dimension}: {x.Score:0.0} — {x.Evidence}"));
                items.AddRange(e.Improvements.Select(x => "Improve: " + x));
                items.AddRange(e.MissingConcepts.Select(x => "Missing: " + x));
                if (e.LowConfidence) items.Add("Low confidence: " + e.ConfidenceNote);
                turnBlocks.Add(new ListBlock(o.IncludeScores ? $"Evaluation {e.Overall:0.0}/10 (AI-assisted)" : "Feedback (AI-assisted)", items, BlockOrigin.Evaluation));
            }
        }
        sections.Add(new ExportSection("Questions, answers and feedback", turnBlocks) { Key = "turns" });
        return new ExportDocument { Title = s.Title, GeneratedUtc = now, Options = o, Metadata = o.IncludeMetadata ? meta : [("Title", s.Title)], Sections = sections };
    }

    /// <summary>"2026-12-02_Unity_Multiplayer_Interview.docx": date + sanitized title, safe on Windows.</summary>
    public static string DefaultFileName(DateTimeOffset date, string title, string extension)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat([' ', '·', '—', '-', '.', ',']).ToHashSet();
        var words = new string(title.Select(c => invalid.Contains(c) ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(8);
        var name = string.Join("_", words);
        if (name.Length == 0) name = "Session";
        if (name.Length > 80) name = name[..80];
        return $"{date.ToLocalTime():yyyy-MM-dd}_{name}{extension}";
    }
}
