using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.Services;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Export;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Export;

namespace InterviewAssistant.App.ViewModels;

/// <summary>What is being exported: a session or a mock interview, built on demand for the chosen options.</summary>
public sealed record ExportSource(string Title, DateTimeOffset Date, Func<ExportBuilder, ExportOptions, ExportDocument> Build, bool IsMock);

public sealed partial class ExportDialogViewModel : ObservableObject
{
    private readonly ExportSource _source;
    private readonly ExportService _service;
    private readonly ExportBuilder _builder;
    private readonly IDialogService _dialogs;
    private CancellationTokenSource? _cts;
    private bool _ready;

    [ObservableProperty] private Option<ExportFormat> _format;
    [ObservableProperty] private Option<ExportContent> _content;
    [ObservableProperty] private Option<ExportLanguage> _language;
    [ObservableProperty] private Option<PinyinFormat?> _pinyin;
    [ObservableProperty] private bool _mandarinFirst;
    [ObservableProperty] private bool _includeTimestamps = true;
    [ObservableProperty] private bool _includeSpeakers = true;
    [ObservableProperty] private bool _includeConcepts = true;
    [ObservableProperty] private bool _includeSources = true;
    [ObservableProperty] private bool _includeMetadata = true;
    [ObservableProperty] private bool _includeScores = true;
    [ObservableProperty] private bool _includeToc;
    [ObservableProperty] private bool _includeNotes = true;
    [ObservableProperty] private bool _useCorrected = true;
    [ObservableProperty] private string _preview = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _lastPath;

    public ExportDialogViewModel(ExportSource source, ExportService service, IPinyinService pinyin, IDialogService dialogs, AppSettings settings)
    {
        _source = source;
        _service = service;
        _builder = new ExportBuilder(pinyin);
        _dialogs = dialogs;
        Formats = service.Providers.OrderBy(p => p.Format).Select(p => new Option<ExportFormat>(p.Format, $"{p.DisplayName} ({p.Extension})")).ToList();
        Contents = source.IsMock
            ? [new(ExportContent.MockEvaluation, "Mock interview report and evaluation")]
            :
            [
                new(ExportContent.CompleteReport, "Complete session report"),
                new(ExportContent.CompleteConversation, "Complete conversation (dialogue + AI suggestions)"),
                new(ExportContent.OriginalConversation, "Original conversation only"),
                new(ExportContent.InterviewerQuestionsOnly, "Interviewer questions only"),
                new(ExportContent.CandidateAnswersOnly, "Candidate answers only"),
                new(ExportContent.CoachingSuggestions, "AI coaching suggestions"),
                new(ExportContent.TechnicalQuestionsAndAnswers, "Technical questions and answers"),
                new(ExportContent.Summary, "Interview summary"),
            ];
        Languages = [new(ExportLanguage.Both, "English and Mandarin"), new(ExportLanguage.English, "English"), new(ExportLanguage.Mandarin, "Mandarin"), new(ExportLanguage.Original, "Original language")];
        PinyinOptions = [new(PinyinFormat.ToneMarks, "Pinyin with tone marks"), new(PinyinFormat.ToneNumbers, "Pinyin with tone numbers"), new(PinyinFormat.NoTones, "Pinyin without tones"), new(null, "No Pinyin")];
        _format = Formats.First(f => f.Value == ExportFormat.Docx);
        _content = Contents[0];
        var l = settings.Language;
        _language = Languages.First(x => x.Value == (l.AnswerLanguage switch { AnswerLanguageMode.EnglishOnly => ExportLanguage.English, AnswerLanguageMode.MandarinOnly => ExportLanguage.Mandarin, _ => ExportLanguage.Both }));
        _pinyin = l.ShowPinyin ? PinyinOptions.First(p => p.Value == l.PinyinFormat) : PinyinOptions[^1];
        _mandarinFirst = l.DisplayOrder == BilingualOrder.MandarinFirst;
        _ready = true;
        UpdatePreview();
    }

    public string Title => $"Export — {_source.Title}";
    public IReadOnlyList<Option<ExportFormat>> Formats { get; }
    public IReadOnlyList<Option<ExportContent>> Contents { get; }
    public IReadOnlyList<Option<ExportLanguage>> Languages { get; }
    public IReadOnlyList<Option<PinyinFormat?>> PinyinOptions { get; }
    public bool IsSession => !_source.IsMock;
    public string LanguageNote => "Spoken lines are exported in the language they were spoken; only AI-generated content (suggestions, summaries, evaluations) is available in English and Mandarin. Pinyin is added under Mandarin text.";

    public ExportOptions Options() => new()
    {
        Format = Format.Value, Content = Content.Value, Language = Language.Value, Pinyin = Pinyin.Value, MandarinFirst = MandarinFirst,
        IncludeTimestamps = IncludeTimestamps, IncludeSpeakers = IncludeSpeakers, IncludeConcepts = IncludeConcepts, IncludeSources = IncludeSources,
        IncludeMetadata = IncludeMetadata, IncludeScores = IncludeScores, IncludeTableOfContents = IncludeToc, IncludeNotes = IncludeNotes, UseCorrectedTranscript = UseCorrected,
    };

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_ready && e.PropertyName is not (nameof(Preview) or nameof(Message) or nameof(IsBusy) or nameof(LastPath))) UpdatePreview();
    }

    private void UpdatePreview()
    {
        try { Preview = ExportService.Preview(_source.Build(_builder, Options())); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { Preview = "Preview unavailable: " + ex.Message; }
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        var provider = _service.For(Format.Value);
        var name = ExportBuilder.DefaultFileName(_source.Date, _source.Title, provider.Extension);
        // The Save dialog asks before replacing an existing file; only a confirmed choice overwrites.
        var path = _dialogs.SaveFile("Export", _service.DialogFilter(Format.Value), name);
        if (path is null) return;
        IsBusy = true;
        Message = "Exporting…";
        _cts = new CancellationTokenSource();
        try
        {
            var doc = _source.Build(_builder, Options());
            var result = await _service.ExportAsync(doc, path, File.Exists(path) ? ExistingFilePolicy.Overwrite : ExistingFilePolicy.Fail, _cts.Token);
            LastPath = result.Path;
            Message = $"Saved {Path.GetFileName(result.Path)} ({result.Bytes / 1024.0:0.#} KB) in {result.Elapsed.TotalMilliseconds:0} ms.";
        }
        catch (OperationCanceledException) { Message = "Export cancelled; no file was written."; }
        catch (ExportException ex) { Message = ex.Message; }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand] private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void OpenFolder()
    {
        if (LastPath is not null) _dialogs.OpenFolder(Path.GetDirectoryName(LastPath)!);
    }
}
