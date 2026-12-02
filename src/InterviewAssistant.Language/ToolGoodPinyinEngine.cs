using System.Collections;
using System.Reflection;
using ToolGood.Words.Pinyin;

namespace InterviewAssistant.Language;

/// <summary>
/// Thin adapter over ToolGood.Words.Pinyin 3.1.0.4 (MIT). All library access is isolated here.
/// Phrase-span lookup uses the library's internal phrase matcher via reflection; if that is
/// unavailable (library upgrade), <see cref="PhraseSpansAvailable"/> is false and callers fall back
/// to a more conservative uncertainty heuristic. Covered by unit tests against the pinned version.
/// </summary>
internal sealed class ToolGoodPinyinEngine
{
    private readonly object _gate = new();
    private readonly Func<string, IList?>? _findPhrases;
    private readonly PropertyInfo? _startProp, _endProp;
    private readonly Dictionary<char, string[]> _allReadingsCache = [];
    private readonly Dictionary<char, string> _defaultCache = [];

    public ToolGoodPinyinEngine()
    {
        try
        {
            WordsHelper.GetPinyinList("中", true); // forces dictionary initialisation
            var dictType = typeof(WordsHelper).Assembly.GetType("ToolGood.Words.Pinyin.internals.PinyinDict");
            var search = dictType?.GetField("_search", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            var findAll = search?.GetType().GetMethod("FindAll", [typeof(string)]);
            var resultType = typeof(WordsHelper).Assembly.GetType("ToolGood.Words.Pinyin.internals.WordsSearchResult");
            _startProp = resultType?.GetProperty("Start");
            _endProp = resultType?.GetProperty("End");
            if (search is not null && findAll is not null && _startProp is not null && _endProp is not null)
            {
                _findPhrases = text => findAll.Invoke(search, [text]) as IList;
            }
        }
        catch (Exception)
        {
            _findPhrases = null;
        }
    }

    public bool PhraseSpansAvailable => _findPhrases is not null;

    /// <summary>Per-character tone-marked lower-case readings for a pure Han run, using phrase context.</summary>
    public string[] ReadRun(string hanRun)
    {
        lock (_gate)
        {
            var list = WordsHelper.GetPinyinList(hanRun, true);
            var result = new string[hanRun.Length];
            for (var i = 0; i < result.Length; i++)
                result[i] = i < list.Length ? list[i].ToLowerInvariant() : hanRun[i].ToString();
            return result;
        }
    }

    public string DefaultReading(char c)
    {
        lock (_gate)
        {
            if (!_defaultCache.TryGetValue(c, out var r))
            {
                var l = WordsHelper.GetPinyinList(c.ToString(), true);
                r = l.Length > 0 ? l[0].ToLowerInvariant() : c.ToString();
                _defaultCache[c] = r;
            }
            return r;
        }
    }

    public IReadOnlyList<string> AllReadings(char c)
    {
        lock (_gate)
        {
            if (!_allReadingsCache.TryGetValue(c, out var r))
            {
                r = (WordsHelper.GetAllPinyin(c, true) ?? []).Select(s => s.ToLowerInvariant()).Distinct().ToArray();
                _allReadingsCache[c] = r;
            }
            return r;
        }
    }

    /// <summary>Inclusive (start, end) spans of library dictionary phrases found in <paramref name="text"/>.</summary>
    public IReadOnlyList<(int Start, int End)> FindPhrases(string text)
    {
        if (_findPhrases is null) return [];
        lock (_gate)
        {
            try
            {
                var raw = _findPhrases(text);
                if (raw is null) return [];
                var spans = new List<(int, int)>(raw.Count);
                foreach (var r in raw)
                {
                    var s = (int)_startProp!.GetValue(r)!;
                    var e = (int)_endProp!.GetValue(r)!;
                    if (e > s) spans.Add((s, e));
                }
                return spans;
            }
            catch (Exception)
            {
                return [];
            }
        }
    }
}
