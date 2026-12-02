using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.Services;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Export;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Storage;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

/// <summary>One reviewable transcript line: original text, editable correction, speaker and note.</summary>
public sealed partial class TranscriptRowViewModel : ObservableObject
{
    private readonly IPinyinService _pinyin;
    private readonly PinyinFormat _format;

    public TranscriptRowViewModel(TranscriptLine line, IPinyinService pinyin, PinyinFormat format)
    {
        Line = line;
        _pinyin = pinyin;
        _format = format;
        _editText = line.Text;
        _speaker = line.Channel;
        _note = line.Note;
    }

    public TranscriptLine Line { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Pinyin), nameof(IsDirty))] private string _editText;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsDirty))] private AudioChannel _speaker;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsDirty))] private string _note;
    /// <summary>Caret position in the edit box (split point), tracked by a view behaviour.</summary>
    [ObservableProperty] private int _caretIndex;

    public string Time => ExportBuilder.Timestamp(Line.Start);
    public bool IsEdited => Line.IsEdited;
    public bool Removed => Line.Removed;
    public bool ShowOriginal => Line.IsEdited && Line.OriginalText.Length > 0 && Line.OriginalText != Line.Text;
    public string OriginalText => Line.OriginalText;
    public string RevisionInfo => Line.IsEdited ? $"revision {Line.Revision} · {Line.Origin} · {Line.EditedUtc?.ToLocalTime():yyyy-MM-dd HH:mm}" : "";
    public bool IsDirty => EditText.Trim() != Line.Text || Speaker != Line.Channel || Note.Trim() != Line.Note;
    /// <summary>Recomputed from the corrected text as you type (never stored).</summary>
    public string Pinyin => EditText.Any(Core.Conversation.ScriptDetector.IsHan) ? _pinyin.Render(_pinyin.Convert(EditText), _format) : "";
}

public sealed class SummarySectionRow(string title, IReadOnlyList<SummaryItem> items, IPinyinService pinyin, PinyinFormat format)
{
    public string Title { get; } = title;
    public IReadOnlyList<SummaryLineRow> Items { get; } = items.Select(i => new SummaryLineRow(i.English, i.Mandarin,
        i.Mandarin.Length > 0 ? pinyin.Render(pinyin.Convert(i.Mandarin), format) : "")).ToList();
}

public sealed record SummaryLineRow(string English, string Mandarin, string Pinyin);

public sealed partial class SessionHistoryViewModel : PageViewModel
{
    private readonly ISessionRepository _repository;
    private readonly ISessionLibrary _library;
    private readonly IDialogService _dialogs;
    private readonly IPinyinService _pinyin;
    private readonly ISettingsService _settings;
    private readonly ProfileService? _profiles;
    private readonly SqliteJobProfileRepository? _jobs;
    private readonly GenerationRunner? _runner;
    private readonly IExportDialogService? _export;
    private CancellationTokenSource? _cts;

    public const int PageSize = 50;

    // Filters
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private Option<SessionKind?>? _kind;
    [ObservableProperty] private Option<DetectedLanguage?>? _language;
    [ObservableProperty] private Option<string?>? _candidateFilter;
    [ObservableProperty] private Option<string?>? _jobFilter;
    [ObservableProperty] private DateTime? _fromDate;
    [ObservableProperty] private DateTime? _toDate;
    [ObservableProperty] private bool _favoritesOnly;
    [ObservableProperty] private string _tagFilter = "";
    [ObservableProperty] private SessionSort _sort = SessionSort.Newest;
    [ObservableProperty] private int _page;
    [ObservableProperty] private int _total;

    // Selection / detail
    [ObservableProperty] private SessionListItem? _selected;
    [ObservableProperty] private string _renameText = "";
    [ObservableProperty] private string _detailSummary = "";
    [ObservableProperty] private bool _favorite;
    [ObservableProperty] private string _tagsText = "";
    [ObservableProperty] private string _company = "";
    [ObservableProperty] private string _role = "";
    [ObservableProperty] private Option<string?>? _candidate;
    [ObservableProperty] private Option<string?>? _job;
    [ObservableProperty] private bool _isInterrupted;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyText = "";

    // Summary
    [ObservableProperty] private SessionSummary? _summary;
    [ObservableProperty] private string _summaryLanguage = "English";
    [ObservableProperty] private string _summaryEditText = "";
    [ObservableProperty] private bool _isEditingSummary;

