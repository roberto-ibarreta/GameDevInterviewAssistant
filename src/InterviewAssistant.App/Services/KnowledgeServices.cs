using System.IO;
using System.Net.Http;
using System.Text.Json;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Profiles;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Knowledge.Embeddings;
using InterviewAssistant.Knowledge.Indexing;
using InterviewAssistant.Knowledge.Ingestion;
using InterviewAssistant.Knowledge.Packs;
using InterviewAssistant.Knowledge.Parsing;
using InterviewAssistant.Knowledge.Retrieval;
using InterviewAssistant.Storage;
using Microsoft.Extensions.Logging;

namespace InterviewAssistant.App.Services;

/// <summary>
/// App-level knowledge base: repository, indexer (built from the current chunking settings and user
/// terminology), retriever, embedding provider selection and the startup tasks (pack installation).
/// Local-first: an external embedding endpoint is only used when the user explicitly allowed it.
/// </summary>
public sealed class KnowledgeService
{
    public const string EmbeddingSecretName = "embedding-api-key";

    private readonly ISettingsService _settings;
    private readonly ISecretStore _secrets;
    private readonly ILogger<KnowledgeService> _log;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private TechnicalTerminology _terminology = TechnicalTerminology.Default;
    private IEmbeddingProvider? _embedding;
    private string? _embeddingKey;

    public KnowledgeService(SqliteKnowledgeRepository repository, ISettingsService settings, ISecretStore secrets, ILogger<KnowledgeService> log)
    {
        Repository = repository;
        _settings = settings;
        _secrets = secrets;
        _log = log;
        Retriever = new KnowledgeRetriever(repository, embeddingProvider: () => _embedding, terminology: () => _terminology);
        settings.Changed += (_, _) => _ = RefreshEmbeddingProviderAsync();
    }

    public SqliteKnowledgeRepository Repository { get; }
    public KnowledgeRetriever Retriever { get; }
    public TechnicalTerminology Terminology => _terminology;
    public DocumentParserRegistry Parsers { get; } = new();
    public IEmbeddingProvider? EmbeddingProvider => _embedding;
    public string? EmbeddingStatus { get; private set; }
    /// <summary>Raised after imports, deletions or collection changes (pages refresh their lists).</summary>
    public event EventHandler? Changed;

    public KnowledgeIndexer CreateIndexer() => new(Repository, Parsers, new StructureAwareChunker(_terminology));

    public ImportOptions Options(Func<ImportOptions, ImportOptions>? configure = null)
    {
        var k = _settings.Current.Knowledge;
        var o = new ImportOptions { Limits = k.ToLimits(), Chunking = k.ToChunking(), IgnorePatterns = k.IgnorePatterns.ToList() };
        return configure is null ? o : configure(o);
    }

    public void NotifyChanged()
    {
        Retriever.Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        try
        {
            _terminology = new TechnicalTerminology(await Repository.GetUserTermsAsync(ct));
            var report = await KnowledgePacks.InstallAsync(Repository, CreateIndexer(), Options(), ct);
            if (report.Imported > 0 || report.Failed > 0) _log.LogInformation("Knowledge packs: {Summary}", report.Summary);
            await RefreshEmbeddingProviderAsync();
            NotifyChanged();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Knowledge base initialization failed");
        }
    }

    public async Task ReloadTerminologyAsync(CancellationToken ct = default)
    {
        _terminology = new TechnicalTerminology(await Repository.GetUserTermsAsync(ct));
        NotifyChanged();
    }

