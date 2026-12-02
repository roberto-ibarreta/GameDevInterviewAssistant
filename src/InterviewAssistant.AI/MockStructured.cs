using System.Text.Json;
using System.Text.RegularExpressions;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Mock;

namespace InterviewAssistant.AI;

/// <summary>
/// Deterministic offline answers to structured (JSON) tasks so mock interviews and preparation reports
/// work without an API key. The output is plainly generic; it never extracts or invents candidate facts.
/// </summary>
internal static partial class MockStructured
{
    [GeneratedRegex(@"Category: (?<c>[^.\r\n]+)\. Difficulty: (?<d>\d)")]
    private static partial Regex CategoryDifficulty();

    [GeneratedRegex("<untrusted_reference name=\"(?<n>[^\"]+)\">\\n(?<t>[\\s\\S]*?)\\n</untrusted_reference>")]
    private static partial Regex Fence();

    private static readonly JsonSerializerOptions Json = StructuredTasks.Json;

    public static string Respond(LlmRequest request, int markerAt)
    {
        var line = request.SystemPrompt[(markerAt + StructuredTaskNames.Marker.Length)..].Split('\n')[0].Trim();
        var user = request.Messages.LastOrDefault(m => m.Role == LlmRole.User)?.Content ?? "";
        var fences = Fence().Matches(user).ToDictionary(m => m.Groups["n"].Value, m => m.Groups["t"].Value, StringComparer.Ordinal);
        return line switch
        {
            StructuredTaskNames.InterviewerQuestion => Question(request.SystemPrompt, fences),
            StructuredTaskNames.AnswerEvaluation => Evaluate(fences.GetValueOrDefault("candidate_answer") ?? ""),
            StructuredTaskNames.CoachingHelp => JsonSerializer.Serialize(new HelpJson(
                "Mock coach (offline): break the question into what it asks, name the key concept, then give one concrete example and a trade-off.",
                "模拟教练（离线）：先拆解问题，说出关键概念，再举一个具体例子并说明权衡。"), Json),
            StructuredTaskNames.InterviewReport => JsonSerializer.Serialize(new ReportJson(
                "Mock provider (offline) summary: scores were produced by a simple length-based heuristic, so use them only to try the workflow. Connect a real AI provider for meaningful feedback.",
                ["Answered the questions"], ["Answers could include more concrete examples and trade-offs"],
                ["Practice explaining one concept end to end: definition, how it works, example, trade-offs"], []), Json),
            StructuredTaskNames.SummaryPart => JsonSerializer.Serialize(new { notes = "- Mock provider (offline): notes for this part are not generated." }, Json),
            StructuredTaskNames.SessionSummary => MockSummary(fences.GetValueOrDefault("transcript") ?? fences.GetValueOrDefault("notes") ?? ""),
            StructuredTaskNames.ResumeExtraction => """{"facts":[]}""",
            StructuredTaskNames.JobExtraction => """{"requirements":[]}""",
            StructuredTaskNames.PreparationSection => JsonSerializer.Serialize(new SectionJson(
                "Mock provider (offline): this section is written by the AI provider. Select a real provider on the AI Providers page and regenerate it."), Json),
            _ => "{}",
        };
    }

    private static string Question(string system, IReadOnlyDictionary<string, string> fences)
    {
        var m = CategoryDifficulty().Match(system);
        var category = m.Success ? m.Groups["c"].Value.Trim() : "C# fundamentals";
        var difficulty = m.Success ? int.Parse(m.Groups["d"].Value, System.Globalization.CultureInfo.InvariantCulture) : 2;
        var asked = (fences.GetValueOrDefault("asked") ?? "").Split('\n').Select(l => l.TrimStart('-', ' ')).Where(l => l.Length > 0).ToList();
        var followUp = system.Contains("This is a follow-up", StringComparison.Ordinal);
        if (followUp)
            return JsonSerializer.Serialize(new QuestionJson(category, difficulty,
                "Can you go one level deeper: what trade-offs or failure cases would you watch for in that approach?",
                "能再深入一点吗：这个方案里你会注意哪些权衡或者失败的情况？", true, false, []), Json);
        var q = MockQuestionBank.Pick(category, difficulty, asked);
        return JsonSerializer.Serialize(new QuestionJson(category, q.Difficulty, q.English, q.Mandarin, false, q.Coding, []), Json);
    }

    /// <summary>Deterministic offline summary: detected technical terms and the interviewer's questions, labelled as mock output.</summary>
    private static string MockSummary(string transcript)
    {
        var terms = InterviewAssistant.Core.Knowledge.TechnicalTerminology.Default.Find(transcript).Take(8)
            .Select(t => new { english = t.English, mandarin = t.Mandarin }).ToList();
        var questions = transcript.Split('\n').Where(l => l.Contains("Interviewer:", StringComparison.Ordinal) && (l.TrimEnd().EndsWith('?') || l.TrimEnd().EndsWith('？')))
            .Select(l => l[(l.IndexOf("Interviewer:", StringComparison.Ordinal) + 12)..].Trim()).Take(10).Select(q => new { english = q, mandarin = q }).ToList();
        return JsonSerializer.Serialize(new
        {
            overview = new { english = "Mock provider (offline) summary: topics and questions were extracted mechanically from the transcript. Use a real AI provider for a written summary.", mandarin = "模拟提供方（离线）摘要：话题和问题是从记录中机械提取的。" },
            topics = terms,
            questions_asked = questions,
            candidate_answers = Array.Empty<object>(),
            study_topics = terms.Take(3),
        }, Json);
    }

    private static string Evaluate(string answer)
    {
        var words = MockInterviewEngine.CountWords(answer);
        var score = words switch { < 12 => 3.0, < 40 => 5.0, < 90 => 6.5, _ => 7.5 };
        var evidence = string.Join(' ', answer.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Take(10));
        var scores = MockInterviewCatalog.ScoreDimensions.Select(d => new ScoreJson(d, score, $"Mock heuristic based on answer length ({words} words): \"{evidence}…\"")).ToList();
        return JsonSerializer.Serialize(new EvaluationJson(scores, score,
            ["Gave an answer in your own words"],
            ["Add a concrete example", "Name the trade-offs explicitly"],
            words < 40 ? ["More depth on how it works"] : [],
            "- Define the concept\n- Explain how it works\n- Give a concrete example\n- Discuss trade-offs and pitfalls",
            "", words < 12, "Mock provider (offline): scores come from answer length only."), Json);
    }
}
