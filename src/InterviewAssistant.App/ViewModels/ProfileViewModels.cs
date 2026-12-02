using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.Services;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Profiles;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Knowledge.Ingestion;
using InterviewAssistant.Knowledge.Parsing;
using InterviewAssistant.Storage;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

/// <summary>One reviewable fact: value, provenance, status and an optional correction.</summary>
public sealed partial class FactRow(CandidateFact fact) : ObservableObject
{
    public CandidateFact Fact { get; private set; } = fact;
    [ObservableProperty] private string _correction = fact.Correction ?? "";

    public string Category => Fact.Category.ToString();
    public string Value => Fact.Value;
    public string Details => Fact.Details;
    public string Source => Fact.Source switch
    {
        "manual" => "Entered manually",
        CandidateProjection.MigrationSource => "Migrated from the earlier profile",
        var s when s.StartsWith("resume-llm:", StringComparison.Ordinal) => "Resume (AI extraction)",
        var s when s.StartsWith("resume:", StringComparison.Ordinal) => "Resume (local extraction)",
        var s when s.StartsWith("project:", StringComparison.Ordinal) => "Project files",
        var s => s,
    };
    public string Excerpt => Fact.SourceExcerpt;
    public VerificationStatus Status => Fact.Status;
    public string Updated => Fact.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public CandidateFact WithChanges(VerificationStatus? status = null) =>
        Fact with { Status = status ?? Fact.Status, Correction = string.IsNullOrWhiteSpace(Correction) ? null : Correction.Trim() };

    public void Update(CandidateFact f)
    {
        Fact = f;
        Correction = f.Correction ?? "";
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>Editable copy of a <see cref="ProjectRecord"/>.</summary>
public sealed partial class ProjectEditor : ObservableObject
{
    public ProjectEditor(ProjectRecord p)
    {
        Record = p;
        Name = p.Name; Description = p.Description; Period = p.Period; Genre = p.Genre; Engine = p.Engine; EngineVersion = p.EngineVersion;
        ProgrammingLanguage = p.ProgrammingLanguage; NetworkingFramework = p.NetworkingFramework; Platforms = p.Platforms; TeamSize = p.TeamSize;
        Responsibilities = p.Responsibilities; Architecture = p.Architecture; Challenges = p.Challenges; Solutions = p.Solutions;
        Performance = p.Performance; Testing = p.Testing; Results = p.Results; Lessons = p.Lessons; RelevantFiles = p.RelevantFiles;
        SourceReferences = p.SourceReferences; Verified = p.Status == VerificationStatus.Approved;
    }

    public ProjectRecord Record { get; }
    [ObservableProperty] private string _name;
    [ObservableProperty] private string _description;
    [ObservableProperty] private string _period;
    [ObservableProperty] private string _genre;
    [ObservableProperty] private string _engine;
    [ObservableProperty] private string _engineVersion;
    [ObservableProperty] private string _programmingLanguage;
    [ObservableProperty] private string _networkingFramework;
    [ObservableProperty] private string _platforms;
    [ObservableProperty] private string _teamSize;
    [ObservableProperty] private string _responsibilities;
    [ObservableProperty] private string _architecture;
    [ObservableProperty] private string _challenges;
    [ObservableProperty] private string _solutions;
    [ObservableProperty] private string _performance;
    [ObservableProperty] private string _testing;
    [ObservableProperty] private string _results;
    [ObservableProperty] private string _lessons;
    [ObservableProperty] private string _relevantFiles;
    [ObservableProperty] private string _sourceReferences;
    [ObservableProperty] private bool _verified;

    public ProjectRecord ToRecord() => Record with
    {
        Name = Name.Trim(), Description = Description, Period = Period, Genre = Genre, Engine = Engine, EngineVersion = EngineVersion,
        ProgrammingLanguage = ProgrammingLanguage, NetworkingFramework = NetworkingFramework, Platforms = Platforms, TeamSize = TeamSize,
        Responsibilities = Responsibilities, Architecture = Architecture, Challenges = Challenges, Solutions = Solutions, Performance = Performance,
        Testing = Testing, Results = Results, Lessons = Lessons, RelevantFiles = RelevantFiles, SourceReferences = SourceReferences,
        Status = Verified ? VerificationStatus.Approved : VerificationStatus.Unverified,
    };
}

public sealed partial class CandidateProfileViewModel : PageViewModel
{
    private readonly ProfileService _profiles;
    private readonly KnowledgeService _knowledge;
    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly GenerationRunner _runner;
    private readonly TimeProvider _time;
    private List<CandidateProfileRecord> _all = [];
    private CancellationTokenSource? _importCts;

    [ObservableProperty] private CandidateProfileRecord? _selectedProfile;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _professionalTitle = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _years = "";
    [ObservableProperty] private string _preferredLanguage = "English";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _statusFilter = "All";
    [ObservableProperty] private FactCategory _newFactCategory = FactCategory.Skill;
    [ObservableProperty] private string _newFactValue = "";
    [ObservableProperty] private ProjectEditor? _selectedProject;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _progress = "";
    [ObservableProperty] private KnowledgeDocument? _selectedDocument;
    [ObservableProperty] private string _factSummary = "";

    public CandidateProfileViewModel(ProfileService profiles, KnowledgeService knowledge, ISettingsService settings, IDialogService dialogs, GenerationRunner runner, TimeProvider time)
    {
        _profiles = profiles;
        _knowledge = knowledge;
        _settings = settings;
        _dialogs = dialogs;
        _runner = runner;
        _time = time;
    }

    public override string Title => "Candidate Profile";
    public override string Section => "Configure";
    public override string Subtitle => "Your profiles, reviewed facts and projects. Only approved facts are used as your experience.";
    public override SymbolRegular Icon => SymbolRegular.Person24;

    public ObservableCollection<CandidateProfileRecord> Profiles { get; } = [];
    public ObservableCollection<FactRow> Facts { get; } = [];
    public ObservableCollection<ProjectEditor> Projects { get; } = [];
    public ObservableCollection<KnowledgeDocument> Documents { get; } = [];
    public IReadOnlyList<string> StatusFilters { get; } = ["All", "Unverified", "Approved", "Rejected"];
    public IReadOnlyList<FactCategory> Categories { get; } = Enum.GetValues<FactCategory>();
    public IReadOnlyList<string> Languages { get; } = ["English", "Mandarin", "Both"];
    private List<FactRow> _allFacts = [];

    public string ActiveProfileName => _all.FirstOrDefault(p => p.Id == _settings.Current.ActiveCandidateProfileId)?.Name ?? "none";
    public bool IsSelectedActive => SelectedProfile is not null && SelectedProfile.Id == _settings.Current.ActiveCandidateProfileId;
    public string AiExtractionState => _settings.Current.Knowledge.AllowLlmExtraction
        ? "AI extraction is allowed in Knowledge settings; you confirm each request."
        : "AI extraction is off (Knowledge settings). Local extraction always runs.";

    public override async Task OnNavigatedToAsync() => await LoadAsync(SelectedProfile?.Id ?? _settings.Current.ActiveCandidateProfileId);

    private async Task LoadAsync(string? selectId)
    {
        _all = (await _profiles.Profiles.ListAsync()).ToList();
        ApplySearch();
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == selectId) ?? Profiles.FirstOrDefault();
        OnPropertyChanged(nameof(ActiveProfileName));
        OnPropertyChanged(nameof(AiExtractionState));
    }

    partial void OnSearchChanged(string value) => ApplySearch();

    private void ApplySearch()
    {
        var keep = SelectedProfile?.Id;
        Profiles.Clear();
        foreach (var p in _all.Where(p => Search.Length == 0 || p.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) || p.ProfessionalTitle.Contains(Search, StringComparison.OrdinalIgnoreCase)))
            Profiles.Add(p);
        if (keep is not null) SelectedProfile = Profiles.FirstOrDefault(p => p.Id == keep);
    }

