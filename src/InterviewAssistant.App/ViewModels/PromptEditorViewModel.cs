using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

/// <summary>A selectable template source for comparisons: a saved version or the editor contents.</summary>
public sealed record TemplateSource(string Label, string Template);

/// <summary>A variable that can be inserted into the template.</summary>
public sealed record VariableInfo(string Name, string Description)
{
    public string Placeholder => "{{" + Name + "}}";
}

/// <summary>
/// Named prompt profiles with append-only version history, built-in profiles, validation, version
/// comparison and the Prompt Playground. The active profile's current version is mirrored into
/// <see cref="PromptSettings.UserTemplate"/>, which the live pipeline reads. The fixed application
/// policy is shown read-only and can never be edited or exported here.
/// </summary>
public sealed partial class PromptEditorViewModel : PageViewModel
{
    private readonly ISettingsService _settings;
    private readonly IPromptProfileRepository _repo;
    private readonly PromptTester _tester;
    private readonly IPinyinService _pinyin;
    private readonly IDialogService _dialogs;
    private readonly ILogger<PromptEditorViewModel> _log;
    private CancellationTokenSource? _testCts;
    private bool _loading;

    [ObservableProperty] private PromptProfile? _selectedProfile;
    [ObservableProperty] private PromptVersion? _selectedVersion;
    [ObservableProperty] private string _template = "";
    [ObservableProperty] private string _versionNote = "";
    [ObservableProperty] private string _profileName = "";
    [ObservableProperty] private string _activeProfileId = "";
    [ObservableProperty] private string _role = "";
    [ObservableProperty] private string _seniority = "";
    [ObservableProperty] private string _jobDescription = "";
    [ObservableProperty] private string _message = "";

    // Playground
    [ObservableProperty] private string _sampleQuestion = "How would you implement client-side prediction and server reconciliation?";
    [ObservableProperty] private string? _playgroundProviderId;
    [ObservableProperty] private string _modelOverride = "";
    [ObservableProperty] private string _technicalDomain = "";
    [ObservableProperty] private string _candidateExperience = "";
    [ObservableProperty] private string _previousConversation = "";
    [ObservableProperty] private AnswerLanguageMode _playgroundLanguage;
    [ObservableProperty] private BilingualOrder _playgroundOrder;
    [ObservableProperty] private PinyinFormat _playgroundPinyin;
    [ObservableProperty] private bool _playgroundShowPinyin = true;
    [ObservableProperty] private ResponseStyle _playgroundStyle;
    [ObservableProperty] private ResponseLength _playgroundLength;
    [ObservableProperty] private string _previewText = "";
    [ObservableProperty] private string _playgroundStatus = "";
    [ObservableProperty] private AnswerViewModel? _testAnswer;
    [ObservableProperty] private AnswerViewModel? _testAnswerB;
    [ObservableProperty] private TemplateSource? _compareWithB;
    [ObservableProperty] private bool _testing;

    // Version comparison
    [ObservableProperty] private TemplateSource? _diffLeft;
    [ObservableProperty] private TemplateSource? _diffRight;
    [ObservableProperty] private string _diffSummary = "";

    public PromptEditorViewModel(ISettingsService settings, IPromptProfileRepository repo, PromptTester tester, IPinyinService pinyin,
        DisplayState display, IDialogService dialogs, ILogger<PromptEditorViewModel> log)
    {
        _settings = settings;
        _repo = repo;
        _tester = tester;
        _pinyin = pinyin;
        _dialogs = dialogs;
        _log = log;
        Display = display;
        var s = settings.Current;
        Role = s.Prompt.Role;
        Seniority = s.Prompt.Seniority;
        JobDescription = s.Prompt.JobDescription;
        ActiveProfileId = s.Prompt.ActiveProfileId ?? "";
        PlaygroundDisplay = DisplayState.Detached(s);
        PlaygroundLanguage = s.Language.AnswerLanguage;
        PlaygroundOrder = s.Language.DisplayOrder;
        PlaygroundPinyin = s.Language.PinyinFormat;
        PlaygroundShowPinyin = s.Language.ShowPinyin;
        PlaygroundStyle = s.Language.ResponseStyle;
        PlaygroundLength = s.Language.ResponseLength;
    }

