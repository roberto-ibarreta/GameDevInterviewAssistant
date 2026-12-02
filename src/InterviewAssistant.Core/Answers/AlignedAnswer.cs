namespace InterviewAssistant.Core.Answers;

/// <summary>One aligned bilingual unit: English and Mandarin text sharing a protocol index.</summary>
public sealed class AlignedPair(AnswerPartKind kind, int index)
{
    public AnswerPartKind Kind { get; } = kind;
    public int Index { get; } = index;
    public string? English { get; set; }
    public string? Mandarin { get; set; }
}

/// <summary>Accumulates completed protocol lines into aligned bilingual pairs.</summary>
public sealed class AlignedAnswer
{
    private readonly List<AlignedPair> _pairs = [];
    private readonly List<string> _raw = [];

    public IReadOnlyList<AlignedPair> Pairs => _pairs;
    public IReadOnlyList<string> RawLines => _raw;

    public AlignedPair? Apply(AnswerLineCompleted line)
    {
        if (line.Kind == AnswerPartKind.Raw)
        {
            _raw.Add(line.Text);
            return null;
        }
        var pair = _pairs.FirstOrDefault(p => p.Kind == line.Kind && p.Index == line.Index);
        if (pair is null)
        {
            pair = new AlignedPair(line.Kind, line.Index);
            _pairs.Add(pair);
        }
        if (line.Lang == AnswerLang.Mandarin) pair.Mandarin = line.Text;
        else pair.English = line.Text;
        return pair;
    }

    public IEnumerable<AlignedPair> Of(AnswerPartKind kind) => _pairs.Where(p => p.Kind == kind).OrderBy(p => p.Index);

    public string JoinEnglish(AnswerPartKind kind = AnswerPartKind.Answer) =>
        string.Join(" ", Of(kind).Select(p => p.English).Where(s => !string.IsNullOrEmpty(s)));

    public string JoinMandarin(AnswerPartKind kind = AnswerPartKind.Answer) =>
        string.Concat(Of(kind).Select(p => p.Mandarin).Where(s => !string.IsNullOrEmpty(s)));
}
