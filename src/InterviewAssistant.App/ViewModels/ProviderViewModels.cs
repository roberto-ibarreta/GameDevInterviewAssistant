using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.Services;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Security;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

public sealed partial class AiProvidersViewModel : PageViewModel
{
    private readonly ISettingsService _settings;
    private readonly ISecretStore _secrets;
    private readonly ILlmProviderFactory _factory;
    private readonly IDialogService _dialogs;
    private readonly ILogger<AiProvidersViewModel> _log;
    private bool _loading;

    [ObservableProperty] private ProviderProfile? _selected;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private LlmProviderKind _kind;
    [ObservableProperty] private ProviderAuthMethod _authMethod;
    [ObservableProperty] private string _endpoint = "";
    [ObservableProperty] private string _model = "";
    [ObservableProperty] private double _temperature;
    [ObservableProperty] private double _maxOutputTokens;
    [ObservableProperty] private double _timeoutSeconds;
    [ObservableProperty] private bool _streaming;
    [ObservableProperty] private string? _fallbackProviderId;
    [ObservableProperty] private string _apiKeyInput = "";
    [ObservableProperty] private bool _hasStoredKey;
    [ObservableProperty] private string _validationMessage = "";
    [ObservableProperty] private string _healthText = "Not tested";
    [ObservableProperty] private bool? _healthy;
    [ObservableProperty] private string _activeProviderId = "";
    [ObservableProperty] private bool _sendTemperature = true;
    [ObservableProperty] private bool _acceptsImages;
    [ObservableProperty] private string _anthropicEffort = "low";
    [ObservableProperty] private string _inputPrice = "";
    [ObservableProperty] private string _outputPrice = "";
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private double _connectTimeoutSeconds = 10;
    [ObservableProperty] private string _modelsMessage = "";
    [ObservableProperty] private string _testGenerationText = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _statsText = "";
    [ObservableProperty] private string _stateText = "";

    private readonly GenerationRunner _runner;
    private readonly LiveSessionState _session;

    public AiProvidersViewModel(ISettingsService settings, ISecretStore secrets, ILlmProviderFactory factory, IDialogService dialogs,
        GenerationRunner runner, LiveSessionState session, ILogger<AiProvidersViewModel> log)
    {
        _runner = runner;
        _session = session;
        runner.Router.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(RefreshStats);
        _settings = settings;
        _secrets = secrets;
        _factory = factory;
        _dialogs = dialogs;
        _log = log;
        Reload(settings.Current.ActiveProviderId);
        BuildTaskRoutes();
    }

    public override string Title => "AI Providers";
    public override string Section => "Configure";
    public override string Subtitle => "Models that generate coaching answers. API keys are encrypted with Windows DPAPI.";
    public override SymbolRegular Icon => SymbolRegular.BrainCircuit24;
    public ObservableCollection<ProviderProfile> Profiles { get; } = [];
    public ObservableCollection<Option<string?>> FallbackOptions { get; } = [];

    public IReadOnlyList<Option<LlmProviderKind>> Kinds { get; } =
    [
        new(LlmProviderKind.Mock, "Mock (offline, deterministic)"),
        new(LlmProviderKind.Anthropic, "Anthropic (Claude API)"),
        new(LlmProviderKind.OpenAI, "OpenAI"),
        new(LlmProviderKind.DeepSeek, "DeepSeek"),
        new(LlmProviderKind.Ollama, "Ollama (local)"),
        new(LlmProviderKind.OpenAICompatible, "Custom OpenAI-compatible endpoint"),
    ];

    public IReadOnlyList<Option<ProviderAuthMethod>> AuthMethods { get; } =
    [
        new(ProviderAuthMethod.ApiKey, "API key (stored with Windows DPAPI)"),
        new(ProviderAuthMethod.None, "None (local server)"),
    ];

