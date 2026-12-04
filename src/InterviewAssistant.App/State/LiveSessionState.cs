using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;

namespace InterviewAssistant.App.State;

/// <summary>
/// Single source of truth for what the session page and the overlay display. Mutated only on the
/// UI thread by <see cref="Services.SessionRunner"/>. Collections are bounded.
/// </summary>
public sealed partial class LiveSessionState : ObservableObject
{
    public const int MaxTranscriptLines = 400;
    public const int MaxAnswers = 30;

    private readonly IPinyinService _pinyin;
    private readonly Dictionary<string, TranscriptLineViewModel> _openLines = [];
    private readonly Dictionary<string, Core.Knowledge.KnowledgeContext> _pendingSources = [];

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private bool _aiAuthorized;
    [ObservableProperty] private bool _transcriptionOnly;
    [ObservableProperty] private bool _privacyMode;
    [ObservableProperty] private string _sessionName = "";
    [ObservableProperty] private string _elapsed = "00:00";
    [ObservableProperty] private string _interviewerCaption = "";
    [ObservableProperty] private string _candidateCaption = "";
    [ObservableProperty] private DetectedQuestion? _currentQuestion;
    [ObservableProperty] private AnswerViewModel? _currentAnswer;
    [ObservableProperty] private string _providerStatus = "Idle";
    [ObservableProperty] private bool _providerHealthy = true;
    [ObservableProperty] private string _lastMetrics = "";
    [ObservableProperty] private GenerationStatus _generation = GenerationStatus.Idle;
    /// <summary>The running session is a Live Coding session (the overlay shows Say + Code).</summary>
    [ObservableProperty] private bool _isCodingSession;
    /// <summary>Live Coding page strip summary for the overlay ("3 pages · sending in 3 s").</summary>
    [ObservableProperty] private string _codingPagesText = "";
    /// <summary>Measured delay between an event being created by the coordinator and applied on the UI thread.</summary>
    [ObservableProperty] private double? _lastUiLatencyMs;

    public LiveSessionState(DisplayState display, IPinyinService pinyin)
    {
        Display = display;
        _pinyin = pinyin;
    }

    public DisplayState Display { get; }
    public ObservableCollection<TranscriptLineViewModel> Transcript { get; } = [];
    public ObservableCollection<AnswerViewModel> Answers { get; } = [];
    public ObservableCollection<string> StatusLog { get; } = [];

    // ---- Problems the user must see (not just a status-log line) ----

    private sealed record Problem(string Source, string Message, bool Stopped);
    /// <summary>Active problems by key (one per transcription channel, one for AI, one for the session). Bounded by the key set.</summary>
    private readonly Dictionary<string, Problem> _problems = [];

    /// <summary>What is going wrong right now, one line per distinct problem; empty when everything works.</summary>
    [ObservableProperty] private string _alertText = "";
    /// <summary>True when something stopped for good (e.g. transcription failed); false for problems that may recover.</summary>
    [ObservableProperty] private bool _alertIsError;
    public bool HasAlert => AlertText.Length > 0;
    partial void OnAlertTextChanged(string value) => OnPropertyChanged(nameof(HasAlert));

    private void SetProblem(string key, string source, string message, bool stopped = false)
    {
        // A channel that stopped stays reported even if a late event for it arrives.
        if (_problems.TryGetValue(key, out var existing) && existing.Stopped && !stopped) return;
        _problems[key] = new Problem(source, message, stopped);
        UpdateAlert();
    }

    private void ClearProblem(string key)
    {
        if (_problems.TryGetValue(key, out var p) && !p.Stopped && _problems.Remove(key)) UpdateAlert();
    }

    private void UpdateAlert()
    {
        // Both channels usually fail for the same reason (key, credits): show it once.
        AlertText = string.Join("\n", _problems.Values
            .GroupBy(p => p.Message)
            .Select(g => $"{string.Join(" + ", g.Select(p => p.Source).Distinct())}: {g.Key}"));
        AlertIsError = _problems.Values.Any(p => p.Stopped);
    }

    private static string ChannelKey(AudioChannel c) => $"tx:{c}";
    private static string ChannelSource(AudioChannel c) => c == AudioChannel.Interviewer ? "Interviewer transcription" : "Microphone transcription";

    /// <summary>Overlay text while no suggestion exists yet.</summary>
    public string WaitingText => IsCodingSession
        ? "Capture the code with the Live Coding capture hotkey, or wait for the interviewer's question…"
        : "Waiting for the interviewer's question…";
    partial void OnIsCodingSessionChanged(bool value) => OnPropertyChanged(nameof(WaitingText));