    partial void OnSelectedProfileChanged(CandidateProfileRecord? value)
    {
        OnPropertyChanged(nameof(IsSelectedActive));
        _ = LoadProfileAsync(value);
    }

    private async Task LoadProfileAsync(CandidateProfileRecord? p)
    {
        Facts.Clear();
        Projects.Clear();
        Documents.Clear();
        _allFacts = [];
        SelectedProject = null;
        if (p is null)
        {
            Name = ProfessionalTitle = Summary = Years = "";
            FactSummary = "";
            return;
        }
        Name = p.Name;
        ProfessionalTitle = p.ProfessionalTitle;
        Summary = p.Summary;
        Years = p.YearsOfExperience?.ToString() ?? "";
        PreferredLanguage = p.PreferredInterviewLanguage;
        _allFacts = (await _profiles.Profiles.GetFactsAsync(p.Id)).Select(f => new FactRow(f)).ToList();
        ApplyFactFilter();
        foreach (var pr in await _profiles.Profiles.GetProjectsAsync(p.Id)) Projects.Add(new ProjectEditor(pr));
        foreach (var d in await _knowledge.Repository.ListProfileDocumentsAsync(p.Id)) Documents.Add(d);
    }

    partial void OnStatusFilterChanged(string value) => ApplyFactFilter();

    private void ApplyFactFilter()
    {
        Facts.Clear();
        foreach (var f in _allFacts.Where(f => StatusFilter == "All" || f.Status.ToString() == StatusFilter).OrderBy(f => f.Status != VerificationStatus.Unverified).ThenBy(f => f.Fact.Category))
            Facts.Add(f);
        FactSummary = $"{_allFacts.Count(f => f.Status == VerificationStatus.Approved)} approved · {_allFacts.Count(f => f.Status == VerificationStatus.Unverified)} to review · {_allFacts.Count(f => f.Status == VerificationStatus.Rejected)} rejected";
    }

    // ---- Profiles ----

