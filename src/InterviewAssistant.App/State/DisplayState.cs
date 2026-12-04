using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.App.State;

/// <summary>
/// UI-thread projection of the language and overlay display settings. Bound by the session page,
/// the overlay and every answer sentence so language changes apply instantly during a session.
/// </summary>
public sealed partial class DisplayState : ObservableObject
{
    [ObservableProperty] private bool _showEnglish = true;
    [ObservableProperty] private bool _showMandarin = true;
    [ObservableProperty] private bool _showPinyin = true;
    [ObservableProperty] private bool _mandarinFirst = true;
    [ObservableProperty] private bool _sentenceAlignment = true;
    [ObservableProperty] private PinyinFormat _pinyinFormat = PinyinFormat.ToneMarks;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CodeFontSize))]
    private double _englishFontSize = 16;
    [ObservableProperty] private double _mandarinFontSize = 18;
    [ObservableProperty] private double _pinyinFontSize = 13;
    [ObservableProperty] private Brush _pinyinBrush = Brushes.LightSkyBlue;
    [ObservableProperty] private double _captionFontSize = 14;
    [ObservableProperty] private bool _showConcepts = true;
    [ObservableProperty] private bool _showCandidateCaptions = true;
    [ObservableProperty] private bool _showSources = true;

    public DisplayState(ISettingsService settings)
    {
        Apply(settings.Current);
        settings.Changed += (_, e) =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess()) Apply(e.Current);
            else dispatcher.InvokeAsync(() => Apply(e.Current));
        };
    }

    private DisplayState(AppSettings snapshot) => Apply(snapshot);

    /// <summary>
    /// A detached copy that does not follow settings changes (Prompt Playground: try another language or
    /// Pinyin format without touching the real display settings).
    /// </summary>
    public static DisplayState Detached(AppSettings snapshot) => new(snapshot);

    /// <summary>Changes language / Pinyin presentation of a detached display.</summary>
    public void Configure(AnswerLanguageMode language, BilingualOrder order, PinyinFormat format, bool showPinyin)
    {
        ShowEnglish = language != AnswerLanguageMode.MandarinOnly;
        ShowMandarin = language != AnswerLanguageMode.EnglishOnly;
        MandarinFirst = order == BilingualOrder.MandarinFirst;
        PinyinFormat = format;
        ShowPinyin = showPinyin;
    }

    /// <summary>Live Coding code text: a little smaller than the answer text so typical lines fit the overlay.</summary>
    public double CodeFontSize => Math.Max(10, EnglishFontSize - 3.5);

    /// <summary>English shown before Mandarin.</summary>
    public bool EnglishFirst => !MandarinFirst;

    internal void Apply(AppSettings s)
    {
        var l = s.Language;
        ShowEnglish = l.AnswerLanguage != AnswerLanguageMode.MandarinOnly;
        ShowMandarin = l.AnswerLanguage != AnswerLanguageMode.EnglishOnly;
        ShowPinyin = l.ShowPinyin;
        MandarinFirst = l.DisplayOrder == BilingualOrder.MandarinFirst;
        SentenceAlignment = l.SentenceAlignment;
        PinyinFormat = l.PinyinFormat;
        EnglishFontSize = l.EnglishFontSize;
        MandarinFontSize = l.MandarinFontSize;
        PinyinFontSize = l.PinyinFontSize;
        PinyinBrush = ParseBrush(l.PinyinColor);
        CaptionFontSize = s.Overlay.CaptionFontSize;
        ShowConcepts = s.Overlay.ShowConcepts;
        ShowCandidateCaptions = s.Overlay.ShowCandidateCaptions;
        ShowSources = s.Knowledge.ShowSourcesPanel;
    }

    /// <summary>Sentence alignment off: Mandarin sentences (each with its Pinyin line) as one block, English as a paragraph.</summary>
    public bool ParagraphMode => !SentenceAlignment;
    public bool ParagraphEnglishTop => ParagraphMode && ShowEnglish && !MandarinFirst;
    public bool ParagraphEnglishBottom => ParagraphMode && ShowEnglish && (MandarinFirst || !ShowMandarin);

    partial void OnMandarinFirstChanged(bool value) => RaiseLayout();
    partial void OnSentenceAlignmentChanged(bool value) => RaiseLayout();
    partial void OnShowEnglishChanged(bool value) => RaiseLayout();
    partial void OnShowMandarinChanged(bool value) => RaiseLayout();

    private void RaiseLayout()
    {
        OnPropertyChanged(nameof(EnglishFirst));
        OnPropertyChanged(nameof(ParagraphMode));
        OnPropertyChanged(nameof(ParagraphEnglishTop));
        OnPropertyChanged(nameof(ParagraphEnglishBottom));
    }

    internal static Brush ParseBrush(string color)
    {
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
        catch (FormatException)
        {
            return Brushes.LightSkyBlue;
        }
    }
}
