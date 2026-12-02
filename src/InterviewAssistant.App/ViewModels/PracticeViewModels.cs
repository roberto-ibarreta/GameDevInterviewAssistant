using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.Services;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Profiles;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Storage;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

public sealed partial class CategoryChoice(string name, bool selected) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] private bool _isSelected = selected;
}

/// <summary>Display model for one question / answer / evaluation.</summary>
public sealed class TurnViewModel(MockTurn turn, MockInterviewConfig config)
{
    public MockTurn Turn { get; } = turn;
    private MockQuestion Q => Turn.Question;

    /// <summary>Mixed interviews alternate the spoken language: odd questions in English, even in Mandarin.</summary>
    public bool PrimaryIsMandarin => config.InterviewLanguage == InterviewLanguage.Mandarin
                                     || (config.InterviewLanguage == InterviewLanguage.Mixed && Turn.Sequence % 2 == 0);
    public bool HasMandarin => !string.IsNullOrWhiteSpace(Q.Mandarin);
    public string PrimaryText => PrimaryIsMandarin && HasMandarin ? Q.Mandarin : Q.English;
    public string PrimaryPinyin => PrimaryIsMandarin && HasMandarin && config.ShowPinyin ? Q.Pinyin : "";
    /// <summary>The other language, shown separately and labelled as a translation.</summary>
    public string Translation => PrimaryIsMandarin && HasMandarin ? Q.English : config.CoachingLanguage != CoachingLanguage.English ? Q.Mandarin : "";
    public string TranslationPinyin => !PrimaryIsMandarin && config.ShowPinyin && config.CoachingLanguage != CoachingLanguage.English ? Q.Pinyin : "";
    public string Meta => $"Q{Turn.Sequence} · {Q.Category} · difficulty {Q.Difficulty}/5" + (Q.IsFollowUp ? " · follow-up" : "") + (Q.IsCodingExercise ? " · coding exercise (not executed)" : "")
                          + (Q.Sources.Count > 0 ? $" · sources: {string.Join(", ", Q.Sources)}" : "");
    public string Answer => Turn.Skipped ? "(skipped)" : Turn.Answer;
    public string AnswerMeta => Turn.Skipped ? "" : (Turn.AnswerSource == "voice" ? "Voice answer" + (Turn.TranscriptConfidence is { } c ? $" · transcript confidence {c:0.00}" : "") : "Typed answer")
                                                  + (Turn.AssistanceUsed.Count > 0 ? $" · assisted ({string.Join(", ", Turn.AssistanceUsed)})" : "");
    public TurnEvaluation? Evaluation => Turn.Evaluation;
    public bool HasEvaluation => Turn.Evaluation is { Scores.Count: > 0 } || Turn.Evaluation is { LowConfidence: true };
    public string Overall => Turn.Evaluation is { Scores.Count: > 0 } e ? $"{e.Overall:0.0}/10" : "—";
    public IReadOnlyList<DimensionScore> Scores => Turn.Evaluation?.Scores ?? [];
    public string Strengths => Bullets(Turn.Evaluation?.Strengths);
    public string Improvements => Bullets(Turn.Evaluation?.Improvements);
    public string Missing => Bullets(Turn.Evaluation?.MissingConcepts);
    public string ModelAnswer => Turn.Evaluation?.ModelAnswerOutline ?? "";
    public string CoachingNote => Turn.Evaluation?.CoachingNote ?? "";
    public string CoachingNotePinyin => config.ShowPinyin ? Turn.Evaluation?.CoachingNotePinyin ?? "" : "";
    public string ConfidenceNote => Turn.Evaluation is { } e ? (e.LowConfidence ? "Low confidence: " : "") + e.ConfidenceNote : "";

    private static string Bullets(IReadOnlyList<string>? items) => items is { Count: > 0 } ? string.Join("\n", items.Select(i => "• " + i)) : "";
}

public sealed partial class MockInterviewViewModel : PageViewModel
{
    private readonly MockInterviewEngine _engine;
    private readonly SqliteMockInterviewRepository _repository;
    private readonly ProfileService _profiles;
    private readonly SqliteJobProfileRepository _jobs;
    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly VoiceAnswerRecorder _recorder;
    private readonly SpeechService _speech;
    private CancellationTokenSource? _cts;
    private readonly IExportDialogService? _export;