    [RelayCommand]
    private async Task NewProfileAsync()
    {
        var now = _time.GetUtcNow();
        var p = new CandidateProfileRecord { Id = Guid.NewGuid().ToString("N"), Name = $"New profile {now.ToLocalTime():MMdd-HHmm}", CreatedUtc = now, UpdatedUtc = now };
        await _profiles.Profiles.UpsertAsync(p);
        if (_settings.Current.ActiveCandidateProfileId is null) await _profiles.SetActiveAsync(p.Id);
        await LoadAsync(p.Id);
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        if (SelectedProfile is null) return;
        if (string.IsNullOrWhiteSpace(Name)) { Message = "The profile name cannot be empty."; return; }
        int? years = int.TryParse(Years, out var y) && y is >= 0 and <= 60 ? y : null;
        await _profiles.Profiles.UpsertAsync(SelectedProfile with { Name = Name.Trim(), ProfessionalTitle = ProfessionalTitle.Trim(), Summary = Summary.Trim(), YearsOfExperience = years, PreferredInterviewLanguage = PreferredLanguage });
        await AfterProfileChangeAsync();
        Message = $"Saved at {DateTime.Now:HH:mm:ss}.";
        await LoadAsync(SelectedProfile.Id);
    }

    [RelayCommand]
    private async Task DuplicateProfileAsync()
    {
        if (SelectedProfile is null) return;
        var copy = await _profiles.Profiles.DuplicateAsync(SelectedProfile.Id, SelectedProfile.Name + " (copy)");
        Message = "Duplicated facts and projects. Documents (resume, project files) are not copied.";
        await LoadAsync(copy.Id);
    }

    [RelayCommand]
    private async Task DeleteProfileAsync()
    {
        if (SelectedProfile is null) return;
        if (!_dialogs.Confirm("Delete profile", $"Permanently delete '{SelectedProfile.Name}' with all its facts, projects, imported resume / project documents and preparation reports?")) return;
        var wasActive = IsSelectedActive;
        await _profiles.Profiles.DeleteAsync(SelectedProfile.Id);
        if (wasActive) await _profiles.SetActiveAsync((await _profiles.Profiles.ListAsync()).FirstOrDefault()?.Id);
        _knowledge.NotifyChanged();
        Message = "Profile deleted.";
        await LoadAsync(null);
    }

    [RelayCommand]
    private async Task SetActiveAsync()
    {
        if (SelectedProfile is null) return;
        await _profiles.SetActiveAsync(SelectedProfile.Id);
        OnPropertyChanged(nameof(IsSelectedActive));
        OnPropertyChanged(nameof(ActiveProfileName));
        Message = $"'{SelectedProfile.Name}' is now the active profile for live answers, mock interviews and preparation.";
    }

    [RelayCommand]
    private async Task ExportProfileAsync()
    {
        if (SelectedProfile is null) return;
        var path = _dialogs.SaveFile("Export profile", "Profile (*.json)|*.json", SelectedProfile.Name + ".profile.json");
        if (path is null) return;
        await _profiles.ExportAsync(SelectedProfile.Id, path);
        Message = $"Exported to {path}. The file contains personal data; store it carefully.";
    }

    [RelayCommand]
    private async Task ImportProfileAsync()
    {
        var path = _dialogs.OpenFile("Import profile", "Profile (*.json)|*.json");
        if (path is null) return;
        try
        {
            var p = await _profiles.ImportAsync(path);
            Message = $"Imported '{p.Name}'.";
            await LoadAsync(p.Id);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException or IOException)
        {
            _dialogs.Error("Import profile", ex.Message);
        }
    }

    private async Task AfterProfileChangeAsync()
    {
        if (IsSelectedActive) await _profiles.MirrorActiveAsync();
    }

    // ---- Facts ----

    private async Task SaveFactAsync(FactRow row, VerificationStatus? status)
    {
        var f = row.WithChanges(status) with { UpdatedUtc = _time.GetUtcNow() };
        await _profiles.Profiles.UpsertFactAsync(f);
        row.Update(f);
        ApplyFactFilter();
        await AfterProfileChangeAsync();
    }

    [RelayCommand] private Task ApproveFactAsync(FactRow row) => SaveFactAsync(row, VerificationStatus.Approved);
    [RelayCommand] private Task RejectFactAsync(FactRow row) => SaveFactAsync(row, VerificationStatus.Rejected);
    [RelayCommand] private Task SaveCorrectionAsync(FactRow row) => SaveFactAsync(row, null);

    [RelayCommand]
    private async Task DeleteFactAsync(FactRow row)
    {
        await _profiles.Profiles.DeleteFactAsync(row.Fact.Id);
        _allFacts.Remove(row);
        ApplyFactFilter();
        await AfterProfileChangeAsync();
    }

    [RelayCommand]
    private async Task ApproveAllVisibleAsync()
    {
        var pending = Facts.Where(f => f.Status == VerificationStatus.Unverified).ToList();
        if (pending.Count == 0) return;
        if (!_dialogs.Confirm("Approve facts", $"Approve {pending.Count} unverified fact(s)? Only approve what is true about you: approved facts are used as your experience.")) return;
        foreach (var row in pending) await SaveFactAsync(row, VerificationStatus.Approved);
    }