    public string RecordingStatus => !IsRunning ? "Not recording" : IsPaused ? "Paused" : "Recording";
    public string ModeText => !IsRunning ? "" : TranscriptionOnly ? "Transcription only" : AiAuthorized ? "AI assistance authorized" : "AI assistance off";

    /// <summary>Status line shared by the session page and the overlay.</summary>
    public string GenerationText => Generation switch
    {
        GenerationStatus.Listening => "Listening",
        GenerationStatus.Transcribing => "Transcribing",
        GenerationStatus.ProcessingConversation => "Processing conversation",
        GenerationStatus.Generating => "Generating response",
        GenerationStatus.Streaming => "Streaming response",
        GenerationStatus.Completed => "Completed",
        GenerationStatus.Cancelled => "Cancelled",
        GenerationStatus.ProviderUnavailable => "Provider unavailable",
        GenerationStatus.Paused => "Paused",
        GenerationStatus.TranscriptionOnly => "Transcription only",
        _ => "Idle",
    };

    partial void OnGenerationChanged(GenerationStatus value) => OnPropertyChanged(nameof(GenerationText));
    partial void OnIsRunningChanged(bool value) { OnPropertyChanged(nameof(RecordingStatus)); OnPropertyChanged(nameof(ModeText)); }
    partial void OnIsPausedChanged(bool value) => OnPropertyChanged(nameof(RecordingStatus));
    partial void OnAiAuthorizedChanged(bool value) => OnPropertyChanged(nameof(ModeText));
    partial void OnTranscriptionOnlyChanged(bool value) => OnPropertyChanged(nameof(ModeText));

    public void Reset()
    {
        Transcript.Clear();
        Answers.Clear();
        StatusLog.Clear();
        _problems.Clear();
        UpdateAlert();
        _openLines.Clear();
        _pendingSources.Clear();
        InterviewerCaption = CandidateCaption = "";
        CurrentQuestion = null;
        CurrentAnswer = null;
        LastMetrics = "";
        Elapsed = "00:00";
        ProviderStatus = "Idle";
        ProviderHealthy = true;
        Generation = GenerationStatus.Idle;
        LastUiLatencyMs = null;
        IsCodingSession = false;
        CodingPagesText = "";
    }

    /// <summary>What the session is doing when no answer is in progress.</summary>
    private GenerationStatus Resting => !IsRunning ? GenerationStatus.Idle : IsPaused ? GenerationStatus.Paused
        : TranscriptionOnly || !AiAuthorized ? GenerationStatus.TranscriptionOnly : GenerationStatus.Listening;

    private bool AnswerInProgress => Generation is GenerationStatus.ProcessingConversation or GenerationStatus.Generating or GenerationStatus.Streaming;