    // Setup
    [ObservableProperty] private string _role = MockInterviewCatalog.Roles[0];
    [ObservableProperty] private string _customRole = "";
    [ObservableProperty] private SeniorityLevel _level = SeniorityLevel.MidLevel;
    [ObservableProperty] private int _duration = 30;
    [ObservableProperty] private MockInterviewMode _mode = MockInterviewMode.Text;
    [ObservableProperty] private InterviewLanguage _interviewLanguage = InterviewLanguage.English;
    [ObservableProperty] private CoachingLanguage _coachingLanguage = CoachingLanguage.English;
    [ObservableProperty] private bool _showPinyin = true;
    [ObservableProperty] private bool _speakQuestions;
    [ObservableProperty] private bool _useKnowledge = true;
    [ObservableProperty] private bool _recordingConsent;
    [ObservableProperty] private Option<string?>? _candidate;
    [ObservableProperty] private Option<string?>? _job;

    // Interview
    [ObservableProperty] private string _view = "Setup";
    [ObservableProperty] private MockInterviewSession? _session;
    [ObservableProperty] private TurnViewModel? _current;
    [ObservableProperty] private string _answerText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyText = "";
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private string _helpEnglish = "";
    [ObservableProperty] private string _helpMandarin = "";
    [ObservableProperty] private string _helpPinyin = "";
    [ObservableProperty] private bool _canAnswer;
    [ObservableProperty] private bool _awaitingNext;
    [ObservableProperty] private bool _isComplete;
    [ObservableProperty] private string _message = "";

    // Report / history
    [ObservableProperty] private MockInterviewReport? _report;
    [ObservableProperty] private MockInterviewSession? _selectedHistory;
    [ObservableProperty] private string _historyRole = "";
    [ObservableProperty] private string _historyCategory = "";
    [ObservableProperty] private string _progressNote = "";