    [RelayCommand]
    private async Task AddFactAsync()
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(NewFactValue)) return;
        var f = new CandidateFact { Id = Guid.NewGuid().ToString("N"), ProfileId = SelectedProfile.Id, Category = NewFactCategory, Value = NewFactValue.Trim(), Source = "manual", Status = VerificationStatus.Approved, UpdatedUtc = _time.GetUtcNow() };
        await _profiles.Profiles.UpsertFactAsync(f);
        _allFacts.Add(new FactRow(f));
        NewFactValue = "";
        ApplyFactFilter();
        await AfterProfileChangeAsync();
    }

    // ---- Resume import ----

    [RelayCommand]
    private async Task ImportResumeAsync()
    {
        if (SelectedProfile is null) { Message = "Create or select a profile first."; return; }
        var path = _dialogs.OpenFile("Import resume", "Resume (*.pdf;*.docx;*.txt;*.md)|*.pdf;*.docx;*.txt;*.md");
        if (path is null) return;
        await RunBusyAsync("Importing resume…", async ct =>
        {
            var profileId = SelectedProfile.Id;
            var indexer = _knowledge.CreateIndexer();
            var report = await indexer.ImportFilesAsync("candidate-experience", [path], _knowledge.Options(o => o with { ProfileId = profileId, Category = "Resume", Trust = TrustLevel.Unverified }), null, ct);
            var item = report.Items.Single();
            if (item.DocumentId is null || item.Outcome is "failed" or "unsupported")
            {
                Message = $"Resume not imported: {item.Message}";
                return;
            }
            // Parse once more for structured extraction (the indexer only keeps chunks / sections).
            var parser = _knowledge.Parsers.For(path)!;
            await using var stream = File.OpenRead(path);
            var doc = await parser.ParseAsync(stream, Path.GetFileName(path), _settings.Current.Knowledge.ToLimits(), ct);
            var facts = ResumeExtractor.Extract(doc, profileId, item.DocumentId, _time.GetUtcNow());
            var existing = (await _profiles.Profiles.GetFactsAsync(profileId, ct)).Select(f => (f.Category, f.Value.ToLowerInvariant())).ToHashSet();
            var fresh = facts.Where(f => !existing.Contains((f.Category, f.Value.ToLowerInvariant()))).ToList();
            await _profiles.Profiles.UpsertFactsAsync(fresh, ct);
            if (ResumeExtractor.StatedYears(facts) is { } years && SelectedProfile.YearsOfExperience is null) Years = years.ToString();
            Message = $"Resume imported ({item.Outcome}). {fresh.Count} new fact(s) extracted locally and waiting for your review. Nothing is used until you approve it."
                      + (item.Message.Contains("redacted", StringComparison.OrdinalIgnoreCase) ? " Possible secrets were redacted." : "");
            _knowledge.NotifyChanged();
        });
        await LoadProfileAsync(SelectedProfile);
    }

    [RelayCommand]
    private async Task ExtractWithAiAsync()
    {
        if (SelectedProfile is null || SelectedDocument is null) { Message = "Select an imported resume document first."; return; }
        var s = _settings.Current;
        if (!s.Knowledge.AllowLlmExtraction)
        {
            _dialogs.Info("AI extraction is off", "Turn on \"Allow AI extraction\" in Knowledge & Retrieval settings first. Local extraction does not need it.");
            return;
        }
        var plan = _runner.Router.Plan(s, LlmTask.DocumentExtraction, out var reason);
        if (plan.Count == 0) { _dialogs.Error("AI extraction", reason ?? "No AI provider is available."); return; }
        var p = plan[0];
        var where = p.Kind == Core.Models.LlmProviderKind.Mock ? "the offline Mock provider (it performs no real extraction)" : $"{p.Name} ({p.Kind}, model {p.Model})";
        if (!_dialogs.Confirm("Send resume to AI provider", $"The text of '{SelectedDocument.Title}' (up to {LlmExtraction.MaxCharsSent:N0} characters) will be sent to {where} to extract facts.\n\nExtracted facts are checked against the resume and stay unverified until you approve them. Continue?"))
            return;
        var profileId = SelectedProfile.Id;
        var document = SelectedDocument;
        await RunBusyAsync("Extracting with AI…", async ct =>
        {
            var json = await _knowledge.Repository.GetDocumentSectionsAsync(document.Id, ct);
            var sections = json is null ? null : System.Text.Json.JsonSerializer.Deserialize<List<TextSection>>(json);
            if (sections is null || sections.Count == 0) { Message = "No stored text for this document."; return; }
            var result = await LlmExtraction.ExtractResumeAsync(_runner, s, new ExtractedDocument(document.Title, sections, [], document.Language), profileId, document.Id, _time.GetUtcNow(), ct);
            if (result.Error is not null) { Message = $"AI extraction failed: {result.Error}"; return; }
            var existing = (await _profiles.Profiles.GetFactsAsync(profileId, ct)).Select(f => (f.Category, f.Value.ToLowerInvariant())).ToHashSet();
            var fresh = result.Items.Where(f => !existing.Contains((f.Category, f.Value.ToLowerInvariant()))).ToList();
            await _profiles.Profiles.UpsertFactsAsync(fresh, ct);
            Message = $"{result.Provider}: {fresh.Count} new fact(s) to review" + (result.Discarded > 0 ? $"; {result.Discarded} discarded because their evidence was not found in the resume." : ".");
        });
        await LoadProfileAsync(SelectedProfile);
    }

    [RelayCommand]
    private async Task DeleteDocumentAsync()
    {
        if (SelectedDocument is null) return;
        if (!_dialogs.Confirm("Delete document", $"Delete '{SelectedDocument.Title}' and its indexed text? Facts you already reviewed stay in the profile.")) return;
        await _knowledge.Repository.DeleteDocumentAsync(SelectedDocument.Id);
        _knowledge.NotifyChanged();
        Documents.Remove(SelectedDocument);
    }

    // ---- Projects ----

    [RelayCommand]
    private async Task NewProjectAsync()
    {
        if (SelectedProfile is null) return;
        var p = new ProjectRecord { Id = Guid.NewGuid().ToString("N"), ProfileId = SelectedProfile.Id, Name = "New project", Status = VerificationStatus.Unverified };
        await _profiles.Profiles.UpsertProjectAsync(p);
        var editor = new ProjectEditor(p);
        Projects.Add(editor);
        SelectedProject = editor;
    }

    [RelayCommand]
    private async Task SaveProjectAsync()
    {
        if (SelectedProject is null) return;
        if (string.IsNullOrWhiteSpace(SelectedProject.Name)) { Message = "The project needs a name."; return; }
        var record = SelectedProject.ToRecord();
        await _profiles.Profiles.UpsertProjectAsync(record);
        var idx = Projects.IndexOf(SelectedProject);
        var editor = new ProjectEditor(record);
        Projects[idx] = editor;
        SelectedProject = editor;
        await AfterProfileChangeAsync();
        Message = record.Status == VerificationStatus.Approved ? "Project saved and marked verified: it can be used as your experience." : "Project saved as a draft (not verified): it is not used as your experience yet.";
    }

    [RelayCommand]
    private async Task DeleteProjectAsync()
    {
        if (SelectedProject is null) return;
        if (!_dialogs.Confirm("Delete project", $"Delete project '{SelectedProject.Name}'?")) return;
        await _profiles.Profiles.DeleteProjectAsync(SelectedProject.Record.Id);
        Projects.Remove(SelectedProject);
        SelectedProject = null;
        await AfterProfileChangeAsync();
    }

    /// <summary>Imports a project folder read-only (code is never executed) into the profile's documents and drafts the project record.</summary>
    [RelayCommand]
    private async Task ImportProjectFolderAsync()
    {
        if (SelectedProject is null) { Message = "Create or select a project first."; return; }
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Select the project folder (read-only import)" };
        if (dlg.ShowDialog() != true) return;
        var folder = dlg.FolderName;
        var editor = SelectedProject;
        var profileId = SelectedProfile!.Id;
        await RunBusyAsync("Importing project files…", async ct =>
        {
            var indexer = _knowledge.CreateIndexer();
            var progress = new Progress<ImportProgress>(p => Progress = $"{p.Done}/{p.Total} · {p.CurrentItem}");
            var report = await indexer.ImportDirectoryAsync("candidate-experience", folder,
                _knowledge.Options(o => o with { ProfileId = profileId, Category = $"Project: {editor.Name}", Trust = TrustLevel.Unverified }), progress, ct);
            var imported = report.Items.Where(i => i.Outcome is "imported" or "updated" or "unchanged").Select(i => i.Source).ToList();
            editor.SourceReferences = folder;
            editor.RelevantFiles = string.Join(", ", imported.Take(20)) + (imported.Count > 20 ? $" … (+{imported.Count - 20})" : "");
            if (string.IsNullOrWhiteSpace(editor.Description))
            {
                var readme = Directory.EnumerateFiles(folder, "README*.md", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (readme is not null && new FileInfo(readme).Length < 512 * 1024)
                {
                    var first = MarkdownParser.Parse((await File.ReadAllTextAsync(readme, ct)).Replace("\r\n", "\n"), "README").Sections.FirstOrDefault(s => !s.IsCode)?.Text ?? "";
                    editor.Description = ImportSafety.RedactSecrets(first.Length > 600 ? first[..600] : first).Text;
                }
            }
            editor.Verified = false;
            Message = $"{report.Summary}. The project stays a draft: imported files describe the project, not what you personally did. Fill in your responsibilities and mark it verified.";
            _knowledge.NotifyChanged();
        });
        await SaveProjectAsync();
        await LoadProfileAsync(SelectedProfile);
    }

    [RelayCommand]
    private void CancelImport() => _importCts?.Cancel();

    private async Task RunBusyAsync(string label, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        Progress = label;
        _importCts = new CancellationTokenSource();
        try
        {
            await work(_importCts.Token);
        }
        catch (OperationCanceledException)
        {
            Message = "Cancelled.";
        }
        catch (DocumentImportException ex)
        {
            Message = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Message = ex.Message;
        }
        finally
        {
            IsBusy = false;
            Progress = "";
            _importCts.Dispose();
            _importCts = null;
        }
    }
}