    public bool IsMock => Kind == LlmProviderKind.Mock;
    public bool IsAnthropic => Kind == LlmProviderKind.Anthropic;
    public bool UsesTemperature => Kind is not (LlmProviderKind.Mock or LlmProviderKind.Anthropic);
    public IReadOnlyList<string> Efforts { get; } = ["low", "medium", "high"];
    public bool IsActive => Selected is not null && Selected.Id == ActiveProviderId;
    public bool AdapterAvailable => _factory.IsSupported(Kind);
    public string AdapterNotice => Kind switch
    {
        LlmProviderKind.Mock => "Offline demo provider: canned answers, clearly labelled MOCK RESPONSE in the app.",
        LlmProviderKind.Anthropic => "Official Anthropic C# SDK. Current Claude models do not accept temperature and always reason; Effort trades depth for latency (low recommended for live coaching).",
        LlmProviderKind.Ollama => "Local Ollama server via its OpenAI-compatible /v1 endpoint. No API key needed for a local server.",
        LlmProviderKind.DeepSeek => "DeepSeek OpenAI-compatible API. Reasoning text from reasoning models is never displayed.",
        _ => "OpenAI Chat Completions format (streaming).",
    };
    public string KeyStatus => AuthMethod == ProviderAuthMethod.None ? "No key required" : HasStoredKey ? "Key stored (encrypted with Windows DPAPI). Enter a new key to replace it." : "No key stored";
    public string UsageText => "Cost is only estimated if you enter your own per-million-token prices (prices change; none are built in). Consumer subscriptions (Claude, ChatGPT, Cursor) are not API access; see docs/AI_PROVIDER_COMPATIBILITY.md.";
    /// <summary>Subscription-based integrations and why each is unavailable (see docs/AI_PROVIDER_COMPATIBILITY.md).</summary>
    public IReadOnlyList<Option<string>> SubscriptionStatuses { get; } =
    [
        new("Unavailable", "Claude subscription (Claude Code / Agent SDK login): Anthropic does not permit third-party apps to use claude.ai logins. Use an Anthropic API key."),
        new("Unavailable", "ChatGPT plan via Codex CLI: not documented as permitted for third-party apps, and it would run a coding agent with file access. Use an OpenAI API key."),
        new("Not supported", "Cursor subscription via Cursor CLI: Cursor's documentation could not be verified and the CLI is a coding agent with file and shell access."),
        new("API only", "DeepSeek: API key with prepaid balance; there is no subscription login."),
    ];
    public ObservableCollection<string> AvailableModels { get; } = [];
    public ObservableCollection<TaskRouteRow> TaskRoutes { get; } = [];

    /// <summary>Which provider receives questions, recent conversation, candidate profile and job description.</summary>
    public string DataRecipientText
    {
        get
        {
            var s = _settings.Current;
            var plan = _runner.Router.Plan(s, LlmTask.AnswerGeneration, out var reason);
            if (plan.Count == 0) return reason ?? "No AI provider will receive data.";
            static string Describe(ProviderProfile p) => p.Kind == LlmProviderKind.Mock ? $"{p.Name} (offline, nothing leaves this PC)"
                : $"{p.Name} ({p.Kind}, {p.Model}, {HostOf(p)})";
            var text = $"Session data (questions, recent conversation, candidate profile, job description) is sent to {Describe(plan[0])}";
            return plan.Count > 1 ? text + $"; if it fails before answering, to {string.Join(", then ", plan.Skip(1).Select(Describe))}." : text + ".";
        }
    }