    public SessionHistoryViewModel(ISessionRepository repository, ISessionLibrary library, IDialogService dialogs, IPinyinService pinyin, ISettingsService settings,
        ProfileService? profiles = null, SqliteJobProfileRepository? jobs = null, GenerationRunner? runner = null, IExportDialogService? export = null)
    {
        _repository = repository;
        _library = library;
        _dialogs = dialogs;
        _pinyin = pinyin;
        _settings = settings;
        _profiles = profiles;
        _jobs = jobs;
        _runner = runner;
        _export = export;
        Kinds = [new(null, "All types"), .. Enum.GetValues<SessionKind>().Select(k => new Option<SessionKind?>(k, k.ToString()))];
        Languages = [new(null, "Any language"), new(DetectedLanguage.English, "English"), new(DetectedLanguage.Mandarin, "Mandarin"), new(DetectedLanguage.Mixed, "Mixed")];
        _kind = Kinds[0];
        _language = Languages[0];
    }

    public override string Title => "Session History";
    public override string Section => "Workspace";
    public override string Subtitle => "Search, review and correct transcripts, summarize and export locally stored sessions.";
    public override SymbolRegular Icon => SymbolRegular.History24;

    public ObservableCollection<SessionListItem> Results { get; } = [];
    public ObservableCollection<TranscriptRowViewModel> Transcript { get; } = [];
    public ObservableCollection<HistorySuggestionRow> Suggestions { get; } = [];
    public ObservableCollection<SummarySectionRow> SummarySections { get; } = [];
    public IReadOnlyList<Option<SessionKind?>> Kinds { get; }
    public IReadOnlyList<Option<DetectedLanguage?>> Languages { get; }
    public ObservableCollection<Option<string?>> CandidateOptions { get; } = [];
    public ObservableCollection<Option<string?>> JobOptions { get; } = [];
    public ObservableCollection<string> Tags { get; } = [];
    public IReadOnlyList<SessionSort> Sorts { get; } = Enum.GetValues<SessionSort>();
    public IReadOnlyList<AudioChannel> Speakers { get; } = [AudioChannel.Interviewer, AudioChannel.Candidate];
    public IReadOnlyList<string> SummaryLanguages { get; } = ["English", "Mandarin", "Both"];
    public string PageText => Total == 0 ? "No sessions" : $"{Page * PageSize + 1}–{Math.Min(Total, (Page + 1) * PageSize)} of {Total}";
    public bool CanPrevious => Page > 0;
    public bool CanNext => (Page + 1) * PageSize < Total;
    public bool HasSummary => Summary is not null;
    public string SummaryInfo => Summary is { } s
        ? $"{(s.EditedText is not null ? "Edited by you · " : "")}Generated by {s.Provider} {s.Model} ({s.Method}, {s.Language}) on {s.UpdatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}. AI summary of the conversation; it does not judge hiring outcomes."
        : "No summary yet.";

    public override async Task OnNavigatedToAsync()
    {
        await LoadFilterOptionsAsync();
        await SearchAsync();
    }

    private async Task LoadFilterOptionsAsync()
    {
        var keepC = CandidateFilter?.Value;
        var keepJ = JobFilter?.Value;
        CandidateOptions.Clear();
        CandidateOptions.Add(new(null, "Any candidate profile"));
        if (_profiles is not null) foreach (var p in await _profiles.Profiles.ListAsync()) CandidateOptions.Add(new(p.Id, p.Name));
        JobOptions.Clear();
        JobOptions.Add(new(null, "Any job profile"));
        if (_jobs is not null) foreach (var j in await _jobs.ListAsync()) JobOptions.Add(new(j.Id, j.DisplayName));
        CandidateFilter = CandidateOptions.FirstOrDefault(o => o.Value == keepC) ?? CandidateOptions[0];
        JobFilter = JobOptions.FirstOrDefault(o => o.Value == keepJ) ?? JobOptions[0];
        Tags.Clear();
        Tags.Add("");
        foreach (var t in await _library.AllTagsAsync()) Tags.Add(t);
    }

    private SessionQuery BuildQuery() => new()
    {
        Text = string.IsNullOrWhiteSpace(Query) ? null : Query,
        Kind = Kind?.Value,
        Language = Language?.Value,
        CandidateProfileId = CandidateFilter?.Value,
        JobProfileId = JobFilter?.Value,
        FromUtc = FromDate is { } f ? new DateTimeOffset(f.Date) : null,
        ToUtc = ToDate is { } t ? new DateTimeOffset(t.Date.AddDays(1).AddTicks(-1)) : null,
        FavoritesOnly = FavoritesOnly,
        Tag = string.IsNullOrWhiteSpace(TagFilter) ? null : TagFilter,
        Sort = Sort,
        Skip = Page * PageSize,
        Take = PageSize,
    };