/// <summary>A requirement row for review (status, category, text).</summary>
public sealed partial class RequirementRow(JobRequirement r) : ObservableObject
{
    public JobRequirement Requirement { get; private set; } = r;
    [ObservableProperty] private string _text = r.Text;
    [ObservableProperty] private RequirementCategory _category = r.Category;
    public VerificationStatus Status => Requirement.Status;
    public string Source => Requirement.Source;

    public JobRequirement WithChanges(VerificationStatus? status = null) => Requirement with { Text = Text.Trim(), Category = Category, Status = status ?? Requirement.Status };

    public void Update(JobRequirement r)
    {
        Requirement = r;
        Text = r.Text;
        Category = r.Category;
        OnPropertyChanged(nameof(Status));
    }
}

public sealed record MatchRow(string Strength, string Requirement, string Evidence, string NeedsConfirmation);

public sealed partial class CollectionChoice(KnowledgeCollection c, bool selected) : ObservableObject
{
    public KnowledgeCollection Collection { get; } = c;
    public string Name => Collection.Name;
    [ObservableProperty] private bool _isSelected = selected;
}

public sealed partial class JobProfilesViewModel : PageViewModel
{
    private readonly SqliteJobProfileRepository _jobs;
    private readonly ProfileService _profiles;
    private readonly KnowledgeService _knowledge;
    private readonly AppKnowledgeContextBuilder _contextBuilder;
    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly GenerationRunner _runner;
    private readonly TimeProvider _time;
    private List<JobProfile> _all = [];