    public void Apply(SessionEvent e)
    {
        if (e is AnswerLineEvent { IsComplete: true })
            LastUiLatencyMs = System.Diagnostics.Stopwatch.GetElapsedTime(e.CreatedTimestamp).TotalMilliseconds;
        switch (e)
        {
            case SessionStartedEvent s:
                IsRunning = true;
                IsPaused = false;
                SessionName = s.Name;
                AiAuthorized = s.AiAuthorized;
                TranscriptionOnly = s.TranscriptionOnly;
                Generation = Resting;
                break;
            case SessionStoppedEvent:
                IsRunning = false;
                IsPaused = false;
                if (CurrentAnswer is { IsStreaming: true } a) a.Status = AnswerStatus.Cancelled;
                Generation = GenerationStatus.Idle;
                break;
            case SessionModeChangedEvent m:
                AiAuthorized = m.AiAuthorized;
                TranscriptionOnly = m.TranscriptionOnly;
                IsPaused = m.Paused;
                if (!AnswerInProgress) Generation = Resting;
                break;
            case TranscriptEvent t:
                ApplyTranscript(t.Update);
                if (t.Update.IsFinal) ClearProblem(ChannelKey(t.Update.Channel)); // transcription works again
                if (!AnswerInProgress) Generation = t.Update.IsFinal ? Resting : GenerationStatus.Transcribing;
                break;
            case QuestionDetectedEvent q:
                CurrentQuestion = q.Question;
                if (AiAuthorized && !TranscriptionOnly && !IsPaused) Generation = GenerationStatus.ProcessingConversation;
                break;
            case AnswerStartedEvent started:
                StartAnswer(started);
                if (_pendingSources.Remove(started.AnswerId, out var pending)) CurrentAnswer?.SetKnowledge(pending);
                break;
            case AnswerSourcesEvent sources:
                // Sources arrive before the answer starts; keep them until its view model exists.
                if (Answers.FirstOrDefault(a => a.Id == sources.AnswerId) is { } target) target.SetKnowledge(sources.Knowledge);
                else
                {
                    if (_pendingSources.Count > 16) _pendingSources.Clear();
                    _pendingSources[sources.AnswerId] = sources.Knowledge;
                }
                break;
            case AnswerLineEvent line:
                Answers.FirstOrDefault(a => a.Id == line.AnswerId)?.Apply(line);
                if (CurrentAnswer?.Id == line.AnswerId) Generation = GenerationStatus.Streaming;
                break;
            case CodeUpdatedEvent code:
                Answers.FirstOrDefault(a => a.Id == code.AnswerId)?.ApplyCode(code);
                if (CurrentAnswer?.Id == code.AnswerId) Generation = GenerationStatus.Streaming;
                break;
            case AnswerFinishedEvent finished:
                if (Answers.FirstOrDefault(a => a.Id == finished.AnswerId) is { } answer)
                {
                    answer.Finish(finished);
                    if (finished.Outcome == AnswerOutcome.Completed) LastMetrics = answer.MetricsText;
                }
                if (finished.Outcome == AnswerOutcome.Failed)
                {
                    Log($"Answer failed: {finished.Error}");
                    SetProblem("ai", "AI suggestion", $"failed — {finished.Error}");
                }
                else if (finished.Outcome == AnswerOutcome.Completed) ClearProblem("ai");
                if (CurrentAnswer?.Id == finished.AnswerId)
                    Generation = finished.Outcome switch
                    {
                        AnswerOutcome.Completed => GenerationStatus.Completed,
                        AnswerOutcome.Cancelled => GenerationStatus.Cancelled,
                        _ => GenerationStatus.ProviderUnavailable,
                    };
                break;
            case StatusEvent st:
                if (st.Component.StartsWith("AI", StringComparison.Ordinal))
                {
                    ProviderStatus = st.Message;
                    ProviderHealthy = st.Healthy;
                    if (!st.Healthy) SetProblem("ai", "AI suggestion", st.Message);
                }
                else if (st.Channel is { } ch)
                {
                    if (!st.Healthy) SetProblem(ChannelKey(ch), ChannelSource(ch), st.Message, stopped: st.ConnectionState == TranscriptionConnectionState.Failed);
                    else if (st.ConnectionState == TranscriptionConnectionState.Connected) ClearProblem(ChannelKey(ch));
                }
                else if (!st.Healthy) SetProblem("session:" + st.Component, st.Component, st.Message, stopped: true);
                Log($"{st.Component}: {st.Message}");
                break;
        }
    }

    private void StartAnswer(AnswerStartedEvent started)
    {
        var existing = Answers.FirstOrDefault(a => a.Id == started.AnswerId);
        if (existing is not null)
        {
            existing.Restart(started.ProviderName); // failover attempt
            return;
        }
        var vm = new AnswerViewModel(started.AnswerId, started.Question, Display, _pinyin)
        {
            ProviderName = started.ProviderName,
            Variant = started.Variant,
            Language = started.Language,
            IsCoding = started.IsCoding,
            // Shorter / more detail / alternative re-answer a spoken question; coding suggestions regenerate from the page.
            CanRegenerate = !started.IsCoding,
        };
        Answers.Insert(0, vm);
        while (Answers.Count > MaxAnswers) Answers.RemoveAt(Answers.Count - 1);
        CurrentAnswer = vm;
        Generation = GenerationStatus.Generating;
        ProviderStatus = $"{started.ProviderName} · {started.Model}";
        ProviderHealthy = true;
    }

    private void ApplyTranscript(TranscriptUpdate u)
    {
        if (u.Channel == AudioChannel.Interviewer) InterviewerCaption = u.Text;
        else CandidateCaption = u.Text;

        var key = $"{u.Channel}:{u.UtteranceId}";
        if (!_openLines.TryGetValue(key, out var line))
        {
            line = new TranscriptLineViewModel(u.UtteranceId, u.Channel, u.Start);
            _openLines[key] = line;
            Transcript.Add(line);
            while (Transcript.Count > MaxTranscriptLines)
            {
                var removed = Transcript[0];
                Transcript.RemoveAt(0);
                _openLines.Remove($"{removed.Channel}:{removed.UtteranceId}");
            }
        }
        line.Text = u.Text;
        line.Language = u.Language;
        if (u.IsFinal)
        {
            line.IsFinal = true;
            _openLines.Remove(key);
        }
    }

    private void Log(string message)
    {
        StatusLog.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
        while (StatusLog.Count > 100) StatusLog.RemoveAt(StatusLog.Count - 1);
    }
}

public enum GenerationStatus
{
    Idle,
    Listening,
    Transcribing,
    ProcessingConversation,
    Generating,
    Streaming,
    Completed,
    Cancelled,
    ProviderUnavailable,
    Paused,
    TranscriptionOnly,
}
