using System.Text;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Conversation;

/// <summary>One finalized utterance kept in session memory (never AI-generated text).</summary>
public sealed record ConversationEntry(string Id, AudioChannel Speaker, string Text, TimeSpan Start, TimeSpan End);

/// <summary>
/// Bounded, thread-safe structured conversation state for one session. Keeps four kinds of content
/// strictly apart: what the interviewer said, what the candidate actually said, AI suggestions shown
/// to the candidate (never treated as candidate facts) and derived context (topics, concepts, summary).
/// Every collection is capped, so memory and prompt size stay flat over a 60–120 minute interview.
/// </summary>
public sealed class ConversationState
{
    public static readonly TimeSpan FragmentMergeWindow = TimeSpan.FromSeconds(4);
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(60);
    public const int MaxSuggestionSummaries = 8;
    public const int MaxSummaryChars = 1500;
    public const int MaxQuestions = 200;
    public const int MaxConcepts = 60;
    public const int MaxOlderSummaryLines = 40;
    public const int MaxOlderSummaryChars = 1500;

    private readonly object _gate = new();
    private readonly int _maxTurns;
    private readonly LinkedList<ConversationEntry> _turns = new();
    private readonly List<DetectedQuestion> _questions = [];
    private readonly List<(string QuestionId, string Summary)> _suggestions = [];
    private readonly List<string> _concepts = [];
    private readonly LinkedList<string> _olderSummary = new();
    private readonly HashSet<string> _answeredUtterances = [];
    private readonly HashSet<string> _resolvedQuestions = [];
    private readonly TimeSpan _followUpWindow;
    private readonly TimeSpan _mergeWindow;
    private readonly bool _respondToIntroAndClosing;
    private (string Text, TimeSpan End, string UtteranceId)? _pendingFragment;
    private int _questionCounter;
    private int _droppedQuestions;
    private int _turnCounter;

    public ConversationState(int maxTurns = 40, TimeSpan? followUpWindow = null, ConversationSettings? settings = null)
    {
        _maxTurns = maxTurns;
        _followUpWindow = followUpWindow ?? TimeSpan.FromSeconds(settings?.FollowUpWindowSeconds ?? 120);
        _mergeWindow = settings is null ? FragmentMergeWindow : TimeSpan.FromMilliseconds(settings.QuestionCompletionMs);
        _respondToIntroAndClosing = settings?.RespondToIntroductionsAndClosings ?? true;
    }

    public void AddFinal(TranscriptUpdate final)
    {
        if (!final.IsFinal || string.IsNullOrWhiteSpace(final.Text)) return;
        var text = final.Text.Trim();
        lock (_gate)
        {
            _turns.AddLast(new ConversationEntry(string.IsNullOrEmpty(final.UtteranceId) ? $"t{++_turnCounter}" : final.UtteranceId,
                final.Channel, text, final.Start, final.End));
            foreach (var c in TechConcepts.Find(text)) NoteConcept(c);
            // A substantive candidate reply resolves the open question.
            if (final.Channel == AudioChannel.Candidate && WordCount(text) >= 8 && _questions.Count > 0)
                _resolvedQuestions.Add(_questions[^1].Id);
            while (_turns.Count > _maxTurns)
            {
                Condense(_turns.First!.Value);
                _turns.RemoveFirst();
            }
        }
    }

    /// <summary>
    /// Registers an interviewer final as a question when it invites a response. A preceding interviewer
    /// fragment without sentence-final punctuation (ASR split one question into two finals) is merged in.
    /// </summary>
    public DetectedQuestion? TryRegisterQuestion(TranscriptUpdate final) => TryRegisterQuestion(final, out _);

    public DetectedQuestion? TryRegisterQuestion(TranscriptUpdate final, out DialogueSituation situation)
    {
        situation = new DialogueSituation(DialogueType.Statement, QuestionCategory.General, false, DialogueConfidence.High, "not interviewer");
        if (!final.IsFinal || final.Channel != AudioChannel.Interviewer) return null;
        string text;
        lock (_gate)
        {
            // The same utterance is never answered twice (e.g. a replayed final).
            if (!string.IsNullOrEmpty(final.UtteranceId) && _answeredUtterances.Contains(final.UtteranceId)) return null;
            var current = final.Text.Trim();
            var previousWasQuestion = _questions.Count > 0 && final.Start - _questions[^1].DetectedAt <= _followUpWindow;
            var candidateRecent = _turns.Reverse().Take(3).Any(t => t.Speaker == AudioChannel.Candidate);
            situation = DialogueAnalyzer.Analyze(current, previousWasQuestion, candidateRecent);
            if (!situation.InvitesResponse || (!_respondToIntroAndClosing && situation.Type is DialogueType.Introduction or DialogueType.Closing))
            {
                _pendingFragment = EndsSentence(current) ? null : (current, final.End, final.UtteranceId);
                return null;
            }
            text = current;
            if (_pendingFragment is { } frag && final.Start - frag.End <= _mergeWindow && final.Start >= frag.End - TimeSpan.FromSeconds(1))
            {
                text = Join(frag.Text, current);
                situation = DialogueAnalyzer.Analyze(text, previousWasQuestion, candidateRecent) is { InvitesResponse: true } merged ? merged : situation;
            }
            _pendingFragment = null;
            if (!string.IsNullOrEmpty(final.UtteranceId)) _answeredUtterances.Add(final.UtteranceId);
        }
        return RegisterQuestion(text, final.End, final.Language, situation.Type);
    }