    [RelayCommand]
    private async Task SearchAsync()
    {
        var previous = Selected?.Session.Id;
        var page = await _library.QueryAsync(BuildQuery());
        Total = page.Total;
        Results.Clear();
        foreach (var r in page.Items) Results.Add(r);
        Selected = Results.FirstOrDefault(r => r.Session.Id == previous) ?? Results.FirstOrDefault();
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(CanPrevious));
        OnPropertyChanged(nameof(CanNext));
    }

    [RelayCommand]
    private async Task ApplyFiltersAsync()
    {
        Page = 0;
        await SearchAsync();
    }

    [RelayCommand]
    private async Task ClearFiltersAsync()
    {
        Query = "";
        Kind = Kinds[0];
        Language = Languages[0];
        CandidateFilter = CandidateOptions.FirstOrDefault();
        JobFilter = JobOptions.FirstOrDefault();
        FromDate = ToDate = null;
        FavoritesOnly = false;
        TagFilter = "";
        Sort = SessionSort.Newest;
        await ApplyFiltersAsync();
    }

    [RelayCommand] private async Task NextPageAsync() { if (CanNext) { Page++; await SearchAsync(); } }
    [RelayCommand] private async Task PreviousPageAsync() { if (CanPrevious) { Page--; await SearchAsync(); } }

    partial void OnSortChanged(SessionSort value) => _ = ApplyFiltersAsync();
    partial void OnFavoritesOnlyChanged(bool value) => _ = ApplyFiltersAsync();

    async partial void OnSelectedChanged(SessionListItem? value)
    {
        if (_suppressReload) return;
        Transcript.Clear();
        Suggestions.Clear();
        SummarySections.Clear();
        Summary = null;
        IsEditingSummary = false;
        RenameText = value?.Session.Name ?? "";
        DetailSummary = "";
        Message = "";
        if (value is null) return;
        var s = value.Session;
        var m = value.Metadata;
        IsInterrupted = m.Status == SessionStatus.Interrupted;
        DetailSummary = $"{s.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {(s.Duration is { } d ? d.ToString(@"hh\:mm\:ss") : IsInterrupted ? "interrupted" : "not ended")} · {s.Kind} · {s.ProviderName} {s.Model}";
        Favorite = m.Favorite;
        TagsText = string.Join(", ", m.Tags);
        Company = m.Company;
        Role = m.Role;
        Candidate = CandidateOptions.FirstOrDefault(o => o.Value == m.CandidateProfileId) ?? CandidateOptions.FirstOrDefault();
        Job = JobOptions.FirstOrDefault(o => o.Value == m.JobProfileId) ?? JobOptions.FirstOrDefault();
        await LoadTranscriptAsync(s.Id);
        var sources = (await _repository.GetSuggestionSourcesAsync(s.Id)).ToLookup(x => x.SuggestionId);
        foreach (var sug in await _repository.GetSuggestionsAsync(s.Id)) Suggestions.Add(new HistorySuggestionRow(sug, sources[sug.Id].ToList()));
        ShowSummary(await _library.GetSummaryAsync(s.Id));
    }

    private async Task LoadTranscriptAsync(string sessionId)
    {
        Transcript.Clear();
        var format = _settings.Current.Language.PinyinFormat;
        foreach (var l in await _library.GetTranscriptAsync(sessionId)) Transcript.Add(new TranscriptRowViewModel(l, _pinyin, format));
    }

    // ---- Metadata ----

    [RelayCommand]
    private async Task RenameAsync()
    {
        if (Selected is null || string.IsNullOrWhiteSpace(RenameText)) return;
        await _repository.RenameSessionAsync(Selected.Session.Id, RenameText);
        await SearchAsync();
    }

    [RelayCommand]
    private async Task SaveDetailsAsync()
    {
        if (Selected is null) return;
        var m = Selected.Metadata with
        {
            Favorite = Favorite,
            Tags = TagsText.Split([',', '，', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Company = Company,
            Role = Role,
            CandidateProfileId = Candidate?.Value,
            JobProfileId = Job?.Value,
        };
        await _library.SaveMetadataAsync(m);
        if (!string.IsNullOrWhiteSpace(RenameText) && RenameText.Trim() != Selected.Session.Name) await _repository.RenameSessionAsync(Selected.Session.Id, RenameText);
        Message = $"Saved at {DateTime.Now:HH:mm:ss}.";
        await LoadFilterOptionsAsync();
        await SearchAsync();
    }

    async partial void OnFavoriteChanged(bool value)
    {
        if (Selected is null || Selected.Metadata.Favorite == value) return;
        await _library.SaveMetadataAsync(Selected.Metadata with { Favorite = value });
        var index = Results.IndexOf(Selected);
        var updated = Selected with { Metadata = Selected.Metadata with { Favorite = value } };
        if (index >= 0) Results[index] = updated;
        _suppressReload = true;
        Selected = updated;
        _suppressReload = false;
    }

    private bool _suppressReload;

    [RelayCommand]
    private async Task ToggleFavoriteAsync(SessionListItem? item)
    {
        item ??= Selected;
        if (item is null) return;
        await _library.SaveMetadataAsync(item.Metadata with { Favorite = !item.Metadata.Favorite });
        await SearchAsync();
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Selected is null) return;
        if (!_dialogs.Confirm("Delete session", $"Permanently delete '{Selected.Session.Name}' with its transcript, corrections, suggestions, sources and summary?")) return;
        await _repository.DeleteSessionAsync(Selected.Session.Id);
        Selected = null;
        await SearchAsync();
    }

    // ---- Transcript corrections ----

    private string SessionId => Selected?.Session.Id ?? throw new InvalidOperationException("No session selected.");

    private async Task RunEditAsync(Func<DateTimeOffset, Task> edit)
    {
        if (Selected is null) return;
        try
        {
            await edit(DateTimeOffset.UtcNow);
            await LoadTranscriptAsync(SessionId);
            Message = "Correction saved. The original transcription is kept and can be exported or restored.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Message = ex.Message;
        }
    }

    [RelayCommand]
    private Task SaveLineAsync(TranscriptRowViewModel row) => RunEditAsync(async now =>
        await _library.SaveEditAsync(TranscriptEditor.Edit(SessionId, row.Line, row.EditText, row.Speaker, row.Note, now)));

    [RelayCommand]
    private Task RemoveLineAsync(TranscriptRowViewModel row) => RunEditAsync(async now =>
        await _library.SaveEditAsync(TranscriptEditor.Remove(SessionId, row.Line, !row.Removed, now)));

    [RelayCommand]
    private Task RestoreLineAsync(TranscriptRowViewModel row) => RunEditAsync(async _ =>
    {
        if (row.Line.EditId is not { } id) return;
        if (row.Line.SourceSegmentId is null && !_dialogs.Confirm("Remove line", "This line was created by a split. Remove it?")) return;
        await _library.DeleteEditAsync(id);
    });

    [RelayCommand]
    private Task MergeWithNextAsync(TranscriptRowViewModel row) => RunEditAsync(async now =>
    {
        var visible = Transcript.Where(r => !r.Removed).ToList();
        var i = visible.IndexOf(row);
        if (i < 0 || i + 1 >= visible.Count) throw new InvalidOperationException("There is no following line to merge with.");
        var (first, second) = TranscriptEditor.Merge(SessionId, row.Line with { Text = row.EditText.Trim() }, visible[i + 1].Line, now);
        await _library.SaveEditAsync(first);
        await _library.SaveEditAsync(second);
    });

    [RelayCommand]
    private Task SplitLineAsync(TranscriptRowViewModel row) => RunEditAsync(async now =>
    {
        var (first, second) = TranscriptEditor.Split(SessionId, row.Line with { Text = row.EditText }, row.CaretIndex, now);
        await _library.SaveEditAsync(first);
        await _library.SaveEditAsync(second);
    });

    [RelayCommand]
    private async Task ResetCorrectionsAsync()
    {
        if (Selected is null || !_dialogs.Confirm("Restore original transcript", "Discard every correction, note, merge and split of this session and show the original transcription again?")) return;
        await _library.ResetEditsAsync(SessionId);
        await LoadTranscriptAsync(SessionId);
        Message = "All corrections were discarded.";
    }

    // ---- Summary ----

    private void ShowSummary(SessionSummary? s)
    {
        Summary = s;
        SummarySections.Clear();
        if (s is not null)
        {
            var f = _settings.Current.Language.PinyinFormat;
            var c = s.Generated;
            foreach (var (title, items) in new (string, IReadOnlyList<SummaryItem>)[]
            {
                ("Overview", [c.Overview]), ("Major technical topics", c.Topics), ("Questions asked", c.QuestionsAsked), ("Candidate answers", c.CandidateAnswers),
                ("Important discussion points", c.DiscussionPoints), ("Unanswered questions", c.UnansweredQuestions), ("Technical knowledge gaps", c.KnowledgeGaps),
                ("Potential improvements", c.Improvements), ("Recommended study topics", c.StudyTopics), ("Follow-up notes", c.FollowUpNotes),
            })
            {
                var nonEmpty = items.Where(i => i.English.Length > 0 || i.Mandarin.Length > 0).ToList();
                if (nonEmpty.Count > 0) SummarySections.Add(new SummarySectionRow(title, nonEmpty, _pinyin, f));
            }
            SummaryEditText = s.EditedText ?? SessionSummarizer.ToMarkdown(s.Generated);
        }
        OnPropertyChanged(nameof(HasSummary));
        OnPropertyChanged(nameof(SummaryInfo));
    }

    [RelayCommand]
    private async Task GenerateSummaryAsync()
    {
        if (Selected is null || _runner is null) return;
        var s = _settings.Current;
        var plan = _runner.Router.Plan(s, LlmTask.ConversationSummarization, out var reason);
        if (plan.Count == 0) { _dialogs.Error("Summary", reason ?? "No AI provider is available."); return; }
        var p = plan[0];
        var lines = Transcript.Count(r => !r.Removed);
        if (p.Kind != LlmProviderKind.Mock && !_dialogs.Confirm("Send transcript to AI provider",
                $"The transcript of '{Selected.Session.Name}' ({lines} lines, corrections included) will be sent to {p.Name} ({p.Kind}, model {p.Model}) to write the summary. " +
                "Long transcripts are sent in parts. AI suggestions and your notes are not sent. Continue?"))
            return;
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            var transcript = await _library.GetTranscriptAsync(SessionId, _cts.Token);
            var summary = await new SessionSummarizer(_runner).SummarizeAsync(Selected.Session, transcript, SummaryLanguage, s, DateTimeOffset.UtcNow,
                new Progress<string>(t => BusyText = t), _cts.Token);
            await _library.SaveSummaryAsync(summary, _cts.Token);
            var topics = summary.Generated.Topics.Select(t => t.English.Length > 0 ? t.English : t.Mandarin).Take(12).ToList();
            await _library.SaveMetadataAsync(Selected.Metadata with { Topics = topics }, _cts.Token);
            ShowSummary(summary);
            Message = "Summary generated and saved. You can edit it before exporting.";
        }
        catch (OperationCanceledException) { Message = "Summary cancelled."; }
        catch (InvalidOperationException ex) { Message = ex.Message; }
        finally
        {
            IsBusy = false;
            BusyText = "";
            _cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand] private void Cancel() => _cts?.Cancel();

    [RelayCommand] private void EditSummary() => IsEditingSummary = true;

    [RelayCommand]
    private async Task SaveSummaryEditAsync()
    {
        if (Summary is null) return;
        var updated = Summary with { EditedText = SummaryEditText.Trim(), UpdatedUtc = DateTimeOffset.UtcNow };
        await _library.SaveSummaryAsync(updated);
        IsEditingSummary = false;
        ShowSummary(updated);
        Message = "Your edited summary was saved; the generated version is kept.";
    }

    [RelayCommand]
    private async Task RevertSummaryAsync()
    {
        if (Summary is null) return;
        var reverted = Summary with { EditedText = null, UpdatedUtc = DateTimeOffset.UtcNow };
        await _library.SaveSummaryAsync(reverted);
        IsEditingSummary = false;
        ShowSummary(reverted);
    }

    [RelayCommand]
    private async Task DeleteSummaryAsync()
    {
        if (Summary is null || !_dialogs.Confirm("Delete summary", "Delete the summary of this session?")) return;
        await _library.DeleteSummaryAsync(SessionId);
        ShowSummary(null);
    }

    // ---- Export ----

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Selected is null || _export is null) return;
        var id = SessionId;
        var meta = await _library.GetMetadataAsync(id);
        var data = new SessionExportData
        {
            Session = Selected.Session,
            Metadata = meta,
            Transcript = await _library.GetTranscriptAsync(id),
            Suggestions = await _repository.GetSuggestionsAsync(id),
            Sources = await _repository.GetSuggestionSourcesAsync(id),
            Summary = await _library.GetSummaryAsync(id),
            CandidateName = CandidateOptions.FirstOrDefault(o => o.Value is not null && o.Value == meta.CandidateProfileId)?.Label,
            JobTitle = JobOptions.FirstOrDefault(o => o.Value is not null && o.Value == meta.JobProfileId)?.Label,
        };
        _export.Show(new ExportSource(Selected.Session.Name, Selected.Session.StartedUtc, (b, o) => b.Build(data, o, DateTimeOffset.UtcNow), IsMock: false));
    }
}
