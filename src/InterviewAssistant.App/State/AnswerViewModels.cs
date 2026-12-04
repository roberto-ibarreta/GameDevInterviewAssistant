using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;

namespace InterviewAssistant.App.State;

/// <summary>
/// One aligned sentence: Mandarin (with its own Pinyin line directly beneath) and English.
/// Re-renders Pinyin and visibility when display settings change, without regeneration.
/// </summary>
public sealed partial class AnswerPairViewModel : ObservableObject
{
    private readonly IPinyinService _pinyin;
    private PinyinResult? _pinyinResult;

    [ObservableProperty] private string _english = "";
    [ObservableProperty] private string _mandarin = "";
    [ObservableProperty] private string _pinyinText = "";
    [ObservableProperty] private string? _pinyinToolTip;
    [ObservableProperty] private bool _isStreaming = true;

    public AnswerPairViewModel(DisplayState display, IPinyinService pinyin, AnswerPartKind kind, int index)
    {
        Display = display;
        _pinyin = pinyin;
        Kind = kind;
        Index = index;
        // Weak subscription: answers in history must not be kept alive by the singleton display state.
        PropertyChangedEventManager.AddHandler(display, OnDisplayChanged, string.Empty);
    }

    public DisplayState Display { get; }
    public AnswerPartKind Kind { get; }
    public int Index { get; }

    public bool HasEnglish => !string.IsNullOrEmpty(English);
    public bool ShowMandarinBlock => Display.ShowMandarin && !string.IsNullOrEmpty(Mandarin);
    public bool ShowPinyinLine => ShowMandarinBlock && Display.ShowPinyin && PinyinText.Length > 0;
    public bool ShowEnglishTop => Display.ShowEnglish && HasEnglish && (!Display.MandarinFirst || !ShowMandarinBlock);
    public bool ShowEnglishBottom => Display.ShowEnglish && HasEnglish && Display.MandarinFirst && ShowMandarinBlock;

    /// <summary>Set when the answer finished in bilingual mode but this sentence has only one language.</summary>
    [ObservableProperty] private bool _missingTranslation;

    public void Apply(AnswerLineEvent line)
    {
        if (line.LanguageCorrected)
        {
            // The streamed partial text went into the slot of the (wrong) tagged language: move it.
            if (line.Lang == AnswerLang.English && Mandarin == line.Text) Mandarin = "";
            if (line.Lang == AnswerLang.Mandarin && English == line.Text) English = "";
            if (line.Lang == AnswerLang.English && !string.IsNullOrEmpty(Mandarin) && line.Text.StartsWith(Mandarin, StringComparison.Ordinal)) Mandarin = "";
            if (line.Lang == AnswerLang.Mandarin && !string.IsNullOrEmpty(English) && line.Text.StartsWith(English, StringComparison.Ordinal)) English = "";
        }
        if (line.Lang == AnswerLang.Mandarin)
        {
            Mandarin = line.Text;
            if (line.IsComplete && line.Pinyin is not null)
            {
                _pinyinResult = line.Pinyin;
                RefreshPinyin();
            }
        }
        else
        {
            English = line.Text;
        }
        if (line.IsComplete) IsStreaming = false;
    }

    public void RefreshPinyin()
    {
        if (_pinyinResult is null)
        {
            PinyinText = "";
            PinyinToolTip = null;
            return;
        }
        PinyinText = _pinyin.Render(_pinyinResult, Display.PinyinFormat);
        var uncertain = _pinyinResult.Tokens.Where(t => t.IsUncertain).ToList();
        PinyinToolTip = uncertain.Count == 0
            ? null
            : "Uncertain readings (marked ?): " + string.Join("; ", uncertain.Select(t =>
                t.Alternatives.Count > 0 ? $"{t.Source}: {string.Join(" / ", t.Alternatives)}" : $"{t.Source}: unknown"));
    }

    partial void OnEnglishChanged(string value) => RaiseVisibility();
    partial void OnMandarinChanged(string value) => RaiseVisibility();
    partial void OnPinyinTextChanged(string value) => OnPropertyChanged(nameof(ShowPinyinLine));

    private void OnDisplayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DisplayState.PinyinFormat)) RefreshPinyin();
        RaiseVisibility();
    }

    private void RaiseVisibility()
    {
        OnPropertyChanged(nameof(HasEnglish));
        OnPropertyChanged(nameof(ShowMandarinBlock));
        OnPropertyChanged(nameof(ShowPinyinLine));
        OnPropertyChanged(nameof(ShowEnglishTop));
        OnPropertyChanged(nameof(ShowEnglishBottom));
    }
}

/// <summary>Asks the running session to re-answer a question in another style.</summary>
public sealed record RegenerateRequest(string QuestionId, AnswerVariant Variant);

public enum AnswerStatus { Streaming, Completed, Cancelled, Failed }

