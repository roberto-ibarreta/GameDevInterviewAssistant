using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.App.ViewModels;

public sealed partial class OnboardingStep(string key, string title, string description, Type? page, string pageLabel) : ObservableObject
{
    public string Key { get; } = key;
    public string Title { get; } = title;
    public string Description { get; } = description;
    public Type? Page { get; } = page;
    public string PageLabel { get; } = pageLabel;
    public bool HasPage => Page is not null;
    /// <summary>"", "done" or "skipped".</summary>
    [ObservableProperty] private string _state = "";
    public string StateLabel => State switch { "done" => "✓ done", "skipped" => "skipped — finish later", _ => "" };
    partial void OnStateChanged(string value) => OnPropertyChanged(nameof(StateLabel));
}

/// <summary>
/// First-launch setup. Every step can be skipped; nothing requires a paid provider (the offline mock
/// providers work out of the box). Simple choices are made inline; device, provider and profile steps
/// open the existing pages. The AI test sends a neutral sample question only — no candidate data.
/// </summary>
public sealed partial class OnboardingViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly GenerationRunner _runner;

    [ObservableProperty] private int _index;
    [ObservableProperty] private AnswerLanguageMode _answerLanguage;
    [ObservableProperty] private Option<PinyinFormat?> _pinyin;
    [ObservableProperty] private double _overlayOpacity;
    [ObservableProperty] private AppTheme _theme;
    [ObservableProperty] private string _testResult = "";
    [ObservableProperty] private bool _testing;

    public OnboardingViewModel(ISettingsService settings, GenerationRunner runner)
    {
        _settings = settings;
        _runner = runner;
        var s = settings.Current;
        PinyinOptions = [new(PinyinFormat.ToneMarks, "Tone marks (nǐ hǎo)"), new(PinyinFormat.ToneNumbers, "Tone numbers (ni3 hao3)"), new(PinyinFormat.NoTones, "No tones (ni hao)"), new(null, "Off")];
        _answerLanguage = s.Language.AnswerLanguage;
        _pinyin = s.Language.ShowPinyin ? PinyinOptions.First(p => p.Value == s.Language.PinyinFormat) : PinyinOptions[^1];
        _overlayOpacity = s.Overlay.Opacity;
        _theme = s.Appearance.Theme;
        Steps =
        [
            new("welcome", "Welcome", "GameDev Interview Assistant helps you prepare for Unity, Godot, C# and multiplayer interviews: mock interviews, bilingual (English / Mandarin with Pinyin) coaching, transcription and session review. It starts in demo mode with offline mock audio, transcription and AI, so you can try everything without accounts or keys. Every step below can be skipped and finished later from Dashboard → Setup.", null, ""),
            new("permissions", "Recording and assistance permissions", "Nothing is recorded now. Each session asks you to confirm recording consent, and live AI suggestions need a separate per-session authorization. Only use live assistance where it is allowed; transcription-only mode never calls an AI model. Raw audio is never stored.", null, ""),
            new("audio", "Microphone and system audio", "Choose the microphone (your voice) and the playback device (the interviewer) and test the levels.", typeof(AudioSettingsViewModel), "Open Audio settings"),
            new("transcription", "Transcription provider", "Keep the offline mock transcript for a demo, or configure OpenAI Realtime transcription with your own API key (stored encrypted with Windows DPAPI).", typeof(TranscriptionSettingsViewModel), "Open Transcription settings"),
            new("ai", "AI provider", "Keep the offline mock AI for a demo, or add Claude, OpenAI, DeepSeek, Ollama (local) or another OpenAI-compatible provider with your own key. Use the test below to check it.", typeof(AiProvidersViewModel), "Open AI Providers"),
            new("language", "Answer language and Pinyin", "Choose how suggestions are shown. You can change this at any time, even during a session.", null, ""),
            new("overlay", "Overlay and appearance", "The overlay shows suggestions on top of other windows. Set its opacity and the app theme here; more options are on the Overlay page.", typeof(OverlaySettingsViewModel), "Open Overlay settings"),
            new("prompt", "Prompt profile", "Pick one of the built-in coaching styles or write your own.", typeof(PromptEditorViewModel), "Open Prompt Editor"),
            new("candidate", "Candidate profile (optional)", "Import your resume and approve the extracted facts. Only approved facts are ever used as your experience.", typeof(CandidateProfileViewModel), "Open Candidate Profile"),
            new("job", "Job profile (optional)", "Paste a job description to tailor answers, mock interviews and preparation.", typeof(JobProfilesViewModel), "Open Job Profiles"),
            new("done", "Done", "You're set. Start with a mock interview, or open Interview Session when you have an authorized interview. You can reopen this setup from the Dashboard at any time.", null, ""),
        ];
        var skipped = s.Onboarding.SkippedSteps.ToHashSet();
        foreach (var st in Steps) if (skipped.Contains(st.Key)) st.State = "skipped";
    }

    public ObservableCollection<OnboardingStep> Steps { get; }
    public IReadOnlyList<Option<PinyinFormat?>> PinyinOptions { get; }
    public IReadOnlyList<AnswerLanguageMode> AnswerLanguages { get; } = Enum.GetValues<AnswerLanguageMode>();
    public IReadOnlyList<AppTheme> Themes { get; } = Enum.GetValues<AppTheme>();
    public OnboardingStep Current => Steps[Index];
    public bool IsFirst => Index == 0;
    public bool IsLast => Index == Steps.Count - 1;
    public bool ShowLanguage => Current.Key == "language";
    public bool ShowOverlay => Current.Key == "overlay";
    public bool ShowAiTest => Current.Key == "ai";
    public string Progress => $"Step {Index + 1} of {Steps.Count}";
    /// <summary>Raised when the wizard should close (finished or "later").</summary>
    public event EventHandler? CloseRequested;

    partial void OnIndexChanged(int value)
    {
        foreach (var n in new[] { nameof(Current), nameof(IsFirst), nameof(IsLast), nameof(ShowLanguage), nameof(ShowOverlay), nameof(ShowAiTest), nameof(Progress) })
            OnPropertyChanged(n);
        TestResult = "";
    }

    private async Task ApplyInlineAsync()
    {
        switch (Current.Key)
        {
            case "language":
                await _settings.UpdateAsync(x => x with { Language = x.Language with { AnswerLanguage = AnswerLanguage, ShowPinyin = Pinyin.Value is not null, PinyinFormat = Pinyin.Value ?? x.Language.PinyinFormat } });
                break;
            case "overlay":
                await _settings.UpdateAsync(x => x with { Overlay = x.Overlay with { Opacity = OverlayOpacity }, Appearance = x.Appearance with { Theme = Theme } });
                break;
        }
    }

    [RelayCommand]
    private async Task NextAsync()
    {
        await ApplyInlineAsync();
        if (Current.State != "skipped") Current.State = "done";
        if (IsLast) await FinishAsync(); else Index++;
    }

    [RelayCommand]
    private async Task SkipAsync()
    {
        Current.State = "skipped";
        await SaveProgressAsync(completed: false);
        if (IsLast) await FinishAsync(); else Index++;
    }

    [RelayCommand] private void Back() { if (!IsFirst) Index--; }

    [RelayCommand]
    private void OpenPage()
    {
        if (Current.Page is null) return;
        WeakReferenceMessenger.Default.Send(new NavigateMessage(Current.Page));
        Current.State = "done";
    }

    [RelayCommand]
    private async Task LaterAsync()
    {
        await SaveProgressAsync(completed: false);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task FinishAsync()
    {
        await SaveProgressAsync(completed: true);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private Task SaveProgressAsync(bool completed) => _settings.UpdateAsync(x => x with
    {
        Onboarding = new OnboardingSettings
        {
            Completed = completed || x.Onboarding.Completed,
            CompletedUtc = completed ? DateTimeOffset.UtcNow : x.Onboarding.CompletedUtc,
            SkippedSteps = Steps.Where(st => st.State == "skipped").Select(st => st.Key).ToList(),
        },
    });

    /// <summary>Sends one neutral sample question through the normal pipeline (no candidate or job data).</summary>
    [RelayCommand]
    private async Task TestAiAsync()
    {
        Testing = true;
        TestResult = "Testing…";
        try
        {
            var s = _settings.Current with { Candidate = new CandidateProfile() };
            var request = new GenerationRequest(LlmTask.AnswerGeneration, "Answer in one short English sentence.",
                [new LlmMessage(LlmRole.User, "In one sentence: what is a Unity coroutine?")], 80);
            var text = new System.Text.StringBuilder();
            var result = await _runner.RunAsync(s, request, p =>
            {
                if (p is GenerationTextDelta d) text.Append(d.Text);
                return ValueTask.CompletedTask;
            }, CancellationToken.None);
            TestResult = result.Outcome == GenerationOutcome.Completed
                ? $"Works: {result.Profile?.Name} ({result.Profile?.Model}) answered in {result.TotalMs:0} ms (first token {result.FirstTokenMs:0} ms, measured now)."
                : $"Not working yet: {result.Error}";
        }
        finally { Testing = false; }
    }
}
