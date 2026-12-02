using System.Text.RegularExpressions;

namespace InterviewAssistant.Core.Prompting;

public enum TemplateIssueSeverity { Info, Warning, Error }

public sealed record TemplateIssue(TemplateIssueSeverity Severity, string Message, int Line);

/// <summary>
/// Checks a user prompt template before it is saved. Rendering itself is a plain placeholder
/// substitution (<see cref="PromptComposer.Render"/>): templates can never execute code.
/// </summary>
public static partial class PromptTemplateValidator
{
    [GeneratedRegex(@"\{\{\s*([^{}\s]*)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"\{\{(?![^{}]*\}\})|(?<!\{\{[^{}]*)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex UnbalancedRegex();

    public static IReadOnlyList<TemplateIssue> Validate(string? template)
    {
        var issues = new List<TemplateIssue>();
        if (string.IsNullOrWhiteSpace(template))
        {
            issues.Add(new(TemplateIssueSeverity.Error, "The template is empty.", 1));
            return issues;
        }
        if (template.Length > PromptProfileExchange.MaxTemplateChars)
            issues.Add(new(TemplateIssueSeverity.Error, $"The template exceeds {PromptProfileExchange.MaxTemplateChars:N0} characters.", 1));

        var lines = template.Replace("\r\n", "\n").Split('\n');
        var used = new HashSet<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            foreach (Match m in PlaceholderRegex().Matches(lines[i]))
            {
                var name = m.Groups[1].Value;
                if (PromptVariables.All.Contains(name))
                {
                    used.Add(name);
                    continue;
                }
                var suggestion = PromptVariables.All.OrderBy(v => Distance(v, name.ToLowerInvariant())).First();
                issues.Add(new(TemplateIssueSeverity.Error,
                    name.Length == 0 ? "Empty placeholder {{ }}." : $"Unknown variable {{{{{name}}}}}" + (Distance(suggestion, name.ToLowerInvariant()) <= 3 ? $" — did you mean {{{{{suggestion}}}}}?" : "."),
                    i + 1));
            }
            if (UnbalancedRegex().IsMatch(lines[i]))
                issues.Add(new(TemplateIssueSeverity.Warning, "Unbalanced {{ or }} — it will be sent as literal text.", i + 1));
        }

        if (!used.Contains(PromptVariables.LatestQuestion))
            issues.Add(new(TemplateIssueSeverity.Info, "{{latest_question}} is not used; the question is still sent in the user message.", 0));
        if (!used.Contains(PromptVariables.ConversationHistory) && !used.Contains(PromptVariables.ConversationSummary) && !used.Contains(PromptVariables.SessionSummary))
            issues.Add(new(TemplateIssueSeverity.Warning, "No conversation variable is used, so follow-up questions lose their context.", 0));
        if (!used.Contains(PromptVariables.CandidateProfile))
            issues.Add(new(TemplateIssueSeverity.Info, "{{candidate_profile}} is not used: answers cannot draw on verified experience.", 0));
        return issues;
    }

    public static bool HasErrors(IReadOnlyList<TemplateIssue> issues) => issues.Any(i => i.Severity == TemplateIssueSeverity.Error);

    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }
}

public enum DiffKind { Same, Added, Removed }

public sealed record DiffLine(DiffKind Kind, string Text, int? OldLine, int? NewLine);

/// <summary>Line diff (longest common subsequence) used to compare prompt versions.</summary>
public static class PromptDiff
{
    public const int MaxLines = 2000;

    public static IReadOnlyList<DiffLine> Compare(string? oldText, string? newText)
    {
        var a = Split(oldText);
        var b = Split(newText);
        if (a.Length > MaxLines || b.Length > MaxLines)
            return [new DiffLine(DiffKind.Removed, $"(too long to compare: more than {MaxLines} lines)", null, null)];

        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var result = new List<DiffLine>();
        int x = 0, y = 0;
        while (x < a.Length && y < b.Length)
        {
            if (a[x] == b[y]) { result.Add(new(DiffKind.Same, a[x], x + 1, y + 1)); x++; y++; }
            else if (lcs[x + 1, y] >= lcs[x, y + 1]) { result.Add(new(DiffKind.Removed, a[x], x + 1, null)); x++; }
            else { result.Add(new(DiffKind.Added, b[y], null, y + 1)); y++; }
        }
        while (x < a.Length) { result.Add(new(DiffKind.Removed, a[x], x + 1, null)); x++; }
        while (y < b.Length) { result.Add(new(DiffKind.Added, b[y], null, y + 1)); y++; }
        return result;
    }

    private static string[] Split(string? s) => string.IsNullOrEmpty(s) ? [] : s.Replace("\r\n", "\n").Split('\n');
}