/// <summary>A streamed coaching suggestion for one question.</summary>
public sealed partial class AnswerViewModel : ObservableObject
{
    private readonly DisplayState _display;
    private readonly IPinyinService _pinyin;

    [ObservableProperty] private AnswerStatus _status = AnswerStatus.Streaming;
    [ObservableProperty] private string _providerName = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _metricsText = "";
    [ObservableProperty] private string _englishParagraph = "";
    [ObservableProperty] private string? _variant;
    [ObservableProperty] private bool _canRegenerate;
    /// <summary>Live Coding: suggested code (display and copy only; never executed).</summary>
    [ObservableProperty] private string _code = "";
    /// <summary>Live Coding: protocol tag of <see cref="Code"/> (csharp, hlsl, cpp, python, gdscript).</summary>
    [ObservableProperty] private string _codeLanguage = "";
    [ObservableProperty] private bool _codeComplete;
    [ObservableProperty] private string _copyStatus = "";

    public AnswerViewModel(string id, DetectedQuestion question, DisplayState display, IPinyinService pinyin)
    {
        Id = id;
        Question = question;
        _display = display;
        _pinyin = pinyin;
    }

    public string Id { get; }
    /// <summary>A Live Coding suggestion: the "Say" steps plus a code section.</summary>
    public bool IsCoding { get; init; }
    public bool HasCode => Code.Length > 0;
    public string CodeLanguageName => Core.Coding.CodingStreamParser.DisplayName(CodeLanguage);
    public string CodeHeader => CodeComplete || !IsStreaming ? $"CODE · {CodeLanguageName}" : $"CODE · {CodeLanguageName} · writing…";

    partial void OnCodeChanged(string value) => OnPropertyChanged(nameof(HasCode));
    partial void OnCodeLanguageChanged(string value) { OnPropertyChanged(nameof(CodeLanguageName)); OnPropertyChanged(nameof(CodeHeader)); }
    partial void OnCodeCompleteChanged(bool value) => OnPropertyChanged(nameof(CodeHeader));

    public void ApplyCode(CodeUpdatedEvent e)
    {
        CodeLanguage = e.Language;
        Code = e.Code.TrimEnd('\n');
        CodeComplete = e.IsComplete;
    }

    [RelayCommand]
    private void CopyCode()
    {
        if (Code.Length == 0) return;
        try
        {
            System.Windows.Clipboard.SetText(Code);
            CopyStatus = "Copied";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another app holds the clipboard open; the user can simply press Copy again.
            CopyStatus = "Clipboard busy, try again";
        }
    }
    /// <summary>Answer language mode at generation time (decides whether a missing translation is a problem).</summary>
    public AnswerLanguageMode Language { get; init; } = AnswerLanguageMode.Both;
    public DetectedQuestion Question { get; }
    public DisplayState Display => _display;
    public ObservableCollection<AnswerPairViewModel> Sentences { get; } = [];
    public ObservableCollection<AnswerPairViewModel> Concepts { get; } = [];
    public ObservableCollection<AnswerPairViewModel> FollowUps { get; } = [];
    public ObservableCollection<AnswerPairViewModel> Clarifications { get; } = [];
    public ObservableCollection<string> RawLines { get; } = [];
    /// <summary>Knowledge chunks this answer was grounded in (source inspection panel).</summary>
    public ObservableCollection<Core.Knowledge.KnowledgeSource> Sources { get; } = [];
    [ObservableProperty] private string _knowledgeNote = "";
    public bool HasKnowledgeInfo => Sources.Count > 0 || KnowledgeNote.Length > 0;
    public string SourcesHeader => Sources.Count > 0 ? $"SOURCES ({Sources.Count}) · NOT PART OF THE SPOKEN ANSWER" : "SOURCES";

    public void SetKnowledge(Core.Knowledge.KnowledgeContext k)
    {
        Sources.Clear();
        foreach (var s in k.Sources) Sources.Add(s);
        var t = k.Timings;
        var parts = new List<string>();
        if (k.Limitation is { } l) parts.Add(l);
        parts.AddRange(k.Cautions);
        if (t.TotalMs > 0) parts.Add($"Retrieval {t.TotalMs:0} ms · ~{k.ContextTokens} tokens of reference material sent with the prompt.");
        KnowledgeNote = string.Join('\n', parts);
        OnPropertyChanged(nameof(HasKnowledgeInfo));
        OnPropertyChanged(nameof(SourcesHeader));
    }

    /// <summary>Answers from the offline mock provider are canned text, not AI output; the UI labels them.</summary>
    public bool IsMock => ProviderName.StartsWith("Mock", StringComparison.OrdinalIgnoreCase);
    public bool IsStreaming => Status == AnswerStatus.Streaming;
    public string StatusText => Status switch
    {
        AnswerStatus.Streaming => "Generating…",
        AnswerStatus.Completed => "Done",
        AnswerStatus.Cancelled => "Superseded",
        _ => "Failed",
    };