    public MockInterviewViewModel(MockInterviewEngine engine, SqliteMockInterviewRepository repository, ProfileService profiles, SqliteJobProfileRepository jobs,
        ISettingsService settings, IDialogService dialogs, VoiceAnswerRecorder recorder, SpeechService speech, IExportDialogService? export = null)
    {
        _export = export;
        _engine = engine;
        _repository = repository;
        _profiles = profiles;
        _jobs = jobs;
        _settings = settings;
        _dialogs = dialogs;
        _recorder = recorder;
        _speech = speech;
        foreach (var c in MockInterviewCatalog.Categories) CategoryChoices.Add(new CategoryChoice(c, c is "C# fundamentals" or "Unity engine" or "Multiplayer networking"));
        _recorder.PartialText += t => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => { if (IsRecording) AnswerText = t; });
    }

    public override string Title => "Mock Interview";
    public override string Section => "Workspace";
    public override string Subtitle => "Practice with an AI interviewer: adaptive questions, coaching help and an AI-assisted assessment.";
    public override SymbolRegular Icon => SymbolRegular.ChatMultiple24;

    public IReadOnlyList<string> Roles { get; } = [.. MockInterviewCatalog.Roles, "Custom"];
    public IReadOnlyList<SeniorityLevel> Levels { get; } = Enum.GetValues<SeniorityLevel>();
    public IReadOnlyList<int> Durations { get; } = MockInterviewCatalog.Durations;
    public IReadOnlyList<MockInterviewMode> Modes { get; } = Enum.GetValues<MockInterviewMode>();
    public IReadOnlyList<InterviewLanguage> InterviewLanguages { get; } = Enum.GetValues<InterviewLanguage>();
    public IReadOnlyList<CoachingLanguage> CoachingLanguages { get; } = Enum.GetValues<CoachingLanguage>();
    public ObservableCollection<CategoryChoice> CategoryChoices { get; } = [];
    public ObservableCollection<Option<string?>> CandidateOptions { get; } = [];
    public ObservableCollection<Option<string?>> JobOptions { get; } = [];
    public ObservableCollection<TurnViewModel> Turns { get; } = [];
    public ObservableCollection<MockInterviewSession> History { get; } = [];
    public ObservableCollection<MockInterviewEngine.DimensionTrend> Trends { get; } = [];
    public IReadOnlyList<string> HistoryRoles => ["", .. MockInterviewCatalog.Roles];
    public IReadOnlyList<string> HistoryCategories => ["", .. MockInterviewCatalog.Categories];
    public string Disclaimer => MockDisclaimer.Text;
    public string ProviderLine => _settings.Current.ActiveProvider is { } p
        ? $"Interviewer: {p.Name} ({p.Model})" + (p.Kind == Core.Models.LlmProviderKind.Mock ? " — offline mock: scores are a length heuristic, use a real provider for real feedback." : "")
        : "No AI provider: questions come from the offline bank and answers cannot be evaluated.";
    public bool IsVoiceMode => Mode == MockInterviewMode.Voice;
    public bool IsCoachingMode => Mode == MockInterviewMode.Coaching;
    public bool IsCustomRole => Role == "Custom";

    partial void OnModeChanged(MockInterviewMode value)
    {
        OnPropertyChanged(nameof(IsVoiceMode));
        OnPropertyChanged(nameof(IsCoachingMode));
    }

    partial void OnRoleChanged(string value) => OnPropertyChanged(nameof(IsCustomRole));

    public bool IsSetup => View == "Setup";
    public bool IsInterview => View == "Interview";
    public bool IsReport => View == "Report";
    public bool IsHistory => View == "History";

    partial void OnViewChanged(string value)
    {
        OnPropertyChanged(nameof(IsSetup));
        OnPropertyChanged(nameof(IsInterview));
        OnPropertyChanged(nameof(IsReport));
        OnPropertyChanged(nameof(IsHistory));
    }

    public override async Task OnNavigatedToAsync()
    {
        OnPropertyChanged(nameof(ProviderLine));
        var keepC = Candidate?.Value ?? _settings.Current.ActiveCandidateProfileId;
        var keepJ = Job?.Value ?? _settings.Current.ActiveJobProfileId;
        CandidateOptions.Clear();
        CandidateOptions.Add(new Option<string?>(null, "(none)"));
        foreach (var p in await _profiles.Profiles.ListAsync()) CandidateOptions.Add(new Option<string?>(p.Id, p.Name));
        Candidate = CandidateOptions.FirstOrDefault(o => o.Value == keepC) ?? CandidateOptions[0];
        JobOptions.Clear();
        JobOptions.Add(new Option<string?>(null, "(none)"));
        foreach (var j in await _jobs.ListAsync()) JobOptions.Add(new Option<string?>(j.Id, j.DisplayName));
        Job = JobOptions.FirstOrDefault(o => o.Value == keepJ) ?? JobOptions[0];
        await LoadHistoryAsync();
    }

    private MockInterviewConfig Config() => new()
    {
        Role = Role == "Custom" ? MockInterviewCatalog.Roles[0] : Role,
        CustomRole = Role == "Custom" ? CustomRole.Trim() : "",
        Level = Level,
        Categories = CategoryChoices.Where(c => c.IsSelected).Select(c => c.Name).ToList(),
        DurationMinutes = Duration,
        Mode = Mode,
        InterviewLanguage = InterviewLanguage,
        CoachingLanguage = CoachingLanguage,
        ShowPinyin = ShowPinyin,
        SpeakQuestions = SpeakQuestions,
        UseKnowledge = UseKnowledge,
        CandidateProfileId = Candidate?.Value,
        JobProfileId = Job?.Value,
    };

    [RelayCommand]
    private async Task StartAsync()
    {
        var config = Config();
        if (config.Categories.Count == 0) { Message = "Select at least one question category."; return; }
        if (Role == "Custom" && string.IsNullOrWhiteSpace(CustomRole)) { Message = "Enter the custom role."; return; }
        if (Mode == MockInterviewMode.Voice && !RecordingConsent) { Message = "Voice mode records your microphone: confirm recording consent first."; return; }
        Turns.Clear();
        Report = null;
        IsComplete = false;
        await BusyAsync("Starting…", async ct =>
        {
            Session = await _engine.StartAsync(config, ct);
            View = "Interview";
            await NextQuestionAsync(ct);
        });
    }

    private async Task NextQuestionAsync(CancellationToken ct)
    {
        ClearHelp();
        AnswerText = "";
        var turn = await _engine.AskNextAsync(Session!.Id, ct);
        Current = new TurnViewModel(turn, Session.Config);
        CanAnswer = true;
        AwaitingNext = false;
        UpdateProgress();
        if (Session.Config.SpeakQuestions) Speak();
    }

    private void UpdateProgress()
    {
        var answeredMain = Turns.Count(t => !t.Turn.Question.IsFollowUp);
        ProgressText = $"{answeredMain} of about {Session!.Config.PlannedQuestions} main questions done · {Session.Config.EffectiveRole} · {MockInterviewEngine.Level(Session.Config.Level)}";
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (Current is null || Session is null) return;
        if (IsRecording) await ToggleRecordingAsync();
        if (string.IsNullOrWhiteSpace(AnswerText)) { Message = "Type or record an answer, or skip the question."; return; }
        var turn = Current.Turn;
        var source = _lastVoiceText is not null && AnswerText.Trim() == _lastVoiceText ? "voice" : "typed";
        var confidence = source == "voice" ? _lastVoiceConfidence : null;
        CanAnswer = false;
        await BusyAsync("Evaluating your answer…", async ct =>
        {
            var done = await _engine.SubmitAnswerAsync(turn, AnswerText, source, confidence, ct);
            Current = new TurnViewModel(done, Session.Config);
            Turns.Add(Current);
            AfterTurn();
        });
        _lastVoiceText = null;
    }

    [RelayCommand]
    private async Task SkipAsync()
    {
        if (Current is null || Session is null) return;
        CanAnswer = false;
        var skipped = await _engine.SkipAsync(Current.Turn, default);
        Current = new TurnViewModel(skipped, Session.Config);
        Turns.Add(Current);
        AfterTurn();
    }

    private void AfterTurn()
    {
        IsComplete = MockInterviewEngine.IsComplete(Session!.Config, Turns.Select(t => t.Turn).ToList());
        AwaitingNext = !IsComplete;
        UpdateProgress();
    }

    [RelayCommand]
    private async Task NextAsync()
    {
        if (Session is null) return;
        await BusyAsync("Preparing the next question…", NextQuestionAsync);
    }

    [RelayCommand]
    private async Task AssistAsync(AssistanceKind kind)
    {
        if (Current is null || Session is null || !CanAnswer) return;
        await BusyAsync("Asking the coach…", async ct =>
        {
            var (turn, help) = await _engine.AssistAsync(Current.Turn, kind, ct);
            Current = new TurnViewModel(turn, Session.Config);
            HelpEnglish = Session.Config.CoachingLanguage == CoachingLanguage.Mandarin ? "" : help.English;
            HelpMandarin = Session.Config.CoachingLanguage == CoachingLanguage.English ? "" : help.Mandarin;
            HelpPinyin = Session.Config.ShowPinyin && HelpMandarin.Length > 0 ? help.Pinyin : "";
            Message = "Help used: this answer will be marked as assisted.";
        });
    }

    private string? _lastVoiceText;
    private double? _lastVoiceConfidence;

    [RelayCommand]
    private async Task ToggleRecordingAsync()
    {
        try
        {
            if (!IsRecording)
            {
                await _recorder.StartAsync(RecordingConsent);
                IsRecording = true;
                Message = "Recording… speak your answer, then stop recording.";
            }
            else
            {
                IsRecording = false;
                var (text, confidence) = await _recorder.StopAsync();
                _lastVoiceText = text;
                _lastVoiceConfidence = confidence;
                AnswerText = text;
                Message = text.Length == 0 ? "Nothing was transcribed. Check the microphone and transcription settings." : "Transcribed. Edit if needed (edited answers count as typed), then submit.";
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Core.Abstractions.SessionNotReadyException)
        {
            IsRecording = false;
            _dialogs.Error("Voice answer", ex.Message);
        }
    }

    [RelayCommand]
    private void Speak()
    {
        if (Current is null) return;
        var ok = _speech.Speak(Current.PrimaryText, Current.PrimaryIsMandarin ? "zh" : "en");
        if (!ok) Message = Current.PrimaryIsMandarin ? "No Chinese text-to-speech voice is installed in Windows (Settings › Time & language › Speech)." : "No English text-to-speech voice is available.";
    }

    [RelayCommand]
    private async Task FinishAsync()
    {
        if (Session is null) return;
        if (IsRecording) await ToggleRecordingAsync();
        _speech.Stop();
        var abandoned = !IsComplete && Turns.Count == 0;
        await BusyAsync("Writing the report…", async ct =>
        {
            // An unanswered current question is recorded as skipped.
            if (Current is { Turn.AnsweredUtc: null, Turn.Skipped: false } open) await _engine.SkipAsync(open.Turn, ct);
            Session = await _engine.FinishAsync(Session.Id, abandoned, ct);
            Report = Session.Report;
            View = "Report";
        });
        await LoadHistoryAsync();
    }

    [RelayCommand]
    private void ExportReport()
    {
        if (Session is null || _export is null) return;
        var data = new Core.Export.MockExportData
        {
            Session = Session, Turns = Turns.Select(t => t.Turn).ToList(),
            CandidateName = CandidateOptions.FirstOrDefault(o => o.Value is not null && o.Value == Session.Config.CandidateProfileId)?.Label,
            JobTitle = JobOptions.FirstOrDefault(o => o.Value is not null && o.Value == Session.Config.JobProfileId)?.Label,
        };
        _export.Show(new ExportSource(Session.Title, Session.StartedUtc, (b, o) => b.Build(data, o, DateTimeOffset.UtcNow), IsMock: true));
    }

    [RelayCommand]
    private void NewInterview()
    {
        Session = null;
        Current = null;
        Turns.Clear();
        Report = null;
        View = "Setup";
    }

    [RelayCommand]
    private void ShowHistory() => View = "History";

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    private void ClearHelp() => HelpEnglish = HelpMandarin = HelpPinyin = "";

    private async Task BusyAsync(string text, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyText = text;
        Message = "";
        _cts = new CancellationTokenSource();
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            Message = "Cancelled.";
            CanAnswer = Current is { Turn.AnsweredUtc: null };
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Message = ex.Message;
            CanAnswer = Current is { Turn.AnsweredUtc: null };
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
            _cts.Dispose();
            _cts = null;
        }
    }

    // ---- History & progress ----

    partial void OnHistoryRoleChanged(string value) => _ = LoadHistoryAsync();
    partial void OnHistoryCategoryChanged(string value) => _ = LoadHistoryAsync();

    private async Task LoadHistoryAsync()
    {
        var all = await _repository.ListSessionsAsync(new MockSessionFilter
        {
            Role = string.IsNullOrWhiteSpace(HistoryRole) ? null : HistoryRole,
            Category = string.IsNullOrWhiteSpace(HistoryCategory) ? null : HistoryCategory,
        });
        History.Clear();
        foreach (var s in all) History.Add(s);
        var progress = MockInterviewEngine.ComputeProgress(all);
        Trends.Clear();
        foreach (var t in progress.Trends) Trends.Add(t);
        ProgressNote = progress.Note;
    }

    [RelayCommand]
    private async Task OpenHistoryAsync()
    {
        if (SelectedHistory is null) return;
        Session = SelectedHistory;
        Report = SelectedHistory.Report;
        Turns.Clear();
        foreach (var t in await _repository.GetTurnsAsync(SelectedHistory.Id)) Turns.Add(new TurnViewModel(t, SelectedHistory.Config));
        View = "Report";
    }

    [RelayCommand]
    private async Task DeleteHistoryAsync()
    {
        if (SelectedHistory is null) return;
        if (!_dialogs.Confirm("Delete mock interview", $"Delete '{SelectedHistory.Title}' with its answers and report?")) return;
        await _repository.DeleteSessionAsync(SelectedHistory.Id);
        await LoadHistoryAsync();
    }
}