    /// <summary>Builds the configured embedding provider. External endpoints require explicit permission.</summary>
    public async Task RefreshEmbeddingProviderAsync()
    {
        var k = _settings.Current.Knowledge;
        var key = $"{k.EmbeddingProvider}|{k.EmbeddingBaseUrl}|{k.EmbeddingModel}|{k.AllowExternalEmbeddings}";
        if (key == _embeddingKey) return;
        _embeddingKey = key;
        try
        {
            switch (k.EmbeddingProvider)
            {
                case EmbeddingProviderKind.LocalHashing:
                    _embedding = new HashingEmbeddingProvider(terminology: _terminology);
                    EmbeddingStatus = "Local feature hashing (offline). Not a semantic model.";
                    break;
                case EmbeddingProviderKind.OpenAiCompatible:
                    var apiKey = await _secrets.GetAsync(EmbeddingSecretName);
                    var provider = new OpenAiCompatibleEmbeddingProvider(_http, k.EmbeddingBaseUrl, k.EmbeddingModel, apiKey);
                    if (provider.IsExternal && !k.AllowExternalEmbeddings)
                    {
                        _embedding = null;
                        EmbeddingStatus = $"{provider.DisplayName} is not on this computer: allow external embeddings first. Lexical retrieval is used.";
                    }
                    else
                    {
                        _embedding = provider;
                        EmbeddingStatus = provider.IsExternal
                            ? $"{provider.DisplayName}: chunk text of enabled collections and each question are sent to this endpoint."
                            : $"{provider.DisplayName}: runs on this computer.";
                    }
                    break;
                default:
                    _embedding = null;
                    EmbeddingStatus = "No embeddings: lexical (full-text) retrieval only.";
                    break;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException)
        {
            _embedding = null;
            EmbeddingStatus = $"Embedding settings are invalid: {ex.Message}";
        }
        Retriever.Invalidate();
    }

    /// <summary>Enabled collection ids, narrowed to the active job's collections when it lists any.</summary>
    public async Task<IReadOnlyCollection<string>> EnabledCollectionsAsync(IReadOnlyCollection<string>? jobCollections, CancellationToken ct)
    {
        var enabled = (await Repository.ListCollectionsAsync(ct)).Where(c => c.Enabled).Select(c => c.Id).ToList();
        if (jobCollections is { Count: > 0 })
        {
            var narrowed = enabled.Where(jobCollections.Contains).ToList();
            // Candidate experience documents of the active profile stay searchable for every job.
            if (enabled.Contains("candidate-experience") && !narrowed.Contains("candidate-experience")) narrowed.Add("candidate-experience");
            return narrowed;
        }
        return enabled;
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// Knowledge context for live answers and practice: enriches each request with the active job's engine,
/// engine version, networking technology and associated collections, and the active candidate profile.
/// </summary>
public sealed class AppKnowledgeContextBuilder(KnowledgeService knowledge, ISettingsService settings, SqliteJobProfileRepository jobs) : IKnowledgeContextBuilder
{
    private JobProfile? _cachedJob;

    public async Task<KnowledgeContext> BuildAsync(KnowledgeRequest request, KnowledgeSettings ks, CancellationToken ct)
    {
        var s = settings.Current;
        var job = await ActiveJobAsync(s.ActiveJobProfileId, ct);
        var enriched = request with
        {
            Engine = request.Engine ?? NullIfEmpty(job?.Engine),
            EngineVersion = request.EngineVersion ?? NullIfEmpty(job?.EngineVersion),
            Framework = request.Framework ?? NullIfEmpty(job?.NetworkingTechnology),
            ActiveProfileId = request.ActiveProfileId ?? s.ActiveCandidateProfileId,
            CollectionIds = request.CollectionIds ?? await knowledge.EnabledCollectionsAsync(job?.CollectionIds, ct),
        };
        var builder = new KnowledgeContextBuilder(knowledge.Retriever, c => knowledge.EnabledCollectionsAsync(null, c));
        return await builder.BuildAsync(enriched, ks, ct);
    }

    private async Task<JobProfile?> ActiveJobAsync(string? id, CancellationToken ct)
    {
        if (id is null) return null;
        if (_cachedJob?.Id == id) return _cachedJob;
        _cachedJob = await jobs.GetAsync(id, ct);
        return _cachedJob;
    }

    public void InvalidateJob() => _cachedJob = null;

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// Candidate profiles at app level: one-time migration of the old single settings profile, the active
/// profile, and mirroring its approved facts into <see cref="AppSettings.Candidate"/> (what prompts use).
/// </summary>
public sealed class ProfileService(SqliteCandidateProfileRepository profiles, ISettingsService settings, TimeProvider time, ILogger<ProfileService> log)
{
    public SqliteCandidateProfileRepository Profiles => profiles;

    public event EventHandler? ActiveProfileChanged;

    public async Task InitializeAsync(CancellationToken ct)
    {
        try
        {
            var all = await profiles.ListAsync(ct);
            var s = settings.Current;
            if (all.Count == 0 && !CandidateProjection.IsEmpty(s.Candidate))
            {
                var (profile, facts) = CandidateProjection.FromSettings(s.Candidate, time.GetUtcNow());
                await profiles.UpsertAsync(profile, ct);
                await profiles.UpsertFactsAsync(facts, ct);
                await settings.UpdateAsync(x => x with { ActiveCandidateProfileId = profile.Id });
                log.LogInformation("Migrated the settings candidate profile into the profile database ({Facts} facts)", facts.Count);
                return;
            }
            if (s.ActiveCandidateProfileId is { } id && all.All(p => p.Id != id))
                await settings.UpdateAsync(x => x with { ActiveCandidateProfileId = all.FirstOrDefault()?.Id });
            else if (s.ActiveCandidateProfileId is null && all.Count > 0)
                await settings.UpdateAsync(x => x with { ActiveCandidateProfileId = all[0].Id });
            await MirrorActiveAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Candidate profile initialization failed");
        }
    }

    public async Task SetActiveAsync(string? profileId, CancellationToken ct = default)
    {
        await settings.UpdateAsync(x => x with { ActiveCandidateProfileId = profileId });
        await MirrorActiveAsync(ct);
        ActiveProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Writes the active profile's approved facts / verified projects into the prompt profile.</summary>
    public async Task MirrorActiveAsync(CancellationToken ct = default)
    {
        var id = settings.Current.ActiveCandidateProfileId;
        var prompt = new CandidateProfile();
        if (id is not null && await profiles.GetAsync(id, ct) is { } p)
            prompt = CandidateProjection.ToPromptProfile(p, await profiles.GetFactsAsync(id, ct), await profiles.GetProjectsAsync(id, ct));
        if (prompt != settings.Current.Candidate) await settings.UpdateAsync(x => x with { Candidate = prompt });
    }

    public async Task<CandidateProfile?> PromptProfileAsync(string? id, CancellationToken ct)
    {
        id ??= settings.Current.ActiveCandidateProfileId;
        if (id is null || await profiles.GetAsync(id, ct) is not { } p) return null;
        return CandidateProjection.ToPromptProfile(p, await profiles.GetFactsAsync(id, ct), await profiles.GetProjectsAsync(id, ct));
    }

    public static readonly JsonSerializerOptions ExportJson = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public async Task ExportAsync(string profileId, string path, CancellationToken ct = default)
    {
        var p = await profiles.GetAsync(profileId, ct) ?? throw new InvalidOperationException("Profile not found.");
        var export = new CandidateProjection.ExportedProfile(1, p, await profiles.GetFactsAsync(profileId, ct), await profiles.GetProjectsAsync(profileId, ct));
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(export, ExportJson), ct);
    }

    /// <summary>Imports an exported profile as a new profile (new ids; statuses kept as exported).</summary>
    public async Task<CandidateProfileRecord> ImportAsync(string path, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        if (info.Length > 5 * 1024 * 1024) throw new InvalidOperationException("The profile file is too large.");
        var data = JsonSerializer.Deserialize<CandidateProjection.ExportedProfile>(await File.ReadAllTextAsync(path, ct), ExportJson)
                   ?? throw new InvalidOperationException("The file is not an exported profile.");
        if (data.Format != 1 || data.Profile is null) throw new InvalidOperationException("Unsupported profile export format.");
        var now = time.GetUtcNow();
        var id = Guid.NewGuid().ToString("N");
        var profile = data.Profile with { Id = id, Name = data.Profile.Name + " (imported)", CreatedUtc = now, UpdatedUtc = now };
        await profiles.UpsertAsync(profile, ct);
        await profiles.UpsertFactsAsync((data.Facts ?? []).Select(f => f with { Id = Guid.NewGuid().ToString("N"), ProfileId = id }).ToList(), ct);
        foreach (var pr in data.Projects ?? []) await profiles.UpsertProjectAsync(pr with { Id = Guid.NewGuid().ToString("N"), ProfileId = id }, ct);
        return profile;
    }
}

public sealed class AppMockInterviewContext(ProfileService profiles, SqliteJobProfileRepository jobs) : IMockInterviewContext
{
    public Task<CandidateProfile?> GetCandidateAsync(string? profileId, CancellationToken ct) => profiles.PromptProfileAsync(profileId, ct);
    public Task<JobProfile?> GetJobAsync(string? jobId, CancellationToken ct) => jobId is null ? Task.FromResult<JobProfile?>(null) : jobs.GetAsync(jobId, ct);
}

/// <summary>
/// Voice answers for mock interviews through the existing transcription pipeline: a transcription-only
/// practice session (never calls an LLM) whose final candidate-channel results are collected while
/// recording. Requires recording consent and candidate-microphone transcription.
/// </summary>
public sealed class VoiceAnswerRecorder(InterviewSessionCoordinator coordinator, ISettingsService settings)
{
    private ActiveSession? _session;
    private Task? _pump;
    private readonly List<(string Text, double? Confidence)> _finals = [];
    public event Action<string>? PartialText;

    public bool IsRecording => _session is not null;

    public async Task StartAsync(bool consentConfirmed)
    {
        if (_session is not null) return;
        if (coordinator.IsRunning) throw new InvalidOperationException("A live interview session is running. Stop it before recording a voice answer.");
        if (!settings.Current.Transcription.TranscribeCandidate)
            throw new InvalidOperationException("Voice answers need candidate-microphone transcription. Turn on \"Transcribe candidate microphone\" in Transcription settings.");
        lock (_finals) _finals.Clear();
        _session = await coordinator.StartAsync(new SessionStartOptions("Mock interview voice answer", SessionKind.Practice, consentConfirmed, AiAssistanceAuthorized: false, TranscriptionOnly: true));
        var reader = _session.Events;
        _pump = Task.Run(async () =>
        {
            await foreach (var e in reader.ReadAllAsync())
            {
                if (e is not TranscriptEvent { Update.Channel: AudioChannel.Candidate } t) continue;
                if (t.Update.IsFinal) lock (_finals) _finals.Add((t.Update.Text, t.Update.Confidence));
                PartialText?.Invoke(Current(t.Update.IsFinal ? null : t.Update.Text));
            }
        });
    }

    private string Current(string? partial)
    {
        lock (_finals) return string.Join(" ", _finals.Select(f => f.Text).Append(partial ?? "")).Trim();
    }

    /// <summary>Stops recording and returns the transcript with its average confidence (null when unknown).</summary>
    public async Task<(string Text, double? Confidence)> StopAsync()
    {
        if (_session is null) return ("", null);
        await coordinator.StopAsync();
        if (_pump is not null) await _pump;
        _session = null;
        lock (_finals)
        {
            var confidences = _finals.Where(f => f.Confidence is not null).Select(f => f.Confidence!.Value).ToList();
            return (string.Join(" ", _finals.Select(f => f.Text)).Trim(), confidences.Count > 0 ? confidences.Average() : null);
        }
    }
}

/// <summary>Reads mock-interview questions aloud with the local Windows speech synthesizer (audio never leaves the PC).</summary>
public sealed class SpeechService : IDisposable
{
    private System.Speech.Synthesis.SpeechSynthesizer? _synth;

    public IReadOnlyList<string> InstalledVoices()
    {
        try
        {
            _synth ??= new System.Speech.Synthesis.SpeechSynthesizer();
            return _synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => $"{v.VoiceInfo.Name} ({v.VoiceInfo.Culture.Name})").ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Speaks the text with a voice for the culture ("en", "zh") when installed. Returns false when no such voice exists.</summary>
    public bool Speak(string text, string culture)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            _synth ??= new System.Speech.Synthesis.SpeechSynthesizer();
            _synth.SpeakAsyncCancelAll();
            var voice = _synth.GetInstalledVoices().FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.Name.StartsWith(culture, StringComparison.OrdinalIgnoreCase));
            if (voice is null) return false;
            _synth.SelectVoice(voice.VoiceInfo.Name);
            _synth.SpeakAsync(text);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Stop() => _synth?.SpeakAsyncCancelAll();

    public void Dispose() => _synth?.Dispose();
}

public interface IExportDialogService
{
    void Show(InterviewAssistant.App.ViewModels.ExportSource source);
}

/// <summary>Opens the Export dialog (modal, owned by the main window).</summary>
public sealed class ExportDialogService(InterviewAssistant.Export.ExportService export, IPinyinService pinyin, IDialogService dialogs, ISettingsService settings) : IExportDialogService
{
    public void Show(InterviewAssistant.App.ViewModels.ExportSource source)
    {
        var window = new InterviewAssistant.App.Views.Dialogs.ExportDialog
        {
            DataContext = new InterviewAssistant.App.ViewModels.ExportDialogViewModel(source, export, pinyin, dialogs, settings.Current),
            Owner = System.Windows.Application.Current?.MainWindow,
        };
        window.ShowDialog();
    }
}

/// <summary>Opens the first-launch setup wizard (non-modal, so the pages it links to stay usable).</summary>
public sealed class OnboardingService(ISettingsService settings, InterviewAssistant.Core.Providers.GenerationRunner runner)
{
    private InterviewAssistant.App.Views.Dialogs.OnboardingWindow? _window;

    public void Show()
    {
        if (_window is not null) { _window.Activate(); return; }
        var vm = new InterviewAssistant.App.ViewModels.OnboardingViewModel(settings, runner);
        _window = new InterviewAssistant.App.Views.Dialogs.OnboardingWindow { DataContext = vm, Owner = System.Windows.Application.Current?.MainWindow };
        vm.CloseRequested += (_, _) => _window?.Close();
        _window.Closed += (_, _) => _window = null;
        _window.Show();
    }
}
