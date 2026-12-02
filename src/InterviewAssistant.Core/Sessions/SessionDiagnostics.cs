using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Sessions;

public sealed record TranscriptionChannelDiagnostics(
    AudioChannel Channel,
    TranscriptionConnectionState State,
    string Message,
    int ReconnectAttempts,
    double? LastFirstPartialLatencyMs,
    double? LastFinalLatencyMs,
    bool HasError);

/// <summary>
/// Measured (not estimated) session latencies and provider state, on the session clock.
/// Thread-safe; read by the Diagnostics page.
/// </summary>
public sealed class SessionDiagnostics
{
    private readonly object _gate = new();
    private readonly Dictionary<AudioChannel, TranscriptionChannelDiagnostics> _channels = [];

    public double? LastQuestionDetectionLatencyMs { get; private set; }
    public double? LastSpeechEndToQuestionMs { get; private set; }

    public void Report(TranscriptionStatus s)
    {
        lock (_gate)
        {
            _channels.TryGetValue(s.Channel, out var prev);
            var latencyOnly = string.IsNullOrEmpty(s.Message) && prev is not null;
            _channels[s.Channel] = new TranscriptionChannelDiagnostics(
                s.Channel, latencyOnly ? prev!.State : s.State, latencyOnly ? prev!.Message : s.Message,
                latencyOnly ? prev!.ReconnectAttempts : s.ReconnectAttempts,
                s.FirstPartialLatencyMs ?? prev?.LastFirstPartialLatencyMs,
                s.FinalLatencyMs ?? prev?.LastFinalLatencyMs,
                latencyOnly ? prev!.HasError : s.IsError);
        }
    }

    public void ReportQuestion(double processingMs, double? speechEndToQuestionMs)
    {
        lock (_gate)
        {
            LastQuestionDetectionLatencyMs = processingMs;
            if (speechEndToQuestionMs is { } v && v >= 0) LastSpeechEndToQuestionMs = v;
        }
    }

    public TranscriptionChannelDiagnostics? Get(AudioChannel channel)
    {
        lock (_gate) return _channels.GetValueOrDefault(channel);
    }

    public const int MaxSamples = 500;
    private readonly List<AnswerTimings> _answers = [];

    public Prompting.ContextStats? LastContext { get; private set; }
    public AnswerTimings? LastAnswer { get; private set; }
    public int AnswersCompleted { get; private set; }
    public int AnswersCancelled { get; private set; }
    public int AnswersFailed { get; private set; }

    private readonly List<double> _retrievalMs = [];

    public Knowledge.KnowledgeContext? LastRetrieval { get; private set; }
    public int RetrievalTimeouts { get; private set; }
    public int RetrievalFailures { get; private set; }

    /// <summary>Records one retrieval (timings, chunks, limitation) for the Diagnostics page.</summary>
    public void ReportRetrieval(Knowledge.KnowledgeContext context)
    {
        lock (_gate)
        {
            LastRetrieval = context;
            _retrievalMs.Add(context.Timings.TotalMs);
            if (_retrievalMs.Count > MaxSamples) _retrievalMs.RemoveAt(0);
        }
    }

    public void ReportRetrievalProblem(bool timeout)
    {
        lock (_gate)
        {
            if (timeout) RetrievalTimeouts++; else RetrievalFailures++;
        }
    }

    public LatencySummary? RetrievalLatency()
    {
        lock (_gate) return LatencySummary.From(_retrievalMs.Order().ToList());
    }

    public void ReportContext(Prompting.ContextStats stats)
    {
        lock (_gate) LastContext = stats;
    }

    public void ReportAnswer(AnswerOutcome outcome, AnswerTimings timings)
    {
        lock (_gate)
        {
            LastAnswer = timings;
            switch (outcome)
            {
                case AnswerOutcome.Completed:
                    AnswersCompleted++;
                    _answers.Add(timings);
                    if (_answers.Count > MaxSamples) _answers.RemoveAt(0);
                    break;
                case AnswerOutcome.Cancelled: AnswersCancelled++; break;
                default: AnswersFailed++; break;
            }
        }
    }

    /// <summary>P50 / P95 / max of a measured metric over completed answers in this session (null when no samples).</summary>
    public LatencySummary? Summarize(Func<AnswerTimings, double?> metric)
    {
        List<double> values;
        lock (_gate) values = _answers.Select(metric).Where(v => v is not null).Select(v => v!.Value).Order().ToList();
        return LatencySummary.From(values);
    }

    public void Reset()
    {
        lock (_gate)
        {
            _channels.Clear();
            LastQuestionDetectionLatencyMs = null;
            LastSpeechEndToQuestionMs = null;
            LastContext = null;
            LastAnswer = null;
            AnswersCompleted = AnswersCancelled = AnswersFailed = 0;
            _answers.Clear();
        }
    }
}

/// <summary>Measured timings of one answer, from question detection to the last token. All in milliseconds.</summary>
public sealed record AnswerTimings
{
    public double? QuestionDetectionMs { get; init; }
    public double ContextAssemblyMs { get; init; }
    public double PromptCompositionMs { get; init; }
    public double? ProviderConnectMs { get; init; }
    public double? FirstTokenMs { get; init; }
    public double? FirstSentenceMs { get; init; }
    public double? FirstMandarinMs { get; init; }
    public double? FirstAlignedPairMs { get; init; }
    public double? TotalMs { get; init; }
    public double PinyinMs { get; init; }
    /// <summary>Knowledge retrieval time (null when retrieval was off).</summary>
    public double? RetrievalMs { get; init; }
    public int KnowledgeChunks { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    /// <summary>Estimated (not provider-reported) prompt size.</summary>
    public int EstimatedPromptTokens { get; init; }
    public string Provider { get; init; } = "";
    public string Model { get; init; } = "";
}

public sealed record LatencySummary(int Count, double P50, double P95, double Max)
{
    public static LatencySummary? From(IReadOnlyList<double> sorted)
    {
        if (sorted.Count == 0) return null;
        double At(double p) => sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
        return new LatencySummary(sorted.Count, At(0.50), At(0.95), sorted[^1]);
    }

    public override string ToString() => $"P50 {P50:F0} ms · P95 {P95:F0} ms · max {Max:F0} ms (n={Count})";
}

/// <summary>IProgress that invokes synchronously (Progress&lt;T&gt; would post to the UI context).</summary>
public sealed class CallbackProgress<T>(Action<T> callback) : IProgress<T>
{
    public void Report(T value) => callback(value);
}