    partial void OnProviderNameChanged(string value) => OnPropertyChanged(nameof(IsMock));

    partial void OnStatusChanged(AnswerStatus value)
    {
        OnPropertyChanged(nameof(IsStreaming));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CodeHeader));
    }

    /// <summary>Called when a provider attempt (re)starts, e.g. after failover: clears partial output.</summary>
    public void Restart(string providerName)
    {
        ProviderName = providerName;
        Sentences.Clear();
        Concepts.Clear();
        FollowUps.Clear();
        Clarifications.Clear();
        RawLines.Clear();
        EnglishParagraph = "";
        Code = "";
        CodeComplete = false;
        Status = AnswerStatus.Streaming;
    }

    public void Apply(AnswerLineEvent line)
    {
        if (line.Kind == AnswerPartKind.Raw)
        {
            if (line.IsComplete) RawLines.Add(line.Text);
            return;
        }
        var target = line.Kind switch
        {
            AnswerPartKind.Concept => Concepts,
            AnswerPartKind.FollowUp => FollowUps,
            AnswerPartKind.Clarification => Clarifications,
            _ => Sentences,
        };
        var pair = target.FirstOrDefault(p => p.Index == line.Index);
        if (pair is null)
        {
            pair = new AnswerPairViewModel(_display, _pinyin, line.Kind, line.Index);
            var insertAt = target.TakeWhile(p => p.Index < line.Index).Count();
            target.Insert(insertAt, pair);
        }
        pair.Apply(line);
        if (line.Kind == AnswerPartKind.Answer && line.Lang == AnswerLang.English)
            EnglishParagraph = string.Join(" ", Sentences.Select(s => s.English).Where(s => s.Length > 0));
    }

    [RelayCommand]
    private void Shorter() => WeakReferenceMessenger.Default.Send(new RegenerateRequest(Question.Id, AnswerVariant.Shorter));

    [RelayCommand]
    private void MoreDetail() => WeakReferenceMessenger.Default.Send(new RegenerateRequest(Question.Id, AnswerVariant.MoreDetail));

    [RelayCommand]
    private void Alternative() => WeakReferenceMessenger.Default.Send(new RegenerateRequest(Question.Id, AnswerVariant.Alternative));

    [RelayCommand]
    private void Clarify() => WeakReferenceMessenger.Default.Send(new RegenerateRequest(Question.Id, AnswerVariant.Clarification));

    public void Finish(AnswerFinishedEvent finished)
    {
        Status = finished.Outcome switch
        {
            AnswerOutcome.Completed => AnswerStatus.Completed,
            AnswerOutcome.Cancelled => AnswerStatus.Cancelled,
            _ => AnswerStatus.Failed,
        };
        Error = finished.Error;
        foreach (var p in Sentences.Concat(Concepts).Concat(FollowUps).Concat(Clarifications))
        {
            p.IsStreaming = false;
            // Bilingual answer, but the model never sent this sentence's other half: say so instead of hiding it.
            p.MissingTranslation = finished.Outcome == AnswerOutcome.Completed && Language == AnswerLanguageMode.Both
                && string.IsNullOrEmpty(p.English) != string.IsNullOrEmpty(p.Mandarin);
        }
        var m = finished.Metrics;
        MetricsText = string.Join(" · ", new[]
        {
            finished.Usage is { } u && (u.InputTokens ?? u.OutputTokens) is not null ? $"{u.InputTokens ?? 0:N0} in / {u.OutputTokens ?? 0:N0} out tokens" : null,
            finished.Usage?.EstimatedCostUsd is { } cost ? $"≈${cost:0.####} (your prices)" : null,
            m.FirstTokenMs is { } ft ? $"first token {ft:F0} ms" : null,
            m.FirstUsefulSentenceMs is { } fu ? $"first sentence {fu:F0} ms" : null,
            m.CompleteMs is { } c ? $"complete {c:F0} ms" : null,
            m.PinyinTotalMs is { } py && py > 0 ? $"pinyin {py:F1} ms" : null,
        }.Where(s => s is not null));
    }
}

public sealed partial class TranscriptLineViewModel(string utteranceId, AudioChannel channel, TimeSpan start) : ObservableObject
{
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private bool _isFinal;
    [ObservableProperty] private DetectedLanguage _language;

    public string UtteranceId { get; } = utteranceId;
    public AudioChannel Channel { get; } = channel;
    public bool IsInterviewer => Channel == AudioChannel.Interviewer;
    public string Speaker => Channel == AudioChannel.Interviewer ? "Interviewer" : "You";
    public string Timestamp { get; } = $"{(int)start.TotalMinutes:00}:{start.Seconds:00}";
}
