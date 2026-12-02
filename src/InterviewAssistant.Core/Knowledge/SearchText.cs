using System.Text;
using InterviewAssistant.Core.Conversation;

namespace InterviewAssistant.Core.Knowledge;

/// <summary>
/// Turns English, Mandarin and mixed text into search tokens for the SQLite FTS5 index (which only
/// splits on whitespace / punctuation and would otherwise treat a whole Chinese sentence as one token):
/// <list type="bullet">
/// <item>Latin words: lower-cased, light plural stemming, camelCase / PascalCase API names also split into parts;
///       "C#" → "csharp", ".NET" → "dotnet", "C++" → "cpp".</item>
/// <item>Chinese: overlapping character bigrams (a single isolated character is kept as a unigram).</item>
/// <item>Terminology tags shared by all language variants of a technical term (cross-language matching).</item>
/// </list>
/// The same function is used for documents and queries, so they always tokenize identically.
/// </summary>
public static class SearchText
{
    private static readonly HashSet<string> Stopwords =
    [
        "a", "an", "the", "and", "or", "of", "to", "in", "on", "for", "with", "is", "are", "was", "were", "be", "been", "it", "its",
        "this", "that", "these", "those", "as", "at", "by", "from", "how", "what", "why", "when", "which", "who", "do", "does", "did",
        "you", "your", "we", "our", "i", "me", "my", "can", "could", "would", "should", "will", "about", "into", "than", "then",
        "there", "their", "they", "them", "if", "but", "not", "no", "so", "also", "use", "using", "used", "way", "tell",
        "does", "work", "works", "working", "explain", "difference", "between", "good", "best", "better", "get", "make", "need", "want",
        "know", "like", "thing", "things", "happen", "happens", "really", "please", "describe", "give", "example", "versus", "vs",
        "的", "了", "和", "是", "在", "有", "我", "你", "他", "她", "它", "这", "那", "就", "也", "都", "吗", "呢", "吧", "啊",
        // Chinese question / filler bigrams (Chinese text is indexed as bigrams).
        "怎么", "什么", "为什", "如何", "哪些", "哪个", "可以", "应该", "是否", "一下", "这个", "那个", "我们", "你们", "他们", "有什", "么是", "是什",
        "么用", "怎样", "么样", "一个", "的是", "是怎", "么做", "么工", "工作", "作的", "有哪", "请问", "能不", "不能", "会不", "不会",
    ];

    public static IReadOnlyList<string> Tokenize(string? text, TechnicalTerminology? terminology = null, bool includeTags = true)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return tokens;
        var t = text.Replace("C#", " csharp ", StringComparison.OrdinalIgnoreCase)
            .Replace(".NET", " dotnet ", StringComparison.OrdinalIgnoreCase)
            .Replace("C++", " cpp ", StringComparison.OrdinalIgnoreCase);

        var word = new StringBuilder();
        var han = new StringBuilder();
        void FlushWord()
        {
            if (word.Length == 0) return;
            AddLatin(word.ToString(), tokens);
            word.Clear();
        }
        void FlushHan()
        {
            if (han.Length == 0) return;
            if (han.Length == 1) AddToken(han.ToString(), tokens);
            else for (var i = 0; i < han.Length - 1; i++) AddToken(han.ToString(i, 2), tokens);
            han.Clear();
        }

        foreach (var c in t)
        {
            if (ScriptDetector.IsHan(c))
            {
                FlushWord();
                han.Append(c);
            }
            else if (char.IsAsciiLetterOrDigit(c) || (c is '_' && word.Length > 0))
            {
                FlushHan();
                word.Append(c);
            }
            else
            {
                FlushWord();
                FlushHan();
            }
        }
        FlushWord();
        FlushHan();

        if (includeTags)
            foreach (var term in (terminology ?? TechnicalTerminology.Default).Find(text))
                tokens.Add(term.Tag);
        return tokens;
    }

    /// <summary>Space-separated tokens for the FTS index column.</summary>
    public static string Normalize(string? text, TechnicalTerminology? terminology = null) =>
        string.Join(' ', Tokenize(text, terminology));

    /// <summary>FTS5 MATCH expression: any of the distinct query tokens, each quoted (no FTS syntax injection).</summary>
    public static string ToFtsQuery(IEnumerable<string> tokens)
    {
        var distinct = tokens.Where(t => t.Length > 0).Distinct().Take(64).ToList();
        return distinct.Count == 0 ? "" : string.Join(" OR ", distinct.Select(t => "\"" + t.Replace("\"", "") + "\""));
    }

    private static void AddLatin(string raw, List<string> tokens)
    {
        var parts = SplitIdentifier(raw);
        var whole = Stem(raw.ToLowerInvariant().Replace("_", ""));
        AddToken(whole, tokens);
        if (parts.Count > 1)
            foreach (var p in parts)
                AddToken(Stem(p.ToLowerInvariant()), tokens);
    }

    private static void AddToken(string token, List<string> tokens)
    {
        if (token.Length == 0 || Stopwords.Contains(token)) return;
        if (token.Length == 1 && char.IsAsciiLetter(token[0])) return;
        tokens.Add(token);
    }

    /// <summary>"MultiplayerSynchronizer" → ["Multiplayer", "Synchronizer"], "move_and_slide" → ["move", "and", "slide"].</summary>
    internal static List<string> SplitIdentifier(string s)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '_')
            {
                if (current.Length > 0) parts.Add(current.ToString());
                current.Clear();
                continue;
            }
            var boundary = current.Length > 0 && char.IsUpper(c) && (char.IsLower(s[i - 1]) || (i + 1 < s.Length && char.IsLower(s[i + 1]) && char.IsUpper(s[i - 1])));
            if (boundary)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            current.Append(c);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts.Where(p => p.Length > 1).ToList();
    }

    /// <summary>Minimal, predictable English stemming: plurals and "-ing" (stem of at least 4 letters).</summary>
    internal static string Stem(string w)
    {
        if (w.Length >= 7 && w.EndsWith("ing", StringComparison.Ordinal) && w.All(char.IsAsciiLetter)) w = w[..^3];
        if (w.Length > 4 && w.EndsWith("ies", StringComparison.Ordinal)) return w[..^3] + "y";
        if (w.Length > 4 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal) && !w.EndsWith("us", StringComparison.Ordinal)) return w[..^1];
        return w;
    }
}