    public override string Title => "Prompt Editor";
    public override string Section => "Configure";
    public override string Subtitle => "Prompt profiles with version history, validation, comparison and a playground.";
    public override SymbolRegular Icon => SymbolRegular.DocumentEdit24;
    public DisplayState Display { get; }
    /// <summary>Playground presentation (its own language / Pinyin choice; never changes real settings).</summary>
    public DisplayState PlaygroundDisplay { get; }
    public ObservableCollection<PromptProfile> Profiles { get; } = [];
    public ObservableCollection<PromptVersion> Versions { get; } = [];
    public ObservableCollection<TemplateIssue> Issues { get; } = [];
    public ObservableCollection<DiffLine> DiffLines { get; } = [];
    public ObservableCollection<TemplateSource> TemplateSources { get; } = [];
    public ObservableCollection<Option<string?>> PlaygroundProviders { get; } = [];
    public IReadOnlyList<VariableInfo> Variables { get; } =
        PromptVariables.All.Select(v => new VariableInfo(v, PromptVariables.Descriptions.GetValueOrDefault(v, ""))).ToList();
    public IReadOnlyList<(string Domain, string Question)> SampleQuestions => PromptTester.SampleQuestions;
    public IReadOnlyList<string> SampleQuestionTexts { get; } = PromptTester.SampleQuestions.Select(q => $"[{q.Domain}] {q.Question}").ToList();
    public IReadOnlyList<Option<string>> Domains { get; } =
        [new("", "Domain: auto-detect"), .. new[] { "Unity", "Godot", "C#", "Multiplayer", "Debugging", "Architecture", "Behavioral" }.Select(d => new Option<string>(d, d))];
    public IReadOnlyList<Option<AnswerLanguageMode>> Languages { get; } =
        [new(AnswerLanguageMode.Both, "English + Mandarin"), new(AnswerLanguageMode.EnglishOnly, "English only"), new(AnswerLanguageMode.MandarinOnly, "Mandarin only")];
    public IReadOnlyList<Option<BilingualOrder>> Orders { get; } = [new(BilingualOrder.MandarinFirst, "Mandarin first"), new(BilingualOrder.EnglishFirst, "English first")];
    public IReadOnlyList<Option<PinyinFormat>> PinyinFormats { get; } =
        [new(PinyinFormat.ToneMarks, "Tone marks"), new(PinyinFormat.ToneNumbers, "Tone numbers"), new(PinyinFormat.NoTones, "No tones")];
    public IReadOnlyList<Option<ResponseStyle>> Styles { get; } =
    [
        new(ResponseStyle.NaturalSpoken, "Natural conversation"), new(ResponseStyle.ShortDirect, "Short and direct"),
        new(ResponseStyle.DetailedTechnical, "Detailed technical"), new(ResponseStyle.Behavioral, "Behavioral"),
        new(ResponseStyle.TechnicalClarification, "Technical clarification"), new(ResponseStyle.ArchitectureDiscussion, "Architecture discussion"),
    ];
    public IReadOnlyList<Option<ResponseLength>> Lengths { get; } =
        [new(ResponseLength.VeryShort, "Very short"), new(ResponseLength.Short, "Short"), new(ResponseLength.Natural, "Natural"), new(ResponseLength.Detailed, "Detailed")];
    public string PolicyText => AppPolicy.Rules;