    /// <summary>Registers a question unconditionally (manual entry, LLM-confirmed ambiguous remark, mock interview).</summary>
    public DetectedQuestion RegisterQuestion(string text, TimeSpan at, DetectedLanguage language = DetectedLanguage.Unknown, DialogueType? dialogue = null)
    {
        lock (_gate)
        {
            var trimmed = text.Trim();
            var previous = _questions.Count > 0 ? _questions[^1] : null;
            var isFollowUp = previous is not null
                && at - previous.DetectedAt <= _followUpWindow
                && QuestionDetector.LooksLikeFollowUp(trimmed);
            var normalized = TranscriptDeduplicator.Normalize(trimmed);
            var repeatOf = _questions.LastOrDefault(q => at - q.DetectedAt <= RepeatWindow && TranscriptDeduplicator.Normalize(q.Text) == normalized);
            var type = dialogue ?? DialogueAnalyzer.Analyze(trimmed).Type;
            if (isFollowUp && type is DialogueType.TechnicalQuestion or DialogueType.ExplanationRequest or DialogueType.GeneralConversation)
                type = DialogueType.FollowUp;
            var q = new DetectedQuestion(
                $"q{++_questionCounter}",
                trimmed,
                QuestionClassifier.Classify(trimmed),
                language == DetectedLanguage.Unknown ? ScriptDetector.Detect(trimmed) : language,
                isFollowUp,
                at,
                isFollowUp ? previous!.Id : null,
                repeatOf?.Id)
            {
                Dialogue = type,
            };
            _questions.Add(q);
            foreach (var c in TechConcepts.Find(trimmed)) NoteConcept(c);
            if (_questions.Count > MaxQuestions)
            {
                _questions.RemoveAt(0);
                _droppedQuestions++;
            }
            return q;
        }
    }

    public IReadOnlyList<DetectedQuestion> Questions
    {
        get { lock (_gate) return _questions.ToArray(); }
    }

    public DetectedQuestion? FindQuestion(string id)
    {
        lock (_gate) return _questions.FirstOrDefault(q => q.Id == id);
    }

    /// <summary>
    /// Remembers a short summary of the AI suggestion given for a question (repetition avoidance).
    /// Suggestions are kept apart from candidate statements: they are what was shown, not what was said.
    /// </summary>
    public void RecordSuggestion(string questionId, string summary)
    {
        if (string.IsNullOrWhiteSpace(summary)) return;
        lock (_gate)
        {
            _suggestions.RemoveAll(s => s.QuestionId == questionId);
            _suggestions.Add((questionId, summary.Length > 300 ? summary[..300] + "…" : summary.Trim()));
            while (_suggestions.Count > MaxSuggestionSummaries) _suggestions.RemoveAt(0);
            _resolvedQuestions.Add(questionId);
        }
    }

    /// <summary>Most recent suggestion summaries, excluding the given question (oldest first).</summary>
    public IReadOnlyList<string> PreviousSuggestions(string? exceptQuestionId = null)
    {
        lock (_gate) return _suggestions.Where(s => s.QuestionId != exceptQuestionId).Select(s => s.Summary).ToList();
    }

    /// <summary>Technical concepts mentioned so far (most recent last).</summary>
    public IReadOnlyList<string> ConceptsDiscussed
    {
        get { lock (_gate) return _concepts.ToArray(); }
    }

    /// <summary>Category and concepts of the latest question: what the conversation is currently about.</summary>
    public string CurrentTopic
    {
        get
        {
            lock (_gate)
            {
                if (_questions.Count == 0) return "";
                var q = _questions[^1];
                var concepts = TechConcepts.Find(q.Text).Take(4).ToList();
                return concepts.Count > 0 ? $"{q.Category}: {string.Join(", ", concepts)}" : q.Category.ToString();
            }
        }
    }

    /// <summary>Earlier questions that got neither a completed suggestion nor a substantive candidate reply (newest last, max 5).</summary>
    public IReadOnlyList<string> UnresolvedTopics(string? exceptQuestionId = null)
    {
        lock (_gate)
        {
            return _questions.Where(q => q.Id != exceptQuestionId && !_resolvedQuestions.Contains(q.Id) && q.RepeatOfQuestionId is null)
                .TakeLast(5).Select(q => Truncate(q.Text, 120)).ToList();
        }
    }

