using System.Text;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Profiles;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Mock;

public interface IMockInterviewEngine
{
    Task<MockInterviewSession> StartAsync(MockInterviewConfig config, CancellationToken ct);
    Task<MockTurn> AskNextAsync(string sessionId, CancellationToken ct);
    Task<MockTurn> SubmitAnswerAsync(MockTurn turn, string answer, string source, double? transcriptConfidence, CancellationToken ct);
    Task<MockTurn> SkipAsync(MockTurn turn, CancellationToken ct);
    Task<(MockTurn Turn, CoachingHelp Help)> AssistAsync(MockTurn turn, AssistanceKind kind, CancellationToken ct);
    Task<MockInterviewSession> FinishAsync(string sessionId, bool abandoned, CancellationToken ct);
}

public interface IInterviewEvaluationService
{
    Task<TurnEvaluation> EvaluateAsync(MockInterviewConfig config, MockTurn turn, CancellationToken ct);
}

public sealed record CoachingHelp(AssistanceKind Kind, string English, string Mandarin, string Pinyin);

/// <summary>Context the engine needs from outside Core (profiles and jobs live in the database).</summary>
public interface IMockInterviewContext
{
    /// <summary>Approved facts and verified projects of the candidate profile, already projected (never unverified data).</summary>
    Task<CandidateProfile?> GetCandidateAsync(string? profileId, CancellationToken ct);
    Task<JobProfile?> GetJobAsync(string? jobId, CancellationToken ct);
}