public sealed class PreparationSectionRow(PreparationSection section)
{
    public PreparationSection Section { get; } = section;
    public string Key => Section.Key;
    public string Title => Section.Title;
    public string Content => Section.Content;
    public string Kind => Section.Kind switch
    {
        ReportSectionKind.VerifiedFacts => "YOUR VERIFIED FACTS",
        ReportSectionKind.Analysis => "LOCAL ANALYSIS",
        _ => "AI RECOMMENDATION",
    };
    public bool IsAi => Section.Kind == ReportSectionKind.AiRecommendation;
    public string Footer => $"{Section.GeneratedBy} · {Section.UpdatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
}

public sealed partial class InterviewPreparationViewModel : PageViewModel
{
    private readonly PreparationReportGenerator _generator;
    private readonly SqlitePreparationReportRepository _reports;
    private readonly ProfileService _profiles;
    private readonly SqliteJobProfileRepository _jobs;
    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly GenerationRunner _runner;
    private CancellationTokenSource? _cts;

    [ObservableProperty] private Option<string?>? _candidate;
    [ObservableProperty] private Option<string?>? _job;
    [ObservableProperty] private string _language = "English";
    [ObservableProperty] private string _seniority = "";
    [ObservableProperty] private PreparationReport? _current;
    [ObservableProperty] private PreparationReport? _selectedSaved;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _progress = "";