    [ObservableProperty] private JobProfile? _selected;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _companyName = "";
    [ObservableProperty] private string _positionTitle = "";
    [ObservableProperty] private string _seniority = "";
    [ObservableProperty] private string _jobDescription = "";
    [ObservableProperty] private string _engine = "";
    [ObservableProperty] private string _engineVersion = "";
    [ObservableProperty] private string _networkingTechnology = "";
    [ObservableProperty] private string _responsibilities = "";
    [ObservableProperty] private string _interviewFormat = "";
    [ObservableProperty] private string _interviewLanguage = "English";
    [ObservableProperty] private string _duration = "";
    [ObservableProperty] private string _companyNotes = "";
    [ObservableProperty] private string _preparationNotes = "";
    [ObservableProperty] private Option<string?>? _candidateProfile;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private RequirementCategory _newRequirementCategory = RequirementCategory.RequiredTechnical;
    [ObservableProperty] private string _newRequirementText = "";
    [ObservableProperty] private string _comparisonSummary = "";

    public JobProfilesViewModel(SqliteJobProfileRepository jobs, ProfileService profiles, KnowledgeService knowledge, AppKnowledgeContextBuilder contextBuilder,
        ISettingsService settings, IDialogService dialogs, GenerationRunner runner, TimeProvider time)
    {
        _jobs = jobs;
        _profiles = profiles;
        _knowledge = knowledge;
        _contextBuilder = contextBuilder;
        _settings = settings;
        _dialogs = dialogs;
        _runner = runner;
        _time = time;
    }

    public override string Title => "Job Profiles";
    public override string Section => "Configure";
    public override string Subtitle => "Target roles, extracted requirements and how they compare with your verified experience.";
    public override SymbolRegular Icon => SymbolRegular.Briefcase24;

    public ObservableCollection<JobProfile> Jobs { get; } = [];
    public ObservableCollection<RequirementRow> Requirements { get; } = [];
    public ObservableCollection<MatchRow> Matches { get; } = [];
    public ObservableCollection<CollectionChoice> Collections { get; } = [];
    public ObservableCollection<Option<string?>> CandidateOptions { get; } = [];
    public IReadOnlyList<RequirementCategory> RequirementCategories { get; } = Enum.GetValues<RequirementCategory>();
    public IReadOnlyList<string> Engines { get; } = ["", "Unity", "Godot", "Other"];
    public IReadOnlyList<string> Languages { get; } = ["English", "Mandarin", "Mixed"];
    public string ActiveJobName => _all.FirstOrDefault(j => j.Id == _settings.Current.ActiveJobProfileId)?.DisplayName ?? "none";
    public bool IsSelectedActive => Selected is not null && Selected.Id == _settings.Current.ActiveJobProfileId;

    public override async Task OnNavigatedToAsync()
    {
        CandidateOptions.Clear();
        CandidateOptions.Add(new Option<string?>(null, "(active profile)"));
        foreach (var p in await _profiles.Profiles.ListAsync()) CandidateOptions.Add(new Option<string?>(p.Id, p.Name));
        await LoadAsync(Selected?.Id ?? _settings.Current.ActiveJobProfileId);
    }

    private async Task LoadAsync(string? selectId)
    {
        _all = (await _jobs.ListAsync()).ToList();
        ApplySearch();
        Selected = Jobs.FirstOrDefault(j => j.Id == selectId) ?? Jobs.FirstOrDefault();
        OnPropertyChanged(nameof(ActiveJobName));
    }

    partial void OnSearchChanged(string value) => ApplySearch();

    private void ApplySearch()
    {
        Jobs.Clear();
        foreach (var j in _all.Where(j => Search.Length == 0 || j.DisplayName.Contains(Search, StringComparison.OrdinalIgnoreCase))) Jobs.Add(j);
    }

    partial void OnSelectedChanged(JobProfile? value)
    {
        OnPropertyChanged(nameof(IsSelectedActive));
        _ = LoadJobAsync(value);
    }