/// <summary>
/// AI mock interviewer. The model writes questions and feedback; everything that must be reliable is done
/// in code: adaptive difficulty, follow-up decisions, score clamping, low-confidence rules, assistance
/// tracking, aggregation of the final report, Pinyin (always local) and the progress statistics.
/// No code is executed for coding exercises. Accent and pronunciation are never scored.
/// </summary>
public sealed class MockInterviewEngine(
    GenerationRunner runner,
    IMockInterviewRepository repository,
    IPinyinService pinyin,
    ISettingsService settings,
    IMockInterviewContext context,
    IKnowledgeContextBuilder? knowledge = null,
    TimeProvider? time = null) : IMockInterviewEngine, IInterviewEvaluationService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Answers shorter than this are evaluated with low confidence.</summary>
    public const int MinWordsForConfidentEvaluation = 12;
    public const double LowTranscriptConfidence = 0.6;

    public async Task<MockInterviewSession> StartAsync(MockInterviewConfig config, CancellationToken ct)
    {
        var session = new MockInterviewSession
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = $"{config.EffectiveRole} · {Level(config.Level)} · {_time.GetLocalNow():yyyy-MM-dd HH:mm}",
            Config = config with { Categories = config.Categories.Count > 0 ? config.Categories : ["C# fundamentals"] },
            StartedUtc = _time.GetUtcNow(),
            Status = MockSessionStatus.InProgress,
            Provider = settings.Current.ActiveProvider?.Name ?? "",
            Model = settings.Current.ActiveProvider?.Model ?? "",
        };
        await repository.CreateSessionAsync(session, ct).ConfigureAwait(false);
        return session;
    }

    public static string Level(SeniorityLevel l) => l switch
    {
        SeniorityLevel.Junior => "Junior",
        SeniorityLevel.MidLevel => "Mid-level",
        SeniorityLevel.Senior => "Senior",
        SeniorityLevel.Lead => "Lead",
        _ => "Principal",
    };

    // ---------------- Question progression (deterministic) ----------------

    public sealed record NextStep(string Category, int Difficulty, bool FollowUp, string? FollowUpFocus);

    public static int BaseDifficulty(SeniorityLevel level) => level switch
    {
        SeniorityLevel.Junior => 1,
        SeniorityLevel.MidLevel => 2,
        SeniorityLevel.Senior => 3,
        _ => 4,
    };

    /// <summary>Decides category, difficulty and whether to follow up, from the turns so far.</summary>
    public static NextStep PlanNext(MockInterviewConfig config, IReadOnlyList<MockTurn> turns)
    {
        var baseline = BaseDifficulty(config.Level);
        var main = turns.Where(t => !t.Question.IsFollowUp).ToList();
        var last = turns.LastOrDefault();
        var difficulty = last?.Question.Difficulty ?? baseline;
        if (last is not null)
        {
            if (last.Skipped) difficulty--;
            else if (last.Evaluation is { LowConfidence: false } e)
            {
                if (e.Overall >= 7.5 && !e.Assisted) difficulty++;
                else if (e.Overall <= 4.5) difficulty--;
            }
        }
        difficulty = Math.Clamp(difficulty, Math.Max(1, baseline - 1), Math.Min(5, baseline + 1));

        // One follow-up at most per main question, when the answer was partial or missed concepts.
        if (last is { Skipped: false, Question.IsFollowUp: false, Evaluation: { } ev } && (ev.MissingConcepts.Count > 0 || ev.Overall is > 4.5 and < 7.5))
            return new NextStep(last.Question.Category, last.Question.Difficulty, true, ev.MissingConcepts.FirstOrDefault());

        var category = config.Categories[main.Count % config.Categories.Count];
        return new NextStep(category, difficulty, false, null);
    }

    public static bool IsComplete(MockInterviewConfig config, IReadOnlyList<MockTurn> turns) =>
        turns.Count(t => !t.Question.IsFollowUp && (t.AnsweredUtc is not null || t.Skipped)) >= config.PlannedQuestions;

    public async Task<MockTurn> AskNextAsync(string sessionId, CancellationToken ct)
    {
        var session = await repository.GetSessionAsync(sessionId, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("Mock interview not found.");
        var turns = await repository.GetTurnsAsync(sessionId, ct).ConfigureAwait(false);
        var step = PlanNext(session.Config, turns);
        var question = await GenerateQuestionAsync(session.Config, turns, step, ct).ConfigureAwait(false);
        var turn = new MockTurn { SessionId = sessionId, Sequence = turns.Count + 1, Question = question, AskedUtc = _time.GetUtcNow() };
        var id = await repository.AddTurnAsync(turn, ct).ConfigureAwait(false);
        return turn with { Id = id };
    }

    private async Task<MockQuestion> GenerateQuestionAsync(MockInterviewConfig config, IReadOnlyList<MockTurn> turns, NextStep step, CancellationToken ct)
    {
        var s = settings.Current;
        var candidate = await context.GetCandidateAsync(config.CandidateProfileId, ct).ConfigureAwait(false);
        var job = await context.GetJobAsync(config.JobProfileId, ct).ConfigureAwait(false);
        var asked = turns.Select(t => t.Question.English).ToList();
        var kc = await RetrieveAsync(config, job, $"{step.Category} {step.FollowUpFocus} {job?.Engine} {job?.NetworkingTechnology}", ct).ConfigureAwait(false);

        var instructions = new StringBuilder()
            .AppendLine($"You are a professional technical interviewer for the role \"{Prompting.PromptComposer.Plain(config.EffectiveRole)}\" at {Level(config.Level)} level.")
            .AppendLine($"Write the next interview question. Category: {step.Category}. Difficulty: {step.Difficulty} on a 1-5 scale.")
            .AppendLine("Ask exactly one clear question, as an interviewer would say it aloud. Do not include the answer or hints.")
            .AppendLine("Never claim the candidate did something; only ask about projects listed in the verified candidate facts, and phrase it as a question.")
            .AppendLine("For a coding exercise, describe the task precisely; the candidate answers in text, nothing is executed.")
            .AppendLine("Write \"english\" always, and \"mandarin\" as a natural Simplified Chinese version of the same question (keep common English technical terms).")
            .AppendLine("Do not repeat or rephrase questions already asked.");
        if (step.FollowUp)
            instructions.AppendLine($"This is a follow-up on the previous answer{(step.FollowUpFocus is { } f ? $"; probe this missing or weak point: {Prompting.PromptComposer.Plain(f)}" : "")}. Keep the same category.");
        if (kc is { Snippets.Count: > 0 }) instructions.AppendLine("You may base the question on the reference snippets; list the citations you used in \"sources\".");
        var system = StructuredTasks.SystemPrompt(StructuredTaskNames.InterviewerQuestion, instructions.ToString(),
            """{"category":"...","difficulty":3,"english":"...","mandarin":"...","is_follow_up":false,"is_coding_exercise":false,"sources":["K1"]}""");

        var user = new StringBuilder();
        if (job is not null) user.AppendLine("Job:").AppendLine(StructuredTasks.Fence("job", JobSummary(job)));
        if (candidate is not null && !CandidateProjection.IsEmpty(candidate))
            user.AppendLine("Verified candidate facts (approved by the candidate):").AppendLine(StructuredTasks.Fence("candidate_profile", CandidateSummary(candidate)));
        if (asked.Count > 0) user.AppendLine("Questions already asked:").AppendLine(StructuredTasks.Fence("asked", string.Join("\n", asked.Select(a => "- " + a))));
        if (step.FollowUp && turns.LastOrDefault() is { } prev)
            user.AppendLine("Previous question and the candidate's answer:").AppendLine(StructuredTasks.Fence("previous_answer", $"Q: {prev.Question.English}\nA: {prev.Answer}"));
        if (kc is { Snippets.Count: > 0 }) user.AppendLine("Reference snippets:").AppendLine(StructuredTasks.Fence("retrieved_knowledge", FormatSnippets(kc)));
        user.AppendLine($"Question number: {turns.Count + 1}. Respond with the JSON object only.");

        var (result, text) = await StructuredTasks.RunAsync(runner, s, LlmTask.MockInterview, system, user.ToString(), ct, 600).ConfigureAwait(false);
        var json = result.Outcome == GenerationOutcome.Completed ? StructuredTasks.Parse<QuestionJson>(text) : null;
        if (json is null || string.IsNullOrWhiteSpace(json.English))
        {
            ct.ThrowIfCancellationRequested();
            // Offline fallback, clearly labelled.
            var b = MockQuestionBank.Pick(step.Category, step.Difficulty, asked);
            return new MockQuestion
            {
                Category = step.Category, Difficulty = b.Difficulty, English = b.English, Mandarin = b.Mandarin, Pinyin = PinyinOf(b.Mandarin, s),
                IsCodingExercise = b.Coding, IsFollowUp = false, Sources = ["offline question bank" + (result.Error is { } e ? $" (AI unavailable: {e})" : "")],
            };
        }
        var mandarin = (json.Mandarin ?? "").Trim();
        var valid = kc?.Sources.Select(x => x.Citation).ToHashSet() ?? [];
        return new MockQuestion
        {
            Category = step.Category,
            Difficulty = Math.Clamp(json.Difficulty ?? step.Difficulty, 1, 5),
            English = json.English.Trim(),
            Mandarin = mandarin,
            Pinyin = PinyinOf(mandarin, s),
            IsFollowUp = step.FollowUp,
            IsCodingExercise = json.IsCodingExercise ?? step.Category == "Coding exercise",
            // Only citations that were actually provided are kept (the model cannot invent sources).
            Sources = (json.Sources ?? []).Where(valid.Contains).Distinct().ToList(),
        };
    }

    // ---------------- Answers, evaluation and assistance ----------------

    public async Task<MockTurn> SubmitAnswerAsync(MockTurn turn, string answer, string source, double? transcriptConfidence, CancellationToken ct)
    {
        var session = await repository.GetSessionAsync(turn.SessionId, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("Mock interview not found.");
        var answered = turn with { Answer = answer.Trim(), AnswerSource = source, TranscriptConfidence = transcriptConfidence, AnsweredUtc = _time.GetUtcNow() };
        await repository.UpdateTurnAsync(answered, ct).ConfigureAwait(false);
        var evaluation = await EvaluateAsync(session.Config, answered, ct).ConfigureAwait(false);
        var final = answered with { Evaluation = evaluation };
        await repository.UpdateTurnAsync(final, ct).ConfigureAwait(false);
        return final;
    }

    public async Task<MockTurn> SkipAsync(MockTurn turn, CancellationToken ct)
    {
        var skipped = turn with { Skipped = true, AnsweredUtc = _time.GetUtcNow() };
        await repository.UpdateTurnAsync(skipped, ct).ConfigureAwait(false);
        return skipped;
    }

    public async Task<TurnEvaluation> EvaluateAsync(MockInterviewConfig config, MockTurn turn, CancellationToken ct)
    {
        var s = settings.Current;
        var words = CountWords(turn.Answer);
        var lowTranscript = turn.TranscriptConfidence is { } c && c < LowTranscriptConfidence;
        var assisted = turn.AssistanceUsed.Count > 0;
        if (words == 0)
            return new TurnEvaluation { LowConfidence = true, ConfidenceNote = "No answer was given, so nothing was scored.", Assisted = assisted };

        var job = await context.GetJobAsync(config.JobProfileId, ct).ConfigureAwait(false);
        var kc = await RetrieveAsync(config, job, turn.Question.English, ct).ConfigureAwait(false);
        var coaching = config.CoachingLanguage switch
        {
            CoachingLanguage.Mandarin => "Write \"coaching_note\" in Simplified Chinese.",
            CoachingLanguage.Both => "Write \"coaching_note\" in Simplified Chinese (the rest in English).",
            _ => "Leave \"coaching_note\" empty.",
        };
        var system = StructuredTasks.SystemPrompt(StructuredTaskNames.AnswerEvaluation,
            $"""
            Evaluate the candidate's answer to the interview question for a {Level(config.Level)} {Prompting.PromptComposer.Plain(config.EffectiveRole)}.
            Score each dimension from 0 to 10: {string.Join(", ", MockInterviewCatalog.ScoreDimensions)}.
            Every score needs "evidence": a short quote or paraphrase of what the candidate said that justifies it. Do not score what was not said.
            Judge content only. Never penalize accent, pronunciation, non-native grammar or speech-recognition errors.
            List concrete strengths, improvements and missing concepts, and outline a strong answer ("model_answer_outline") in 3-6 short points.
            Set "low_confidence" when the answer is too short or unclear to judge, or when the transcript may contain recognition errors, and explain in "confidence_note".
            Use the reference snippets for technical accuracy when relevant. {coaching}
            """,
            """{"scores":[{"dimension":"Technical accuracy","score":7,"evidence":"..."}],"overall":7,"strengths":["..."],"improvements":["..."],"missing_concepts":["..."],"model_answer_outline":"...","coaching_note":"...","low_confidence":false,"confidence_note":""}""");
        var user = new StringBuilder()
            .AppendLine($"Category: {turn.Question.Category}. Difficulty: {turn.Question.Difficulty}/5.{(turn.Question.IsCodingExercise ? " Coding exercise (code was not executed; judge correctness by reading)." : "")}")
            .AppendLine("Question:").AppendLine(StructuredTasks.Fence("question", turn.Question.English))
            .AppendLine($"Answer ({(turn.AnswerSource == "voice" ? "transcribed from speech" : "typed")}{(turn.TranscriptConfidence is { } tc ? $", transcription confidence {tc:0.00}" : "")}):")
            .AppendLine(StructuredTasks.Fence("candidate_answer", turn.Answer));
        if (kc is { Snippets.Count: > 0 }) user.AppendLine("Reference snippets:").AppendLine(StructuredTasks.Fence("retrieved_knowledge", FormatSnippets(kc)));

        var (result, text) = await StructuredTasks.RunAsync(runner, s, LlmTask.PracticeFeedback, system, user.ToString(), ct, 1500).ConfigureAwait(false);
        var json = result.Outcome == GenerationOutcome.Completed ? StructuredTasks.Parse<EvaluationJson>(text) : null;
        if (json is null)
            return new TurnEvaluation
            {
                LowConfidence = true, Assisted = assisted,
                ConfidenceNote = result.Outcome == GenerationOutcome.Completed ? "The evaluator's response could not be read, so no score was given." : $"Evaluation unavailable: {result.Error}",
            };
        return Normalize(json, words, lowTranscript, assisted, s);
    }

    /// <summary>Clamps and validates the model's evaluation; enforces evidence and the low-confidence rules.</summary>
    public TurnEvaluation Normalize(EvaluationJson json, int words, bool lowTranscript, bool assisted, AppSettings s)
    {
        var scores = (json.Scores ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x.Dimension) && x.Score is not null)
            .Select(x => new DimensionScore(Canonical(x.Dimension!), Math.Round(Math.Clamp(x.Score!.Value, 0, 10), 1),
                string.IsNullOrWhiteSpace(x.Evidence) ? "(no evidence given — treat as indicative)" : x.Evidence!.Trim()))
            .GroupBy(x => x.Dimension).Select(g => g.First()).ToList();
        var missingEvidence = scores.Count(x => x.Evidence.StartsWith("(no evidence", StringComparison.Ordinal));
        var overall = scores.Count > 0 ? Math.Round(scores.Average(x => x.Score), 1) : Math.Clamp(json.Overall ?? 0, 0, 10);
        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(json.ConfidenceNote)) notes.Add(json.ConfidenceNote.Trim());
        if (words < MinWordsForConfidentEvaluation) notes.Add($"The answer is short ({words} words), so the scores are indicative only.");
        if (lowTranscript) notes.Add("Speech recognition confidence was low; the transcript may not match what you said.");
        if (missingEvidence > 0) notes.Add($"{missingEvidence} score(s) came without evidence.");
        var note = (json.CoachingNote ?? "").Trim();
        return new TurnEvaluation
        {
            Scores = scores,
            Overall = overall,
            Strengths = Clean(json.Strengths),
            Improvements = Clean(json.Improvements),
            MissingConcepts = Clean(json.MissingConcepts),
            ModelAnswerOutline = (json.ModelAnswerOutline ?? "").Trim(),
            CoachingNote = note,
            CoachingNotePinyin = PinyinOf(note, s),
            LowConfidence = (json.LowConfidence ?? false) || words < MinWordsForConfidentEvaluation || lowTranscript || scores.Count == 0 || missingEvidence > scores.Count / 2,
            ConfidenceNote = string.Join(" ", notes),
            Assisted = assisted,
        };
    }

    public async Task<(MockTurn Turn, CoachingHelp Help)> AssistAsync(MockTurn turn, AssistanceKind kind, CancellationToken ct)
    {
        var session = await repository.GetSessionAsync(turn.SessionId, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("Mock interview not found.");
        var s = settings.Current;
        var job = await context.GetJobAsync(session.Config.JobProfileId, ct).ConfigureAwait(false);
        var kc = await RetrieveAsync(session.Config, job, turn.Question.English, ct).ConfigureAwait(false);
        var what = kind switch
        {
            AssistanceKind.Hint => "Give one short hint that points in the right direction without giving the answer.",
            AssistanceKind.KeyConcepts => "List the 3-5 key concepts a good answer should cover, as short phrases, without explaining them fully.",
            AssistanceKind.Clarification => "Rephrase the question more clearly and say what the interviewer is most likely looking for.",
            AssistanceKind.Example => "Give a short, generic example scenario that illustrates the topic. Do not present it as the candidate's experience.",
            AssistanceKind.Simpler => "Restate the question in simpler words.",
            _ => "Restate the question with more detail and context.",
        };
        var system = StructuredTasks.SystemPrompt(StructuredTaskNames.CoachingHelp,
            $"You are a supportive interview coach. {what} Keep it under 80 words. Write \"english\" and \"mandarin\" (natural Simplified Chinese with common English technical terms kept).",
            """{"english":"...","mandarin":"..."}""");
        var user = "Interview question:\n" + StructuredTasks.Fence("question", turn.Question.English)
                   + (kc is { Snippets.Count: > 0 } ? "\nReference snippets:\n" + StructuredTasks.Fence("retrieved_knowledge", FormatSnippets(kc)) : "");
        var (result, text) = await StructuredTasks.RunAsync(runner, s, LlmTask.MockInterview, system, user, ct, 400).ConfigureAwait(false);
        var json = result.Outcome == GenerationOutcome.Completed ? StructuredTasks.Parse<HelpJson>(text) : null;
        var help = json is null || string.IsNullOrWhiteSpace(json.English) && string.IsNullOrWhiteSpace(json.Mandarin)
            ? new CoachingHelp(kind, $"Help is unavailable right now ({result.Error ?? "unreadable response"}).", "", "")
            : new CoachingHelp(kind, (json.English ?? "").Trim(), (json.Mandarin ?? "").Trim(), PinyinOf(json.Mandarin ?? "", s));
        // Every request for help is recorded, so the answer is marked as assisted.
        var updated = turn with { AssistanceUsed = turn.AssistanceUsed.Append(kind).ToList() };
        await repository.UpdateTurnAsync(updated, ct).ConfigureAwait(false);
        return (updated, help);
    }

    // ---------------- Report ----------------

    public async Task<MockInterviewSession> FinishAsync(string sessionId, bool abandoned, CancellationToken ct)
    {
        var session = await repository.GetSessionAsync(sessionId, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("Mock interview not found.");
        var turns = await repository.GetTurnsAsync(sessionId, ct).ConfigureAwait(false);
        var report = Aggregate(turns, _time.GetUtcNow(), pinyin, settings.Current);
        if (report.QuestionsAnswered > 0)
        {
            var narrative = await NarrativeAsync(session, turns, ct).ConfigureAwait(false);
            if (narrative is not null)
            {
                var extraVocab = (narrative.Vocabulary ?? []).Where(v => !string.IsNullOrWhiteSpace(v.English) && !string.IsNullOrWhiteSpace(v.Mandarin))
                    .Select(v => new VocabularyItem(v.English!.Trim(), v.Mandarin!.Trim(), PinyinOf(v.Mandarin!, settings.Current)));
                report = report with
                {
                    Summary = (narrative.Summary ?? "").Trim(),
                    Strengths = Clean(narrative.Strengths).Concat(report.Strengths).Distinct().Take(8).ToList(),
                    Weaknesses = Clean(narrative.Weaknesses).Concat(report.Weaknesses).Distinct().Take(8).ToList(),
                    StudyRecommendations = Clean(narrative.StudyRecommendations).Take(8).ToList(),
                    Vocabulary = report.Vocabulary.Concat(extraVocab).DistinctBy(v => v.English.ToLowerInvariant()).Take(30).ToList(),
                };
            }
        }
        if (string.IsNullOrWhiteSpace(report.Summary))
            report = report with { Summary = report.QuestionsAnswered == 0 ? "No questions were answered." : "Summary unavailable (the AI provider did not return one); the scores below are computed from the evaluated answers." };
        var final = session with
        {
            EndedUtc = _time.GetUtcNow(),
            Status = abandoned ? MockSessionStatus.Abandoned : MockSessionStatus.Completed,
            OverallScore = report.OverallScore,
            Report = report,
        };
        await repository.UpdateSessionAsync(final, ct).ConfigureAwait(false);
        return final;
    }

    /// <summary>Deterministic part of the report: averages, counts, weakest areas and bilingual vocabulary from the questions.</summary>
    public static MockInterviewReport Aggregate(IReadOnlyList<MockTurn> turns, DateTimeOffset now, IPinyinService pinyin, AppSettings settings)
    {
        var evaluated = turns.Where(t => t.Evaluation is { Scores.Count: > 0 }).ToList();
        var dims = evaluated.SelectMany(t => t.Evaluation!.Scores).GroupBy(s => s.Dimension)
            .Select(g => new DimensionScore(g.Key, Math.Round(g.Average(x => x.Score), 1), $"{g.Count()} answer(s)")).ToList();
        var categories = evaluated.GroupBy(t => t.Question.Category)
            .Select(g => new CategoryScore(g.Key, Math.Round(g.Average(t => t.Evaluation!.Overall), 1), g.Count())).OrderBy(c => c.Score).ToList();
        var weaknesses = dims.Where(d => d.Score < 6).OrderBy(d => d.Score).Select(d => $"{d.Dimension} averaged {d.Score:0.0}/10")
            .Concat(evaluated.SelectMany(t => t.Evaluation!.MissingConcepts).GroupBy(m => m, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Take(4).Select(g => $"Missing concept: {g.Key}"))
            .ToList();
        var strengths = dims.Where(d => d.Score >= 7.5).OrderByDescending(d => d.Score).Select(d => $"{d.Dimension} averaged {d.Score:0.0}/10").ToList();
        var vocab = TechnicalTerminology.Default.Find(string.Join("\n", turns.Select(t => t.Question.English + " " + t.Answer)))
            .Select(e => new VocabularyItem(e.English, e.Mandarin, PinyinOf(e.Mandarin, settings, pinyin))).Take(20).ToList();
        return new MockInterviewReport
        {
            OverallScore = evaluated.Count > 0 ? Math.Round(evaluated.Average(t => t.Evaluation!.Overall), 1) : null,
            DimensionAverages = dims,
            CategoryScores = categories,
            Strengths = strengths,
            Weaknesses = weaknesses,
            Vocabulary = vocab,
            QuestionsAsked = turns.Count,
            QuestionsAnswered = turns.Count(t => !t.Skipped && !string.IsNullOrWhiteSpace(t.Answer)),
            AssistedAnswers = turns.Count(t => t.AssistanceUsed.Count > 0),
            GeneratedUtc = now,
        };
    }

    private async Task<ReportJson?> NarrativeAsync(MockInterviewSession session, IReadOnlyList<MockTurn> turns, CancellationToken ct)
    {
        var transcript = new StringBuilder();
        foreach (var t in turns.Where(t => !t.Skipped))
        {
            transcript.AppendLine($"Q{t.Sequence} [{t.Question.Category}, difficulty {t.Question.Difficulty}{(t.AssistanceUsed.Count > 0 ? ", assisted" : "")}]: {t.Question.English}");
            transcript.AppendLine($"A: {Truncate(t.Answer, 800)}");
            if (t.Evaluation is { } e) transcript.AppendLine($"Score {e.Overall:0.0}/10. Improvements: {string.Join("; ", e.Improvements.Take(3))}");
        }
        var system = StructuredTasks.SystemPrompt(StructuredTaskNames.InterviewReport,
            $"""
            Write the post-interview coaching summary for a {Level(session.Config.Level)} {Prompting.PromptComposer.Plain(session.Config.EffectiveRole)} practice interview.
            Base it only on the transcript and scores provided. 2-4 sentence "summary", up to 5 strengths, 5 weaknesses and 6 concrete study recommendations.
            Add up to 10 technical "vocabulary" items that appeared in the interview with their Simplified Chinese term.
            This is practice feedback, not a hiring decision. Do not comment on accent or pronunciation.
            """,
            """{"summary":"...","strengths":["..."],"weaknesses":["..."],"study_recommendations":["..."],"vocabulary":[{"english":"...","mandarin":"..."}]}""");
        var (result, text) = await StructuredTasks.RunAsync(runner, settings.Current, LlmTask.MockInterview, system,
            "Interview transcript and scores:\n" + StructuredTasks.Fence("interview", transcript.ToString()), ct, 1200).ConfigureAwait(false);
        return result.Outcome == GenerationOutcome.Completed ? StructuredTasks.Parse<ReportJson>(text) : null;
    }

    // ---------------- Progress (computed from stored sessions only) ----------------

    public sealed record ProgressPoint(DateTimeOffset StartedUtc, string Title, double? Overall, int Answered);

    public sealed record DimensionTrend(string Dimension, double? First, double? Latest, int Sessions)
    {
        public double? Change => First is { } f && Latest is { } l && Sessions >= 2 ? Math.Round(l - f, 1) : null;
    }

    public sealed record ProgressSummary(IReadOnlyList<ProgressPoint> Points, IReadOnlyList<DimensionTrend> Trends, string Note);

    public static ProgressSummary ComputeProgress(IReadOnlyList<MockInterviewSession> sessions)
    {
        var done = sessions.Where(s => s.Report is not null && s.Status == MockSessionStatus.Completed).OrderBy(s => s.StartedUtc).ToList();
        var points = done.Select(s => new ProgressPoint(s.StartedUtc, s.Title, s.OverallScore, s.Report!.QuestionsAnswered)).ToList();
        var dims = done.SelectMany(s => s.Report!.DimensionAverages.Select(d => (s.StartedUtc, d))).GroupBy(x => x.d.Dimension)
            .Select(g =>
            {
                var ordered = g.OrderBy(x => x.StartedUtc).ToList();
                return new DimensionTrend(g.Key, ordered[0].d.Score, ordered[^1].d.Score, ordered.Count);
            }).ToList();
        var note = done.Count switch
        {
            0 => "No completed mock interviews yet.",
            1 => "One completed mock interview: complete at least two to see a trend.",
            _ => $"Computed from {done.Count} completed mock interviews. Scores are AI-assisted practice assessments; small changes are within normal variation.",
        };
        return new ProgressSummary(points, dims, note);
    }

    // ---------------- Helpers ----------------

    private async Task<KnowledgeContext?> RetrieveAsync(MockInterviewConfig config, JobProfile? job, string query, CancellationToken ct)
    {
        var s = settings.Current;
        if (knowledge is null || !config.UseKnowledge || !s.Knowledge.Enabled || !s.Knowledge.UseInMockInterviews || string.IsNullOrWhiteSpace(query)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Math.Max(s.Knowledge.RetrievalTimeoutMs, 1000));
        try
        {
            return await knowledge.BuildAsync(new KnowledgeRequest
            {
                Question = query,
                Role = config.EffectiveRole,
                Engine = string.IsNullOrWhiteSpace(job?.Engine) ? null : job!.Engine,
                EngineVersion = string.IsNullOrWhiteSpace(job?.EngineVersion) ? null : job!.EngineVersion,
                Framework = string.IsNullOrWhiteSpace(job?.NetworkingTechnology) ? null : job!.NetworkingTechnology,
                CollectionIds = job is { CollectionIds.Count: > 0 } ? job.CollectionIds : null,
                ActiveProfileId = config.CandidateProfileId,
            }, s.Knowledge with { MaxChunks = Math.Min(s.Knowledge.MaxChunks, 3), TokenBudget = Math.Min(s.Knowledge.TokenBudget, 600) }, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static string FormatSnippets(KnowledgeContext kc) =>
        string.Join("\n\n", kc.Snippets.Select(s => $"[{s.Source}]\n{s.Text}")) + (kc.Cautions.Count > 0 ? "\n" + string.Join("\n", kc.Cautions.Select(c => "Caution: " + c)) : "");

    public static string JobSummary(JobProfile job)
    {
        var sb = new StringBuilder();
        void Add(string l, string? v) { if (!string.IsNullOrWhiteSpace(v)) sb.AppendLine($"{l}: {v.Trim()}"); }
        Add("Position", job.PositionTitle);
        Add("Company", job.CompanyName);
        Add("Seniority", job.Seniority);
        Add("Engine", $"{job.Engine} {job.EngineVersion}".Trim());
        Add("Networking", job.NetworkingTechnology);
        Add("Responsibilities", Truncate(job.Responsibilities, 1500));
        Add("Description", Truncate(job.JobDescription, 3000));
        return sb.ToString();
    }

    public static string CandidateSummary(CandidateProfile c) =>
        string.Join("\n", new[] { c.Headline, c.VerifiedExperience, c.Skills, c.Projects }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => Truncate(x, 1500)));

    private static string Canonical(string dimension) =>
        MockInterviewCatalog.ScoreDimensions.FirstOrDefault(d => d.Equals(dimension.Trim(), StringComparison.OrdinalIgnoreCase)) ?? dimension.Trim();

    private static List<string> Clean(IEnumerable<string>? items) =>
        (items ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().Take(10).ToList();

    public static int CountWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var latin = text.Split((char[])[' ', '\n', '\t', ',', '.', ';', ':', '!', '?'], StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsAsciiLetterOrDigit));
        // Roughly 1.5 Han characters per word, so Mandarin answers are not judged "too short".
        var han = text.Count(Conversation.ScriptDetector.IsHan);
        return latin + (int)Math.Round(han / 1.5);
    }

    private string PinyinOf(string mandarin, AppSettings s) => PinyinOf(mandarin, s, pinyin);

    private static string PinyinOf(string mandarin, AppSettings s, IPinyinService pinyin) =>
        string.IsNullOrWhiteSpace(mandarin) || !mandarin.Any(Conversation.ScriptDetector.IsHan) ? "" : pinyin.Render(pinyin.Convert(mandarin), s.Language.PinyinFormat);

    private static string Truncate(string? s, int max) => string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max] + "…";
}