    public InterviewPreparationViewModel(PreparationReportGenerator generator, SqlitePreparationReportRepository reports, ProfileService profiles,
        SqliteJobProfileRepository jobs, ISettingsService settings, IDialogService dialogs, GenerationRunner runner)
    {
        _generator = generator;
        _reports = reports;
        _profiles = profiles;
        _jobs = jobs;
        _settings = settings;
        _dialogs = dialogs;
        _runner = runner;
    }

    public override string Title => "Interview Preparation";
    public override string Section => "Workspace";
    public override string Subtitle => "A preparation report from your verified profile and the job. AI recommendations are labelled.";
    public override SymbolRegular Icon => SymbolRegular.ClipboardTaskListLtr24;

    public ObservableCollection<Option<string?>> CandidateOptions { get; } = [];
    public ObservableCollection<Option<string?>> JobOptions { get; } = [];
    public ObservableCollection<PreparationSectionRow> Sections { get; } = [];
    public ObservableCollection<PreparationReport> Saved { get; } = [];
    public IReadOnlyList<string> Languages { get; } = ["English", "Mandarin", "Both"];
    public string ProviderLine
    {
        get
        {
            var plan = _runner.Router.Plan(_settings.Current, LlmTask.InterviewPreparation, out var reason);
            return plan.Count == 0 ? $"AI sections unavailable: {reason}" : $"AI recommendation sections are written by {plan[0].Name} ({plan[0].Model}); it receives the job, requirements and your approved facts. Other sections are computed locally.";
        }
    }