    private async Task LoadJobAsync(JobProfile? j)
    {
        Requirements.Clear();
        Matches.Clear();
        Collections.Clear();
        ComparisonSummary = "";
        if (j is null) return;
        CompanyName = j.CompanyName; PositionTitle = j.PositionTitle; Seniority = j.Seniority; JobDescription = j.JobDescription; Engine = j.Engine;
        EngineVersion = j.EngineVersion; NetworkingTechnology = j.NetworkingTechnology; Responsibilities = j.Responsibilities; InterviewFormat = j.InterviewFormat;
        InterviewLanguage = j.InterviewLanguage; Duration = j.InterviewDurationMinutes?.ToString() ?? ""; CompanyNotes = j.CompanyNotes; PreparationNotes = j.PreparationNotes;
        CandidateProfile = CandidateOptions.FirstOrDefault(o => o.Value == j.CandidateProfileId) ?? CandidateOptions.FirstOrDefault();
        foreach (var r in await _jobs.GetRequirementsAsync(j.Id)) Requirements.Add(new RequirementRow(r));
        foreach (var c in await _knowledge.Repository.ListCollectionsAsync()) Collections.Add(new CollectionChoice(c, j.CollectionIds.Contains(c.Id)));
        await CompareAsync();
    }

    private JobProfile Current() => Selected! with
    {
        CompanyName = CompanyName.Trim(), PositionTitle = PositionTitle.Trim(), Seniority = Seniority.Trim(), JobDescription = JobDescription, Engine = Engine ?? "",
        EngineVersion = EngineVersion.Trim(), NetworkingTechnology = NetworkingTechnology.Trim(), Responsibilities = Responsibilities, InterviewFormat = InterviewFormat,
        InterviewLanguage = InterviewLanguage, InterviewDurationMinutes = int.TryParse(Duration, out var d) && d is > 0 and <= 600 ? d : null,
        CompanyNotes = CompanyNotes, PreparationNotes = PreparationNotes, CandidateProfileId = CandidateProfile?.Value,
        CollectionIds = Collections.Where(c => c.IsSelected).Select(c => c.Collection.Id).ToList(),
    };