    public bool IsDirty => SelectedProfile is not null && Template.Replace("\r\n", "\n") != SelectedProfile.Template;
    public bool IsActive => SelectedProfile is not null && SelectedProfile.Id == ActiveProfileId;
    public bool IsBuiltIn => BuiltInPrompts.Find(SelectedProfile?.Id) is not null;
    public bool HasErrors => PromptTemplateValidator.HasErrors(Issues);
    public string ValidationSummary => Issues.Count == 0 ? "Template OK"
        : $"{Issues.Count(i => i.Severity == TemplateIssueSeverity.Error)} error(s), {Issues.Count(i => i.Severity == TemplateIssueSeverity.Warning)} warning(s)";

    /// <summary>Raised to ask the view to insert text at the editor caret (pure view plumbing).</summary>
    public event Action<string>? InsertRequested;

    public string TestNotice
    {
        get
        {
            var s = _settings.Current;
            var p = PlaygroundProviderId is { } id ? s.Providers.FirstOrDefault(x => x.Id == id) : s.ActiveProvider;
            return p is null ? "No AI provider configured."
                : $"Runs the question with the editor text (saved or not) on '{p.Name}'. This sends the prompt, test experience and conversation to that provider. Nothing is recorded.";
        }
    }

    partial void OnTemplateChanged(string value)
    {
        OnPropertyChanged(nameof(IsDirty));
        Issues.Clear();
        foreach (var i in PromptTemplateValidator.Validate(value)) Issues.Add(i);
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(ValidationSummary));
        RefreshTemplateSources();
    }

    partial void OnActiveProfileIdChanged(string value) => OnPropertyChanged(nameof(IsActive));
    partial void OnPlaygroundProviderIdChanged(string? value) => OnPropertyChanged(nameof(TestNotice));
    partial void OnPlaygroundLanguageChanged(AnswerLanguageMode value) => ApplyPlaygroundDisplay();
    partial void OnPlaygroundOrderChanged(BilingualOrder value) => ApplyPlaygroundDisplay();
    partial void OnPlaygroundPinyinChanged(PinyinFormat value) => ApplyPlaygroundDisplay();
    partial void OnPlaygroundShowPinyinChanged(bool value) => ApplyPlaygroundDisplay();
    partial void OnDiffLeftChanged(TemplateSource? value) => RecomputeDiff();
    partial void OnDiffRightChanged(TemplateSource? value) => RecomputeDiff();

    private void ApplyPlaygroundDisplay() => PlaygroundDisplay.Configure(PlaygroundLanguage, PlaygroundOrder, PlaygroundPinyin, PlaygroundShowPinyin);

    public override async Task OnNavigatedToAsync()
    {
        OnPropertyChanged(nameof(TestNotice));
        PlaygroundProviders.Clear();
        PlaygroundProviders.Add(new(null, "Active provider"));
        foreach (var p in _settings.Current.Providers.Where(p => p.Enabled)) PlaygroundProviders.Add(new(p.Id, $"{p.Name} ({p.Model})"));
        try
        {
            await ReloadAsync(SelectedProfile?.Id ?? (ActiveProfileId.Length > 0 ? ActiveProfileId : null));
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Loading prompt profiles failed");
            Message = ex.Message;
        }
    }

    /// <summary>Adds built-in profiles that were never added before (deleted ones stay deleted unless restored).</summary>
    private async Task SeedBuiltInsAsync(bool includeDeleted)
    {
        var seeded = _settings.Current.Prompt.SeededBuiltIns.ToHashSet();
        var added = new List<string>();
        foreach (var b in BuiltInPrompts.All)
        {
            if (!includeDeleted && seeded.Contains(b.Id)) continue;
            if (await _repo.CreateWithIdAsync(b.Id, b.Name, b.Template, $"Built-in profile v{BuiltInPrompts.Version}") is not null) added.Add(b.Name);
            seeded.Add(b.Id);
        }
        await _settings.UpdateAsync(s => s with { Prompt = s.Prompt with { SeededBuiltIns = seeded.ToList() } });
        if (added.Count > 0) _log.LogInformation("Added {Count} built-in prompt profile(s)", added.Count);
    }

    private async Task ReloadAsync(string? selectId)
    {
        var firstRun = (await _repo.ListAsync()).Count == 0;
        await SeedBuiltInsAsync(includeDeleted: false);
        var list = await _repo.ListAsync();
        if (firstRun)
        {
            // First run: the built-in default becomes the active profile.
            var d = list.First(p => p.Id == BuiltInPrompts.DefaultId);
            await ActivateProfileAsync(d);
            selectId = d.Id;
        }
        _loading = true;
        Profiles.Clear();
        foreach (var p in list.OrderBy(p => BuiltInPrompts.Find(p.Id) is null).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)) Profiles.Add(p);
        _loading = false;
        if (Profiles.All(p => p.Id != ActiveProfileId) && Profiles.Count > 0)
            await ActivateProfileAsync(Profiles.FirstOrDefault(p => p.Id == BuiltInPrompts.DefaultId) ?? Profiles[0]);
        var target = Profiles.FirstOrDefault(p => p.Id == selectId) ?? Profiles.FirstOrDefault(p => p.Id == ActiveProfileId) ?? Profiles.FirstOrDefault();
        if (ReferenceEquals(target, SelectedProfile) || target?.Id == SelectedProfile?.Id) await LoadProfileAsync(target);
        SelectedProfile = target;
    }

    async partial void OnSelectedProfileChanged(PromptProfile? oldValue, PromptProfile? newValue)
    {
        if (_loading) return;
        await LoadProfileAsync(newValue);
    }

    private async Task LoadProfileAsync(PromptProfile? profile)
    {
        Template = profile?.Template ?? "";
        ProfileName = profile?.Name ?? "";
        VersionNote = "";
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsBuiltIn));
        Versions.Clear();
        if (profile is null) return;
        foreach (var v in await _repo.GetVersionsAsync(profile.Id)) Versions.Add(v);
        RefreshTemplateSources();
        DiffLeft = TemplateSources.Skip(1).FirstOrDefault() ?? TemplateSources.FirstOrDefault();
        DiffRight = TemplateSources.FirstOrDefault();
    }

    private void RefreshTemplateSources()
    {
        var left = DiffLeft?.Label;
        var right = DiffRight?.Label;
        var b = CompareWithB?.Label;
        TemplateSources.Clear();
        TemplateSources.Add(new TemplateSource("Editor (current text)", Template));
        foreach (var v in Versions) TemplateSources.Add(new TemplateSource($"Version {v.Version} · {v.SavedUtc.ToLocalTime():yyyy-MM-dd HH:mm}", v.Template));
        if (SelectedProfile is not null && BuiltInPrompts.Find(SelectedProfile.Id) is { } builtIn)
            TemplateSources.Add(new TemplateSource($"Built-in original (v{BuiltInPrompts.Version})", builtIn.Template));
        TemplateSources.Add(new TemplateSource("Application default", DefaultPrompts.UserTemplate));
        // Keep selections by label (the editor entry is refreshed as you type).
        DiffLeft = TemplateSources.FirstOrDefault(s => s.Label == left);
        DiffRight = TemplateSources.FirstOrDefault(s => s.Label == right);
        CompareWithB = TemplateSources.FirstOrDefault(s => s.Label == b);
        RecomputeDiff();
    }

    private void RecomputeDiff()
    {
        DiffLines.Clear();
        if (DiffLeft is null || DiffRight is null)
        {
            DiffSummary = "";
            return;
        }
        var lines = PromptDiff.Compare(DiffLeft.Template, DiffRight.Template);
        foreach (var l in lines) DiffLines.Add(l);
        var added = lines.Count(l => l.Kind == DiffKind.Added);
        var removed = lines.Count(l => l.Kind == DiffKind.Removed);
        DiffSummary = added + removed == 0 ? "Identical." : $"{added} line(s) added, {removed} removed (left → right).";
    }

    private async Task ActivateProfileAsync(PromptProfile profile)
    {
        await _settings.UpdateAsync(s => s with { Prompt = s.Prompt with { ActiveProfileId = profile.Id, ActiveProfileVersion = profile.CurrentVersion, UserTemplate = profile.Template } });
        ActiveProfileId = profile.Id;
    }

    private bool ConfirmDiscard() =>
        !IsDirty || _dialogs.Confirm("Unsaved changes", "The editor has unsaved changes to this profile. Discard them?");

    [RelayCommand]
    private void InsertVariable(VariableInfo? variable)
    {
        if (variable is not null) InsertRequested?.Invoke(variable.Placeholder);
    }

    /// <summary>Picker for the "Insert variable" drop-down: choosing an entry inserts it and resets the picker.</summary>
    [ObservableProperty] private VariableInfo? _variableToInsert;

    partial void OnVariableToInsertChanged(VariableInfo? value)
    {
        if (value is null) return;
        InsertRequested?.Invoke(value.Placeholder);
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => VariableToInsert = null);
    }

    [RelayCommand]
    private async Task SaveVersionAsync()
    {
        if (SelectedProfile is null) return;
        if (HasErrors)
        {
            Message = "Fix the template errors listed under the editor before saving.";
            return;
        }
        try
        {
            var saved = await _repo.SaveVersionAsync(SelectedProfile.Id, Template, VersionNote.Trim());
            if (saved.Id == ActiveProfileId) await ActivateProfileAsync(saved);
            await _settings.UpdateAsync(s => s with { Prompt = s.Prompt with { Role = Role.Trim(), Seniority = Seniority.Trim(), JobDescription = JobDescription } });
            Message = saved.CurrentVersion == SelectedProfile.CurrentVersion ? "No template changes; context fields saved." : $"Saved as version {saved.CurrentVersion}.";
            await ReloadAsync(saved.Id);
        }
        catch (ArgumentException ex)
        {
            Message = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ActivateAsync()
    {
        if (SelectedProfile is null) return;
        if (IsDirty && !_dialogs.Confirm("Unsaved changes", "Activate the last saved version? Unsaved edits are not used until you save them.")) return;
        await ActivateProfileAsync(SelectedProfile);
        Message = $"'{SelectedProfile.Name}' v{SelectedProfile.CurrentVersion} is now used for live answers.";
    }

    [RelayCommand]
    private async Task NewAsync()
    {
        if (!ConfirmDiscard()) return;
        var created = await _repo.CreateAsync(UniqueName("New profile"), DefaultPrompts.UserTemplate, "Created from the default template");
        await ReloadAsync(created.Id);
    }

    [RelayCommand]
    private async Task DuplicateAsync()
    {
        if (SelectedProfile is null || !ConfirmDiscard()) return;
        var copy = await _repo.DuplicateAsync(SelectedProfile.Id, UniqueName(SelectedProfile.Name + " (copy)"));
        await ReloadAsync(copy.Id);
    }

    [RelayCommand]
    private async Task RenameAsync()
    {
        if (SelectedProfile is null) return;
        try
        {
            await _repo.RenameAsync(SelectedProfile.Id, ProfileName);
            await ReloadAsync(SelectedProfile.Id);
            Message = "Renamed.";
        }
        catch (ArgumentException ex)
        {
            Message = ex.Message;
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (SelectedProfile is null) return;
        if (Profiles.Count <= 1)
        {
            Message = "The last profile cannot be deleted.";
            return;
        }
        if (!_dialogs.Confirm("Delete prompt profile", $"Delete '{SelectedProfile.Name}' and its {SelectedProfile.CurrentVersion} version(s)?"
                + (IsBuiltIn ? "\n\nBuilt-in profiles can be added back later with Restore built-ins." : ""))) return;
        var wasActive = IsActive;
        await _repo.DeleteAsync(SelectedProfile.Id);
        var remaining = await _repo.ListAsync();
        if (wasActive) await ActivateProfileAsync(remaining.FirstOrDefault(p => p.Id == BuiltInPrompts.DefaultId) ?? remaining[0]);
        await ReloadAsync(remaining[0].Id);
    }

    /// <summary>Loads this profile's original (built-in profiles) or the application default into the editor; nothing is deleted.</summary>
    [RelayCommand]
    private void RestoreDefault()
    {
        var builtIn = BuiltInPrompts.Find(SelectedProfile?.Id);
        Template = builtIn?.Template ?? DefaultPrompts.UserTemplate;
        VersionNote = builtIn is null ? "Restored the application default template" : $"Restored built-in original v{BuiltInPrompts.Version}";
        Message = (builtIn is null ? "Application default" : "Built-in original") + " loaded into the editor — press Save version to keep it. Other profiles are untouched.";
    }

    [RelayCommand]
    private async Task RestoreBuiltInsAsync()
    {
        await SeedBuiltInsAsync(includeDeleted: true);
        await ReloadAsync(SelectedProfile?.Id);
        Message = "Missing built-in profiles were added back. Existing profiles were not changed.";
    }

    [RelayCommand]
    private async Task RestoreVersionAsync()
    {
        if (SelectedProfile is null || SelectedVersion is null) return;
        if (!ConfirmDiscard()) return;
        var restored = await _repo.RestoreVersionAsync(SelectedProfile.Id, SelectedVersion.Version);
        if (restored.Id == ActiveProfileId) await ActivateProfileAsync(restored);
        Message = $"Version {SelectedVersion.Version} restored as version {restored.CurrentVersion}.";
        await ReloadAsync(restored.Id);
    }

    [RelayCommand]
    private void LoadVersion()
    {
        if (SelectedVersion is null) return;
        Template = SelectedVersion.Template;
        Message = $"Version {SelectedVersion.Version} loaded into the editor (not saved).";
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        var path = _dialogs.OpenFile("Import prompt profile", "Prompt profile (*.json)|*.json");
        if (path is null) return;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > PromptProfileExchange.MaxFileBytes) throw new ArgumentException("The file is larger than 64 KB.");
            var (name, template) = PromptProfileExchange.Import(await File.ReadAllTextAsync(path));
            var created = await _repo.CreateAsync(UniqueName(name), template, $"Imported from {info.Name}");
            await ReloadAsync(created.Id);
            var errors = PromptTemplateValidator.Validate(template).Count(i => i.Severity == TemplateIssueSeverity.Error);
            Message = $"Imported '{created.Name}'. It is not active until you activate it." + (errors > 0 ? $" It has {errors} template error(s) to fix." : "");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            Message = $"Import failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (SelectedProfile is null) return;
        var safe = string.Concat(SelectedProfile.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        var path = _dialogs.SaveFile("Export prompt profile", "Prompt profile (*.json)|*.json", $"{safe}.prompt.json");
        if (path is null) return;
        await File.WriteAllTextAsync(path, PromptProfileExchange.Export(SelectedProfile));
        Message = $"Exported version {SelectedProfile.CurrentVersion} (the fixed application policy is not included).";
    }

    /// <summary>Sample-question picker: choosing one fills the question (and its domain).</summary>
    [ObservableProperty] private string? _selectedSample;

    partial void OnSelectedSampleChanged(string? value) => UseSample(value);

    [RelayCommand]
    private void UseSample(string? sample)
    {
        if (string.IsNullOrEmpty(sample)) return;
        var close = sample.IndexOf("] ", StringComparison.Ordinal);
        SampleQuestion = close > 0 ? sample[(close + 2)..] : sample;
        if (close > 0)
        {
            var domain = sample[1..close];
            TechnicalDomain = Domains.Any(d => d.Value == domain) ? domain : "";
        }
    }

    private PlaygroundRequest BuildRequest(string template, string answerId, string? label) => new(template, SampleQuestion)
    {
        AnswerId = answerId,
        ProviderProfileId = PlaygroundProviderId,
        ModelOverride = string.IsNullOrWhiteSpace(ModelOverride) ? null : ModelOverride,
        TechnicalDomain = string.IsNullOrWhiteSpace(TechnicalDomain) ? null : TechnicalDomain,
        CandidateExperience = string.IsNullOrWhiteSpace(CandidateExperience) ? null : CandidateExperience,
        PreviousConversation = PreviousConversation,
        AnswerLanguage = PlaygroundLanguage,
        DisplayOrder = PlaygroundOrder,
        Style = PlaygroundStyle,
        Length = PlaygroundLength,
        VariantLabel = label,
    };

    [RelayCommand]
    private void Preview()
    {
        if (string.IsNullOrWhiteSpace(SampleQuestion)) return;
        var (prompt, stats, question, _) = _tester.Compose(BuildRequest(Template, PromptTester.PreviewAnswerId, null));
        PreviewText = $"=== SYSTEM PROMPT ===\n{prompt.SystemPrompt}\n=== USER MESSAGE ===\n{prompt.UserMessage}";
        PlaygroundStatus = $"~{stats.EstimatedPromptTokens:N0} prompt tokens (estimate) · dialogue: {question.Dialogue} · {stats.HistoryTurnsIncluded} history turn(s)";
    }

    [RelayCommand]
    private Task RunTestAsync() => RunPlaygroundAsync(compare: false);

    [RelayCommand]
    private Task RunCompareAsync() => RunPlaygroundAsync(compare: true);

    private async Task RunPlaygroundAsync(bool compare)
    {
        if (Testing)
        {
            _testCts?.Cancel();
            return;
        }
        if (string.IsNullOrWhiteSpace(SampleQuestion)) return;
        if (compare && CompareWithB is null)
        {
            Message = "Choose a version to compare against (B).";
            return;
        }
        Testing = true;
        TestAnswer = null;
        TestAnswerB = null;
        _testCts = new CancellationTokenSource();
        try
        {
            await RunOneAsync(BuildRequest(Template, "playground-a", compare ? "A · editor" : "Prompt test"), a => TestAnswer = a, _testCts.Token);
            // Sequential, not parallel: avoids rate limits and keeps the latency numbers comparable.
            if (compare && !_testCts.IsCancellationRequested)
                await RunOneAsync(BuildRequest(CompareWithB!.Template, "playground-b", $"B · {CompareWithB.Label}"), b => TestAnswerB = b, _testCts.Token);
        }
        finally
        {
            Testing = false;
            _testCts.Dispose();
            _testCts = null;
        }
    }

    private async Task RunOneAsync(PlaygroundRequest request, Action<AnswerViewModel> assign, CancellationToken ct)
    {
        AnswerViewModel? answer = null;
        await foreach (var e in _tester.RunAsync(request, ct))
        {
            switch (e)
            {
                case AnswerStartedEvent started:
                    answer = new AnswerViewModel(started.AnswerId, started.Question, PlaygroundDisplay, _pinyin)
                    {
                        ProviderName = started.ProviderName,
                        Variant = $"{started.Variant} — {started.ProviderName} ({started.Model})",
                        Language = started.Language,
                    };
                    assign(answer);
                    break;
                case AnswerLineEvent line:
                    answer?.Apply(line);
                    break;
                case StatusEvent status:
                    PlaygroundStatus = status.Message;
                    break;
                case AnswerFinishedEvent finished:
                    if (answer is null) Message = finished.Error ?? "";
                    else answer.Finish(finished);
                    break;
            }
        }
    }

    private string UniqueName(string baseName)
    {
        var name = baseName.Length > PromptProfileExchange.MaxNameChars - 4 ? baseName[..(PromptProfileExchange.MaxNameChars - 4)] : baseName;
        if (Profiles.All(p => p.Name != name)) return name;
        for (var i = 2; ; i++)
            if (Profiles.All(p => p.Name != $"{name} {i}")) return $"{name} {i}";
    }
}