    public override async Task OnNavigatedToAsync()
    {
        OnPropertyChanged(nameof(ProviderLine));
        var keepC = Candidate?.Value ?? _settings.Current.ActiveCandidateProfileId;
        var keepJ = Job?.Value ?? _settings.Current.ActiveJobProfileId;
        CandidateOptions.Clear();
        foreach (var p in await _profiles.Profiles.ListAsync()) CandidateOptions.Add(new Option<string?>(p.Id, p.Name));
        Candidate = CandidateOptions.FirstOrDefault(o => o.Value == keepC) ?? CandidateOptions.FirstOrDefault();
        JobOptions.Clear();
        foreach (var j in await _jobs.ListAsync()) JobOptions.Add(new Option<string?>(j.Id, j.DisplayName));
        Job = JobOptions.FirstOrDefault(o => o.Value == keepJ) ?? JobOptions.FirstOrDefault();
        await LoadSavedAsync();
    }

    partial void OnJobChanged(Option<string?>? value) => _ = FillSeniorityAsync(value?.Value);

    private async Task FillSeniorityAsync(string? jobId)
    {
        if (jobId is not null && string.IsNullOrWhiteSpace(Seniority) && await _jobs.GetAsync(jobId) is { } j) Seniority = j.Seniority;
    }

    private async Task<PreparationInput> InputAsync(CancellationToken ct)
    {
        var cid = Candidate?.Value;
        var jid = Job?.Value;
        var job = jid is null ? null : await _jobs.GetAsync(jid, ct);
        return new PreparationInput
        {
            Candidate = cid is null ? null : await _profiles.Profiles.GetAsync(cid, ct),
            Facts = cid is null ? [] : await _profiles.Profiles.GetFactsAsync(cid, ct),
            Projects = cid is null ? [] : await _profiles.Profiles.GetProjectsAsync(cid, ct),
            Job = job,
            Requirements = jid is null ? [] : await _jobs.GetRequirementsAsync(jid, ct),
            Language = Language,
            Seniority = Seniority,
            CollectionIds = job is { CollectionIds.Count: > 0 } ? job.CollectionIds : null,
        };
    }