    /// <summary>Things the candidate actually said (newest last), bounded by characters.</summary>
    public IReadOnlyList<string> CandidateStatements(int maxChars = 1200)
    {
        lock (_gate)
        {
            var result = new List<string>();
            var total = 0;
            for (var node = _turns.Last; node is not null; node = node.Previous)
            {
                if (node.Value.Speaker != AudioChannel.Candidate) continue;
                var text = Truncate(node.Value.Text, 400);
                total += text.Length;
                if (total > maxChars && result.Count > 0) break;
                result.Add(text);
            }
            result.Reverse();
            return result;
        }
    }

    /// <summary>
    /// Bounded summary of the session so far: every question asked (category + text, newest kept when the
    /// budget is exceeded), condensed older turns, and topics discussed. Deterministic — no extra model call.
    /// </summary>
    public string BuildSessionSummary(string? exceptQuestionId = null)
    {
        lock (_gate)
        {
            var lines = _questions.Where(q => q.Id != exceptQuestionId)
                .Select(q => $"- [{q.Category}] {Truncate(q.Text, 140)}")
                .ToList();
            var kept = new List<string>();
            var total = 0;
            for (var i = lines.Count - 1; i >= 0; i--)
            {
                total += lines[i].Length + 1;
                if (total > MaxSummaryChars) break;
                kept.Insert(0, lines[i]);
            }
            var sb = new StringBuilder();
            if (kept.Count > 0)
            {
                var asked = lines.Count + _droppedQuestions;
                sb.Append($"Questions asked so far ({asked}):\n");
                var omitted = asked - kept.Count;
                if (omitted > 0) sb.Append($"- … {omitted} earlier question(s) omitted\n");
                sb.Append(string.Join('\n', kept));
            }
            if (_olderSummary.Count > 0)
            {
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append("Earlier conversation (condensed):\n").Append(string.Join('\n', _olderSummary));
            }
            return sb.ToString();
        }
    }

    /// <summary>Most recent turns, newest last, bounded by <paramref name="maxChars"/> total characters.</summary>
    public IReadOnlyList<ConversationTurn> RecentHistory(int maxChars = 4000)
    {
        lock (_gate)
        {
            var result = new List<ConversationTurn>();
            var total = 0;
            for (var node = _turns.Last; node is not null; node = node.Previous)
            {
                total += node.Value.Text.Length;
                if (total > maxChars && result.Count > 0) break;
                result.Add(new ConversationTurn(node.Value.Speaker, node.Value.Text));
            }
            result.Reverse();
            return result;
        }
    }

    /// <summary>Item counts (for tests and diagnostics): proves memory stays bounded.</summary>
    public (int Turns, int Questions, int Suggestions, int Concepts, int SummaryLines, int Answered) Footprint
    {
        get { lock (_gate) return (_turns.Count, _questions.Count, _suggestions.Count, _concepts.Count, _olderSummary.Count, _answeredUtterances.Count); }
    }

    private void NoteConcept(string concept)
    {
        _concepts.Remove(concept);
        _concepts.Add(concept);
        while (_concepts.Count > MaxConcepts) _concepts.RemoveAt(0);
    }

    /// <summary>Condenses a turn leaving the recent window into one short summary line.</summary>
    private void Condense(ConversationEntry turn)
    {
        var who = turn.Speaker == AudioChannel.Interviewer ? "Interviewer" : "Candidate said";
        var concepts = TechConcepts.Find(turn.Text).Take(3).ToList();
        var line = turn.Speaker == AudioChannel.Interviewer && concepts.Count > 0
            ? $"- Interviewer discussed {string.Join(", ", concepts)}"
            : $"- {who}: {Truncate(turn.Text, 110)}";
        if (_olderSummary.Last?.Value == line) return;
        _olderSummary.AddLast(line);
        while (_olderSummary.Count > MaxOlderSummaryLines || _olderSummary.Sum(l => l.Length + 1) > MaxOlderSummaryChars)
            _olderSummary.RemoveFirst();
        // Answered-utterance ids only matter for recent replays; keep the set bounded too.
        if (_answeredUtterances.Count > 500) _answeredUtterances.Clear();
    }

    private static int WordCount(string s) =>
        s.Count(ScriptDetector.IsHan) is var han && han > 0 ? han / 2 + 1 : s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    private static string Truncate(string s, int max) => s.Length > max ? s[..max] + "…" : s;

    private static bool EndsSentence(string s) => s.Length > 0 && ".。!！".Contains(s[^1]);

    private static string Join(string a, string b) =>
        a.Length > 0 && b.Length > 0 && ScriptDetector.IsHan(a[^1]) && ScriptDetector.IsHan(b[0]) ? a + b : a + " " + b;
}