    private static string HostOf(ProviderProfile p)
    {
        var endpoint = string.IsNullOrWhiteSpace(p.Endpoint) ? DefaultEndpoint(p.Kind) : p.Endpoint;
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var u) ? u.Host : "endpoint not set";
    }

    partial void OnKindChanged(LlmProviderKind value)
    {
        OnPropertyChanged(nameof(IsMock));
        OnPropertyChanged(nameof(IsAnthropic));
        OnPropertyChanged(nameof(UsesTemperature));
        OnPropertyChanged(nameof(AdapterAvailable));
        OnPropertyChanged(nameof(AdapterNotice));
        if (_loading) return;
        // Helpful defaults for a freshly chosen kind; the user can edit them. Model ids are left to the user.
        if (string.IsNullOrWhiteSpace(Endpoint) || Kinds.Any(k => DefaultEndpoint(k.Value) == Endpoint))
            Endpoint = DefaultEndpoint(value);
        AuthMethod = value is LlmProviderKind.Ollama or LlmProviderKind.Mock ? ProviderAuthMethod.None : ProviderAuthMethod.ApiKey;
        if (string.IsNullOrWhiteSpace(Model)) Model = DefaultModel(value);
        // Several OpenAI reasoning models reject temperature; enable it manually when your model supports it.
        SendTemperature = value != LlmProviderKind.OpenAI;
    }

    partial void OnAuthMethodChanged(ProviderAuthMethod value) => OnPropertyChanged(nameof(KeyStatus));
    partial void OnHasStoredKeyChanged(bool value) => OnPropertyChanged(nameof(KeyStatus));
    partial void OnActiveProviderIdChanged(string value) => OnPropertyChanged(nameof(IsActive));

    /// <summary>Defaults taken from current provider docs; OpenAI / Ollama / custom stay empty (pick from Test connection).</summary>
    private static string DefaultModel(LlmProviderKind kind) => kind switch
    {
        LlmProviderKind.Anthropic => "claude-opus-5-5",
        LlmProviderKind.DeepSeek => "deepseek-flash",
        _ => "",
    };

    private static string DefaultEndpoint(LlmProviderKind kind) => kind switch
    {
        LlmProviderKind.Anthropic => "https://api.anthropic.com",
        LlmProviderKind.OpenAI => "https://api.openai.com/v1",
        LlmProviderKind.DeepSeek => "https://api.deepseek.com",
        LlmProviderKind.Ollama => "http://localhost:11434",
        _ => "",
    };

    private void Reload(string? selectId)
    {
        _loading = true;
        var s = _settings.Current;
        ActiveProviderId = s.ActiveProviderId ?? "";
        Profiles.Clear();
        foreach (var p in s.Providers) Profiles.Add(p);
        _loading = false;
        Selected = Profiles.FirstOrDefault(p => p.Id == selectId) ?? Profiles.FirstOrDefault();
    }

    async partial void OnSelectedChanged(ProviderProfile? value)
    {
        OnPropertyChanged(nameof(IsActive));
        if (value is null) return;
        _loading = true;
        Name = value.Name;
        Kind = value.Kind;
        AuthMethod = value.AuthMethod;
        Endpoint = value.Endpoint;
        Model = value.Model;
        Temperature = value.Temperature;
        MaxOutputTokens = value.MaxOutputTokens;
        TimeoutSeconds = value.TimeoutSeconds;
        Streaming = value.Streaming;
        SendTemperature = value.SendTemperature;
        AcceptsImages = value.AcceptsImages;
        AnthropicEffort = value.AnthropicEffort;
        InputPrice = value.InputPricePerMTok?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        OutputPrice = value.OutputPricePerMTok?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        Enabled = value.Enabled;
        ConnectTimeoutSeconds = value.ConnectTimeoutSeconds;
        AvailableModels.Clear();
        ModelsMessage = "";
        TestGenerationText = "";
        ApiKeyInput = "";
        ValidationMessage = "";
        HealthText = "Not tested";
        Healthy = null;
        FallbackOptions.Clear();
        FallbackOptions.Add(new(null, "(none)"));
        foreach (var p in Profiles.Where(p => p.Id != value.Id)) FallbackOptions.Add(new(p.Id, p.Name));
        FallbackProviderId = value.FallbackProviderId;
        _loading = false;
        RefreshStats();
        HasStoredKey = await _secrets.ExistsAsync(ProviderProfile.ApiKeySecretName(value.Id));
    }

    private static bool TryParsePrice(string text, out decimal? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (decimal.TryParse(text.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0)
        {
            value = v;
            return true;
        }
        return false;
    }

    [RelayCommand]
    private void New()
    {
        var p = new ProviderProfile { Name = "New provider", Kind = LlmProviderKind.OpenAICompatible };
        Profiles.Add(p);
        Selected = p;
        ValidationMessage = "Fill in the details and press Save.";
    }

    [RelayCommand]
    private async Task DuplicateAsync()
    {
        if (Selected is null) return;
        var copy = Selected with { Id = Guid.NewGuid().ToString("N"), Name = Selected.Name + " (copy)" };
        await _settings.UpdateAsync(s => s with { Providers = [.. s.Providers, copy] });
        Reload(copy.Id);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Selected is null) return;
        if (string.IsNullOrWhiteSpace(Name))
        {
            ValidationMessage = "Name is required.";
            return;
        }
        if (Kind != LlmProviderKind.Mock)
        {
            var v = EndpointValidator.Validate(Endpoint);
            if (!v.IsValid)
            {
                ValidationMessage = v.Error!;
                return;
            }
            if (string.IsNullOrWhiteSpace(Model))
            {
                ValidationMessage = "Model identifier is required (copy it from the provider's documentation).";
                return;
            }
        }

        if (!TryParsePrice(InputPrice, out var inPrice) || !TryParsePrice(OutputPrice, out var outPrice))
        {
            ValidationMessage = "Prices must be empty or a non-negative number (USD per million tokens).";
            return;
        }

        var profile = Selected with
        {
            SendTemperature = SendTemperature,
            AcceptsImages = AcceptsImages,
            AnthropicEffort = AnthropicEffort,
            InputPricePerMTok = inPrice,
            OutputPricePerMTok = outPrice,
            Name = Name,
            Kind = Kind,
            AuthMethod = AuthMethod,
            Endpoint = Endpoint,
            Model = Model,
            Temperature = Temperature,
            MaxOutputTokens = (int)MaxOutputTokens,
            TimeoutSeconds = (int)TimeoutSeconds,
            Streaming = Streaming,
            FallbackProviderId = FallbackProviderId,
            Enabled = Enabled,
            ConnectTimeoutSeconds = (int)ConnectTimeoutSeconds,
        };
        if (!profile.Enabled && profile.Id == _settings.Current.ActiveProviderId)
        {
            ValidationMessage = "The active provider cannot be disabled. Make another provider active first.";
            return;
        }

        if (!string.IsNullOrWhiteSpace(ApiKeyInput))
        {
            await _secrets.SetAsync(ProviderProfile.ApiKeySecretName(profile.Id), ApiKeyInput.Trim());
            ApiKeyInput = "";
        }

        await _settings.UpdateAsync(s => s with
        {
            Providers = s.Providers.Any(p => p.Id == profile.Id)
                ? s.Providers.Select(p => p.Id == profile.Id ? profile : p).ToList()
                : [.. s.Providers, profile],
        });
        _log.LogInformation("Saved provider profile {Name} ({Kind})", profile.Name, profile.Kind);
        Reload(profile.Id);
        ValidationMessage = "Saved.";
        _runner.Router.Reset(profile.Id);
        BuildTaskRoutes();
        OnPropertyChanged(nameof(DataRecipientText));
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Selected is null) return;
        if (Selected.Id == ProviderProfile.MockProfileId)
        {
            ValidationMessage = "The built-in mock provider cannot be deleted.";
            return;
        }
        if (!_dialogs.Confirm("Delete provider", $"Delete provider profile '{Selected.Name}' and its stored API key?")) return;
        var id = Selected.Id;
        await _secrets.DeleteAsync(ProviderProfile.ApiKeySecretName(id));
        await _settings.UpdateAsync(s => s with
        {
            Providers = s.Providers.Where(p => p.Id != id)
                .Select(p => p.FallbackProviderId == id ? p with { FallbackProviderId = null } : p).ToList(),
            ActiveProviderId = s.ActiveProviderId == id ? ProviderProfile.MockProfileId : s.ActiveProviderId,
        });
        Reload(null);
    }

    [RelayCommand]
    private async Task SetActiveAsync()
    {
        if (Selected is null) return;
        var id = Selected.Id;
        if (!_settings.Current.Providers.Any(p => p.Id == id))
        {
            ValidationMessage = "Save the profile before making it active.";
            return;
        }
        if (!Selected.Enabled)
        {
            ValidationMessage = "Enable and save this profile before making it active.";
            return;
        }
        // Never silently redirect a running session's data to a different provider.
        if (_session.IsRunning && id != _settings.Current.ActiveProviderId &&
            !_dialogs.Confirm("Switch provider during a session",
                $"A session is running. From the next answer on, questions, recent conversation, your candidate profile and the job description will be sent to '{Selected.Name}' ({Selected.Kind}).\n\nSwitch now?"))
            return;
        await _settings.UpdateAsync(s => s with { ActiveProviderId = id });
        ActiveProviderId = id;
        OnPropertyChanged(nameof(DataRecipientText));
    }

    [RelayCommand]
    private async Task ClearKeyAsync()
    {
        if (Selected is null) return;
        await _secrets.DeleteAsync(ProviderProfile.ApiKeySecretName(Selected.Id));
        HasStoredKey = false;
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (Selected is null) return;
        if (!_factory.IsSupported(Kind))
        {
            Healthy = null;
            HealthText = "Not tested: this provider type is not available in this build.";
            return;
        }
        HealthText = "Testing…";
        try
        {
            var sw = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(5, TimeoutSeconds)));
            var health = await _factory.Create(Selected with { Kind = Kind, Endpoint = Endpoint, Model = Model }).TestConnectionAsync(cts.Token);
            Healthy = health.IsHealthy;
            HealthText = $"{(health.IsHealthy ? "Healthy" : "Unhealthy")}: {health.Message} ({sw.ElapsedMilliseconds} ms)";
        }
        catch (Exception ex)
        {
            Healthy = false;
            HealthText = $"Failed: {ex.Message}";
        }
    }

    /// <summary>Profile as currently edited in the form (unsaved changes included), for tests.</summary>
    private ProviderProfile EditedProfile() => (Selected ?? new ProviderProfile()) with
    {
        Name = Name, Kind = Kind, AuthMethod = AuthMethod, Endpoint = Endpoint, Model = Model,
        Temperature = Temperature, MaxOutputTokens = (int)MaxOutputTokens, TimeoutSeconds = (int)TimeoutSeconds,
        ConnectTimeoutSeconds = (int)ConnectTimeoutSeconds, Streaming = Streaming, SendTemperature = SendTemperature, AcceptsImages = AcceptsImages,
        AnthropicEffort = AnthropicEffort, Enabled = true,
    };

    [RelayCommand]
    private async Task RefreshModelsAsync()
    {
        if (Selected is null || !_factory.IsSupported(Kind)) return;
        Busy = true;
        ModelsMessage = "Loading models…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(10, ConnectTimeoutSeconds + 10)));
            var models = await _factory.Create(EditedProfile()).ListModelsAsync(cts.Token);
            AvailableModels.Clear();
            foreach (var m in models) AvailableModels.Add(m);
            ModelsMessage = models.Count == 0
                ? "This provider does not list models; type the identifier from its documentation."
                : $"{models.Count} models available to this key. Pick one from the list.";
        }
        catch (Exception ex)
        {
            ModelsMessage = ex is LlmProviderException p ? $"{p.Message} {LlmProviderException.Advice(p.Kind)}" : $"Could not list models: {ex.Message}";
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Explicit user action: sends one tiny prompt through the same pipeline live answers use.</summary>
    [RelayCommand]
    private async Task TestGenerationAsync()
    {
        if (Selected is null) return;
        Busy = true;
        TestGenerationText = "Generating…";
        try
        {
            var profile = EditedProfile();
            var text = new System.Text.StringBuilder();
            var request = new GenerationRequest(LlmTask.AnswerGeneration,
                "You are a connectivity test for an interview-coaching app. Reply with one short sentence.",
                [new LlmMessage(LlmRole.User, "Say: The connection works.")], MaxOutputTokens: 60)
            {
                Attempts = [profile],
            };
            var result = await _runner.RunAsync(_settings.Current, request, p =>
            {
                if (p is GenerationTextDelta d) text.Append(d.Text);
                return ValueTask.CompletedTask;
            }, CancellationToken.None);
            var reply = text.ToString().Trim();
            if (reply.Length > 160) reply = reply[..160] + "…";
            TestGenerationText = result.Outcome == GenerationOutcome.Completed
                ? $"OK: \"{reply}\" · connect {result.ConnectMs:F0} ms · first token {result.FirstTokenMs:F0} ms · total {result.TotalMs:F0} ms"
                  + (result.Usage is { } u ? $" · {u.InputTokens} in / {u.OutputTokens} out tokens" : "") + " (measured)"
                : $"Failed: {result.Error} {(result.ErrorKind is { } k ? LlmProviderException.Advice(k) : "")}";
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand]
    private void ResetHealth()
    {
        if (Selected is null) return;
        _runner.Router.Reset(Selected.Id);
        RefreshStats();
    }

    private void RefreshStats()
    {
        OnPropertyChanged(nameof(DataRecipientText));
        if (Selected is null) return;
        StateText = _runner.Router.StateOf(Selected) switch
        {
            ProviderState.Disabled => "Disabled",
            ProviderState.CoolingDown => _runner.Router.IsCoolingDown(Selected.Id, out var until)
                ? $"Paused until {until.ToLocalTime():HH:mm:ss} (rate limited or repeated errors)" : "Ready",
            ProviderState.NeedsAttention => "Needs attention",
            _ => "Ready",
        };
        var s = _runner.Router.Get(Selected.Id);
        StatsText = s is null
            ? "No requests in this app session yet."
            : $"{s.Requests} requests · {s.Completed} completed · {s.Cancelled} cancelled · {s.Failed} failed · {s.FallbacksUsed} handed to fallback · {s.RateLimitEvents} rate-limited"
              + (s.LastFirstTokenMs is { } ft ? $"\nLast: connect {s.LastConnectMs:F0} ms · first token {ft:F0} ms · total {s.LastTotalMs:F0} ms" : "")
              + $"\nTokens: {s.InputTokens:N0} in / {s.OutputTokens:N0} out" + (s.EstimatedCostUsd is { } c ? $" · est. ${c:F4} (your prices)" : "")
              + (s.LastError is { } e && s.LastErrorKind is { } k ? $"\nLast error: {e}\n{LlmProviderException.Advice(k)}" : "");
    }

    private void BuildTaskRoutes()
    {
        TaskRoutes.Clear();
        var s = _settings.Current;
        var options = new List<Option<string?>> { new(null, "Active provider (default)") };
        options.AddRange(s.Providers.Where(p => p.Enabled).Select(p => new Option<string?>(p.Id, p.Name)));
        foreach (var (task, label) in new[]
                 {
                     (LlmTask.QuestionClassification, "Ambiguous-question classification (only when enabled on the Language & Dialogue page)"),
                     (LlmTask.MockInterview, "Mock interviewer: questions, coaching help and final report"),
                     (LlmTask.PracticeFeedback, "Mock interview answer evaluation"),
                     (LlmTask.InterviewPreparation, "Interview preparation report sections"),
                     (LlmTask.DocumentExtraction, "Optional AI extraction of resume facts and job requirements (off unless enabled in Knowledge settings)"),
                 })
        {
            TaskRoutes.Add(new TaskRouteRow(task, label, options, s.TaskRouting.For(task), async (t, id) =>
            {
                await _settings.UpdateAsync(x => x with { TaskRouting = x.TaskRouting.With(t, id) });
            }));
        }
    }
}

/// <summary>One optional task → provider route on the AI Providers page.</summary>
public sealed partial class TaskRouteRow : ObservableObject
{
    private readonly Func<LlmTask, string?, Task> _save;

    public TaskRouteRow(LlmTask task, string label, IReadOnlyList<Option<string?>> options, string? selected, Func<LlmTask, string?, Task> save)
    {
        Task = task;
        Label = label;
        Options = options;
        _profileId = selected;
        _save = save;
    }

    public LlmTask Task { get; }
    public string Label { get; }
    public IReadOnlyList<Option<string?>> Options { get; }

    [ObservableProperty] private string? _profileId;

    partial void OnProfileIdChanged(string? value) => _ = _save(Task, value);
}