    [RelayCommand]
    private async Task NewJobAsync()
    {
        var j = new JobProfile { Id = Guid.NewGuid().ToString("N"), PositionTitle = "New position", CreatedUtc = _time.GetUtcNow() };
        await _jobs.UpsertAsync(j);
        await LoadAsync(j.Id);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Selected is null) return;
        if (string.IsNullOrWhiteSpace(PositionTitle)) { Message = "The position title cannot be empty."; return; }
        var job = Current();
        await _jobs.UpsertAsync(job);
        _contextBuilder.InvalidateJob();
        Message = $"Saved at {DateTime.Now:HH:mm:ss}.";
        await LoadAsync(job.Id);
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Selected is null) return;
        if (!_dialogs.Confirm("Delete job profile", $"Delete '{Selected.DisplayName}' and its requirements?")) return;
        if (IsSelectedActive) await _settings.UpdateAsync(s => s with { ActiveJobProfileId = null });
        await _jobs.DeleteAsync(Selected.Id);
        _contextBuilder.InvalidateJob();
        await LoadAsync(null);
    }

    [RelayCommand]
    private async Task SetActiveAsync()
    {
        if (Selected is null) return;
        var active = IsSelectedActive;
        await _settings.UpdateAsync(s => s with
        {
            ActiveJobProfileId = active ? null : Selected.Id,
            // The job also feeds the live prompt's role / seniority / job description fields.
            Prompt = active ? s.Prompt : s.Prompt with { Role = Selected.PositionTitle, Seniority = Selected.Seniority, JobDescription = Selected.JobDescription },
        });
        _contextBuilder.InvalidateJob();
        OnPropertyChanged(nameof(IsSelectedActive));
        OnPropertyChanged(nameof(ActiveJobName));
        Message = active ? "No job profile is active now." : $"'{Selected.DisplayName}' is active: its role, description, engine and collections are used for live answers.";
    }

    [RelayCommand]
    private async Task ImportDescriptionAsync()
    {
        var path = _dialogs.OpenFile("Import job description", "Job description (*.txt;*.md;*.pdf;*.docx;*.html)|*.txt;*.md;*.pdf;*.docx;*.html;*.htm");
        if (path is null) return;
        try
        {
            var parser = _knowledge.Parsers.For(path) ?? throw new DocumentImportException("Unsupported format.", true);
            await using var stream = File.OpenRead(path);
            var doc = await parser.ParseAsync(stream, Path.GetFileName(path), _settings.Current.Knowledge.ToLimits(), default);
            JobDescription = string.Join("\n\n", doc.Sections.Select(s => string.IsNullOrEmpty(s.Heading) ? s.Text : $"{s.Heading.Split('›')[^1].Trim()}\n{s.Text}"));
            Message = "Imported. Review the text, then save and extract requirements.";
        }
        catch (Exception ex) when (ex is DocumentImportException or IOException or UnauthorizedAccessException)
        {
            _dialogs.Error("Import job description", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ExtractRequirementsAsync()
    {
        if (Selected is null || string.IsNullOrWhiteSpace(JobDescription)) { Message = "Paste or import the job description first."; return; }
        await SaveAsync();
        var found = JobRequirementExtractor.Extract(JobDescription, Selected!.Id);
        await MergeRequirementsAsync(found, "locally");
    }

    [RelayCommand]
    private async Task ExtractRequirementsWithAiAsync()
    {
        if (Selected is null || string.IsNullOrWhiteSpace(JobDescription)) { Message = "Paste or import the job description first."; return; }
        var s = _settings.Current;
        if (!s.Knowledge.AllowLlmExtraction)
        {
            _dialogs.Info("AI extraction is off", "Turn on \"Allow AI extraction\" in Knowledge & Retrieval settings first.");
            return;
        }
        var plan = _runner.Router.Plan(s, LlmTask.DocumentExtraction, out var reason);
        if (plan.Count == 0) { _dialogs.Error("AI extraction", reason ?? "No AI provider is available."); return; }
        if (!_dialogs.Confirm("Send job description to AI provider", $"The job description (up to {LlmExtraction.MaxCharsSent:N0} characters) will be sent to {plan[0].Name} ({plan[0].Kind}, model {plan[0].Model}). Continue?")) return;
        await SaveAsync();
        IsBusy = true;
        try
        {
            var r = await LlmExtraction.ExtractRequirementsAsync(_runner, s, JobDescription, Selected!.Id, default);
            if (r.Error is not null) { Message = r.Error; return; }
            await MergeRequirementsAsync(r.Items, $"with {r.Provider}" + (r.Discarded > 0 ? $" ({r.Discarded} not found in the posting were discarded)" : ""));
        }
        finally { IsBusy = false; }
    }

    private async Task MergeRequirementsAsync(IReadOnlyList<JobRequirement> found, string how)
    {
        var existing = Requirements.Select(r => r.Requirement).ToList();
        var fresh = found.Where(f => existing.All(e => !e.Text.Equals(f.Text, StringComparison.OrdinalIgnoreCase))).ToList();
        await _jobs.ReplaceRequirementsAsync(Selected!.Id, existing.Concat(fresh).ToList());
        Message = $"{fresh.Count} requirement(s) extracted {how}. Review them: approve, edit or reject.";
        await LoadJobAsync(Selected);
    }

    private async Task SaveRequirementAsync(RequirementRow row, VerificationStatus? status)
    {
        var r = row.WithChanges(status);
        await _jobs.UpsertRequirementAsync(r);
        row.Update(r);
        await CompareAsync();
    }

    [RelayCommand] private Task ApproveRequirementAsync(RequirementRow row) => SaveRequirementAsync(row, VerificationStatus.Approved);
    [RelayCommand] private Task RejectRequirementAsync(RequirementRow row) => SaveRequirementAsync(row, VerificationStatus.Rejected);
    [RelayCommand] private Task SaveRequirementEditAsync(RequirementRow row) => SaveRequirementAsync(row, null);

    [RelayCommand]
    private async Task DeleteRequirementAsync(RequirementRow row)
    {
        await _jobs.DeleteRequirementAsync(row.Requirement.Id);
        Requirements.Remove(row);
        await CompareAsync();
    }

    [RelayCommand]
    private async Task AddRequirementAsync()
    {
        if (Selected is null || string.IsNullOrWhiteSpace(NewRequirementText)) return;
        var r = new JobRequirement { Id = Guid.NewGuid().ToString("N"), JobId = Selected.Id, Category = NewRequirementCategory, Text = NewRequirementText.Trim(), Status = VerificationStatus.Approved, Source = "manual" };
        await _jobs.UpsertRequirementAsync(r);
        Requirements.Add(new RequirementRow(r));
        NewRequirementText = "";
        await CompareAsync();
    }

    [RelayCommand]
    private async Task CompareAsync()
    {
        Matches.Clear();
        if (Selected is null) return;
        var profileId = CandidateProfile?.Value ?? _settings.Current.ActiveCandidateProfileId;
        if (profileId is null) { ComparisonSummary = "No candidate profile to compare with."; return; }
        var reqs = Requirements.Select(r => r.Requirement).ToList();
        if (reqs.Count == 0) { ComparisonSummary = "Extract or add requirements to compare."; return; }
        var cmp = CandidateJobComparer.Compare(reqs, await _profiles.Profiles.GetFactsAsync(profileId), await _profiles.Profiles.GetProjectsAsync(profileId), _knowledge.Terminology);
        foreach (var m in cmp.Matches.OrderBy(m => m.Strength))
            Matches.Add(new MatchRow(m.Strength.ToString(), m.Requirement.Text, string.Join("; ", m.Evidence), string.Join("; ", m.UnverifiedEvidence)));
        ComparisonSummary = $"{cmp.Strong.Count()} strong · {cmp.Partial.Count()} partial · {cmp.Missing.Count()} not found."
                            + (cmp.TopicsToStudy.Count > 0 ? $" Topics to study: {string.Join(", ", cmp.TopicsToStudy)}." : "")
                            + "\n" + CandidateJobComparison.Disclaimer;
    }
}