    [RelayCommand]
    private async Task GenerateAsync()
    {
        if (Candidate is null && Job is null) { Message = "Select a candidate profile and / or a job profile."; return; }
        await BusyAsync(async ct =>
        {
            var input = await InputAsync(ct);
            var report = await _generator.GenerateAsync(input, _settings.Current, new Progress<string>(k => Progress = $"Writing: {PreparationReportGenerator.Sections.First(s => s.Key == k).Title}…"), ct);
            await _reports.SaveAsync(report, ct);
            Show(report);
            Message = "Report generated and saved.";
        });
        await LoadSavedAsync();
    }

    [RelayCommand]
    private async Task RegenerateSectionAsync(PreparationSectionRow row)
    {
        if (Current is null) return;
        await BusyAsync(async ct =>
        {
            Progress = $"Regenerating: {row.Title}…";
            var updated = await _generator.RegenerateSectionAsync(Current, row.Key, await InputAsync(ct), _settings.Current, ct);
            await _reports.SaveAsync(updated, ct);
            Show(updated);
        });
    }

    private void Show(PreparationReport report)
    {
        Current = report;
        Sections.Clear();
        foreach (var s in report.Sections) Sections.Add(new PreparationSectionRow(s));
    }

    private async Task LoadSavedAsync()
    {
        Saved.Clear();
        foreach (var r in await _reports.ListAsync()) Saved.Add(r);
    }

    [RelayCommand]
    private void OpenSaved()
    {
        if (SelectedSaved is not null) Show(SelectedSaved);
    }

    [RelayCommand]
    private async Task DeleteSavedAsync()
    {
        if (SelectedSaved is null) return;
        if (!_dialogs.Confirm("Delete report", $"Delete '{SelectedSaved.Title}'?")) return;
        await _reports.DeleteAsync(SelectedSaved.Id);
        if (Current?.Id == SelectedSaved.Id) { Current = null; Sections.Clear(); }
        await LoadSavedAsync();
    }

    public static string ToMarkdown(PreparationReport r)
    {
        var sb = new StringBuilder($"# {r.Title}\n\n_Generated {r.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}. Sections marked AI RECOMMENDATION are suggestions, not facts._\n");
        foreach (var s in r.Sections)
            sb.Append($"\n## {s.Title}\n\n_{(s.Kind == ReportSectionKind.AiRecommendation ? "AI recommendation" : s.Kind == ReportSectionKind.VerifiedFacts ? "Your verified facts" : "Local analysis")} · {s.GeneratedBy}_\n\n{s.Content}\n");
        return sb.ToString();
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Current is null) return;
        var path = _dialogs.SaveFile("Export preparation report", "Markdown (*.md)|*.md", Current.Title.Replace(':', '-') + ".md");
        if (path is null) return;
        await File.WriteAllTextAsync(path, ToMarkdown(Current));
        Message = $"Exported to {path}.";
    }

    [RelayCommand]
    private void Copy()
    {
        if (Current is not null) System.Windows.Clipboard.SetText(ToMarkdown(Current));
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    private async Task BusyAsync(Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        Message = "";
        _cts = new CancellationTokenSource();
        try { await work(_cts.Token); }
        catch (OperationCanceledException) { Message = "Cancelled."; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { Message = ex.Message; }
        finally
        {
            IsBusy = false;
            Progress = "";
            _cts.Dispose();
            _cts = null;
        }
    }
}
