using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.Services;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Knowledge.Embeddings;
using InterviewAssistant.Knowledge.Ingestion;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

public sealed partial class CollectionRow(KnowledgeCollection collection, CollectionStats stats) : ObservableObject
{
    public KnowledgeCollection Collection { get; private set; } = collection;
    public CollectionStats Stats { get; private set; } = stats;
    [ObservableProperty] private bool _enabled = collection.Enabled;
    public string Name => Collection.Name;
    public string Kind => Collection.BuiltIn ? "Built-in" : "Custom";
    public string Summary => $"{Stats.Documents} docs · {Stats.Chunks} chunks" + (Stats.Failed > 0 ? $" · {Stats.Failed} failed" : "") + (Stats.Embedded > 0 ? $" · {Stats.Embedded} embedded" : "");
    public Func<CollectionRow, Task>? OnToggle { get; init; }

    partial void OnEnabledChanged(bool value)
    {
        Collection = Collection with { Enabled = value };
        _ = OnToggle?.Invoke(this);
    }
}

public sealed record ChunkRow(string Location, string Heading, int Tokens, string Text);

public sealed record SearchHitRow(string Citation, string Title, string Collection, string Location, string Score, string Reasons, string Text, string Trust, string Version);

public sealed partial class KnowledgeBaseViewModel : PageViewModel
{
    private readonly KnowledgeService _knowledge;
    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private CancellationTokenSource? _cts;

    [ObservableProperty] private CollectionRow? _selectedCollection;
    [ObservableProperty] private KnowledgeDocument? _selectedDocument;
    [ObservableProperty] private string _documentInfo = "";
    [ObservableProperty] private string _newCollectionName = "";
    [ObservableProperty] private string _collectionName = "";
    [ObservableProperty] private string _collectionDescription = "";
    [ObservableProperty] private string _collectionEngine = "";
    [ObservableProperty] private string _collectionFramework = "";
    [ObservableProperty] private TrustLevel _collectionTrust = TrustLevel.UserNotes;
    [ObservableProperty] private string _documentFilter = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _progress = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _totals = "";
    [ObservableProperty] private string _pasteTitle = "";
    [ObservableProperty] private string _pasteText = "";
    [ObservableProperty] private string _importVersion = "";
    [ObservableProperty] private string _importLicense = "";
    [ObservableProperty] private string _importSourceUrl = "";
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private RetrievalMode _searchMode = RetrievalMode.Lexical;
    [ObservableProperty] private string _searchSummary = "";
    [ObservableProperty] private string _searchEngine = "";

    public KnowledgeBaseViewModel(KnowledgeService knowledge, ISettingsService settings, IDialogService dialogs)
    {
        _knowledge = knowledge;
        _settings = settings;
        _dialogs = dialogs;
        _knowledge.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(async () => { if (!IsBusy) await RefreshAsync(); });
    }

    public override string Title => "Knowledge Base";
    public override string Section => "Configure";
    public override string Subtitle => "Local document collections used to ground answers, mock interviews and preparation.";
    public override SymbolRegular Icon => SymbolRegular.Library24;

    public ObservableCollection<CollectionRow> Collections { get; } = [];
    public ObservableCollection<KnowledgeDocument> Documents { get; } = [];
    public ObservableCollection<ChunkRow> Chunks { get; } = [];
    public ObservableCollection<SearchHitRow> SearchResults { get; } = [];
    private List<KnowledgeDocument> _allDocuments = [];
    public IReadOnlyList<TrustLevel> TrustLevels { get; } = [TrustLevel.AuthoritativeDocumentation, TrustLevel.UserNotes, TrustLevel.Unverified, TrustLevel.AiGenerated];
    public IReadOnlyList<RetrievalMode> Modes { get; } = Enum.GetValues<RetrievalMode>();
    public IReadOnlyList<string> EngineChoices { get; } = ["", "Unity", "Godot"];
    public string SupportedFormats => string.Join(" ", _knowledge.Parsers.SupportedExtensions.Order());
    public string EmbeddingStatus => _knowledge.EmbeddingStatus ?? "";
    public bool CanEditCollection => SelectedCollection is { Collection.BuiltIn: false };

    public override async Task OnNavigatedToAsync()
    {
        await RefreshAsync();
        OnPropertyChanged(nameof(EmbeddingStatus));
    }

    private async Task RefreshAsync()
    {
        var keep = SelectedCollection?.Collection.Id;
        Collections.Clear();
        foreach (var c in await _knowledge.Repository.ListCollectionsAsync())
            Collections.Add(new CollectionRow(c, await _knowledge.Repository.GetStatsAsync(c.Id)) { OnToggle = ToggleAsync });
        SelectedCollection = Collections.FirstOrDefault(c => c.Collection.Id == keep) ?? Collections.FirstOrDefault();
        var t = await _knowledge.Repository.GetTotalsAsync();
        Totals = $"{t.Documents} documents · {t.Chunks} chunks · {t.Bytes / 1024.0 / 1024.0:0.0} MB source · {t.Failed} failed · {t.Embeddings} embeddings";
    }

    private async Task ToggleAsync(CollectionRow row)
    {
        await _knowledge.Repository.UpsertCollectionAsync(row.Collection);
        _knowledge.NotifyChanged();
    }

    partial void OnSelectedCollectionChanged(CollectionRow? value)
    {
        OnPropertyChanged(nameof(CanEditCollection));
        if (value is not null)
        {
            CollectionName = value.Collection.Name;
            CollectionDescription = value.Collection.Description;
            CollectionEngine = value.Collection.Engine ?? "";
            CollectionFramework = value.Collection.Framework ?? "";
            CollectionTrust = value.Collection.DefaultTrust;
        }
        _ = LoadDocumentsAsync();
    }

    private async Task LoadDocumentsAsync()
    {
        Documents.Clear();
        Chunks.Clear();
        _allDocuments = SelectedCollection is null ? [] : (await _knowledge.Repository.ListDocumentsAsync(SelectedCollection.Collection.Id)).ToList();
        ApplyDocumentFilter();
    }

    partial void OnDocumentFilterChanged(string value) => ApplyDocumentFilter();

    private void ApplyDocumentFilter()
    {
        Documents.Clear();
        foreach (var d in _allDocuments.Where(d => DocumentFilter.Length == 0 || d.Title.Contains(DocumentFilter, StringComparison.OrdinalIgnoreCase) || d.SourcePath.Contains(DocumentFilter, StringComparison.OrdinalIgnoreCase)))
            Documents.Add(d);
    }

    partial void OnSelectedDocumentChanged(KnowledgeDocument? value) => _ = LoadChunksAsync(value);

    private async Task LoadChunksAsync(KnowledgeDocument? d)
    {
        Chunks.Clear();
        if (d is null) { DocumentInfo = ""; return; }
        DocumentInfo = string.Join("\n", new[]
        {
            $"Status: {d.Status}" + (d.ProfileId is not null ? " · belongs to a candidate profile" : ""),
            $"Source: {(d.SourcePath.StartsWith("pack:", StringComparison.Ordinal) ? "built-in pack" : d.SourcePath)}",
            d.SourceUrl is { } u ? $"Source URL (not followed automatically): {u}" : "",
            $"Type: {d.SourceType} · Language: {d.Language} · {d.FileSize / 1024.0:0.#} KB · {d.TextChars:N0} characters · {d.ChunkCount} chunks",
            $"Trust: {KnowledgeContextBuilder.TrustLabel(d.Trust)} · Owner: {d.Owner}",
            $"Engine: {d.Engine ?? "—"} · Framework: {d.Framework ?? "—"} · Version: {d.Version ?? "—"} · License: {d.License ?? "—"}",
            $"Imported: {d.ImportedUtc.ToLocalTime():yyyy-MM-dd HH:mm}" + (d.ModifiedUtc is { } m ? $" · File modified: {m.ToLocalTime():yyyy-MM-dd HH:mm}" : ""),
            $"SHA-256: {d.ContentHash}",
            string.IsNullOrWhiteSpace(d.Warnings) ? "" : "Warnings: " + d.Warnings.Replace("\n", " "),
        }.Where(l => l.Length > 0));
        foreach (var c in await _knowledge.Repository.GetChunksAsync(d.Id))
            Chunks.Add(new ChunkRow(c.Location, c.Heading, c.TokenEstimate, c.Text.Length > 1200 ? c.Text[..1200] + "…" : c.Text));
    }

    // ---- Collections ----

    [RelayCommand]
    private async Task NewCollectionAsync()
    {
        if (string.IsNullOrWhiteSpace(NewCollectionName)) { Message = "Enter a name for the new collection."; return; }
        var c = new KnowledgeCollection { Id = Guid.NewGuid().ToString("N"), Name = NewCollectionName.Trim(), Owner = KnowledgeOwner.StudyNotes, DefaultTrust = TrustLevel.UserNotes, CreatedUtc = DateTimeOffset.UtcNow };
        await _knowledge.Repository.UpsertCollectionAsync(c);
        NewCollectionName = "";
        await RefreshAsync();
        SelectedCollection = Collections.FirstOrDefault(r => r.Collection.Id == c.Id);
    }

    [RelayCommand]
    private async Task SaveCollectionAsync()
    {
        if (SelectedCollection is null || string.IsNullOrWhiteSpace(CollectionName)) return;
        var c = SelectedCollection.Collection;
        var updated = c with
        {
            Name = c.BuiltIn ? c.Name : CollectionName.Trim(),
            Description = CollectionDescription.Trim(),
            Engine = string.IsNullOrWhiteSpace(CollectionEngine) ? null : CollectionEngine,
            Framework = string.IsNullOrWhiteSpace(CollectionFramework) ? null : CollectionFramework.Trim(),
            DefaultTrust = CollectionTrust,
        };
        await _knowledge.Repository.UpsertCollectionAsync(updated);
        _knowledge.NotifyChanged();
        Message = "Collection saved. New imports use its engine, framework and trust settings.";
    }

    [RelayCommand]
    private async Task DeleteCollectionAsync()
    {
        if (SelectedCollection is null) return;
        if (SelectedCollection.Collection.BuiltIn) { _dialogs.Info("Delete collection", "Built-in collections cannot be deleted; disable them instead."); return; }
        if (!_dialogs.Confirm("Delete collection", $"Delete '{SelectedCollection.Name}' with all its documents, chunks and embeddings?")) return;
        await _knowledge.Repository.DeleteCollectionAsync(SelectedCollection.Collection.Id);
        _knowledge.NotifyChanged();
        await RefreshAsync();
    }

    // ---- Import ----

    private ImportOptions Options() => _knowledge.Options(o => o with
    {
        Version = string.IsNullOrWhiteSpace(ImportVersion) ? null : ImportVersion.Trim(),
        License = string.IsNullOrWhiteSpace(ImportLicense) ? null : ImportLicense.Trim(),
        SourceUrl = string.IsNullOrWhiteSpace(ImportSourceUrl) ? null : ImportSourceUrl.Trim(),
    });

    [RelayCommand]
    private async Task ImportFilesAsync()
    {
        if (SelectedCollection is null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Import documents (read-only)", Multiselect = true, Filter = _knowledge.Parsers.DialogFilter + "|All files|*.*" };
        if (dlg.ShowDialog() != true) return;
        var files = dlg.FileNames;
        await RunAsync("Importing…", async ct =>
        {
            var report = await _knowledge.CreateIndexer().ImportFilesAsync(SelectedCollection.Collection.Id, files, Options(), Reporter(), ct);
            ShowReport(report);
        });
    }

    [RelayCommand]
    private async Task ImportFolderAsync()
    {
        if (SelectedCollection is null) return;
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Import a folder (read-only; build, cache and secret files are skipped)" };
        if (dlg.ShowDialog() != true) return;
        var folder = dlg.FolderName;
        await RunAsync("Scanning folder…", async ct =>
        {
            var report = await _knowledge.CreateIndexer().ImportDirectoryAsync(SelectedCollection.Collection.Id, folder, Options(), Reporter(), ct);
            ShowReport(report);
        });
    }

    [RelayCommand]
    private async Task ImportPastedAsync()
    {
        if (SelectedCollection is null || string.IsNullOrWhiteSpace(PasteText)) return;
        var title = string.IsNullOrWhiteSpace(PasteTitle) ? $"Pasted notes {DateTime.Now:yyyy-MM-dd HH:mm}" : PasteTitle.Trim();
        await RunAsync("Indexing…", async ct =>
        {
            var r = await _knowledge.CreateIndexer().ImportTextAsync(SelectedCollection.Collection.Id, title, PasteText, Options(), "md", ct);
            Message = $"{r.Source}: {r.Outcome}. {r.Message}";
            PasteText = "";
            PasteTitle = "";
        });
    }

    private IProgress<ImportProgress> Reporter() => new Progress<ImportProgress>(p => Progress = p.Total == 0 ? "" : $"{p.Done}/{p.Total} · {p.CurrentItem}" + (p.Failed > 0 ? $" · {p.Failed} failed" : ""));

    private void ShowReport(ImportReport report)
    {
        var problems = report.Items.Where(i => i.Outcome is "failed" or "unsupported").Select(i => $"{i.Source}: {i.Message}")
            .Concat(report.Items.Where(i => i.Message.Contains("injection", StringComparison.OrdinalIgnoreCase) || i.Message.Contains("redacted", StringComparison.OrdinalIgnoreCase)).Select(i => $"{i.Source}: {i.Message}"))
            .Concat(report.Skipped).Take(12).ToList();
        Message = report.Summary + (problems.Count > 0 ? "\n" + string.Join("\n", problems) : "");
    }

    [RelayCommand]
    private async Task ReindexAsync()
    {
        if (SelectedCollection is null) return;
        await RunAsync("Re-indexing changed files…", async ct =>
            ShowReport(await _knowledge.CreateIndexer().ReindexCollectionAsync(SelectedCollection.Collection.Id, Options(), rechunk: false, Reporter(), ct)));
    }

    [RelayCommand]
    private async Task RebuildAsync()
    {
        if (SelectedCollection is null) return;
        await RunAsync("Rebuilding chunks…", async ct =>
            ShowReport(await _knowledge.CreateIndexer().ReindexCollectionAsync(SelectedCollection.Collection.Id, Options(), rechunk: true, Reporter(), ct)));
    }

    [RelayCommand]
    private async Task DeleteDocumentAsync()
    {
        if (SelectedDocument is null) return;
        if (!_dialogs.Confirm("Delete document", $"Delete '{SelectedDocument.Title}' with its chunks and embeddings?")) return;
        await _knowledge.Repository.DeleteDocumentAsync(SelectedDocument.Id);
        _knowledge.NotifyChanged();
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ComputeEmbeddingsAsync()
    {
        var provider = _knowledge.EmbeddingProvider;
        if (provider is null) { _dialogs.Info("Embeddings", _knowledge.EmbeddingStatus ?? "Configure an embedding provider in Knowledge & Retrieval settings."); return; }
        if (provider.IsExternal && !_dialogs.Confirm("Send text to embedding provider", $"The text of every chunk in the enabled collections will be sent to {provider.DisplayName}. Continue?")) return;
        var ids = (await _knowledge.Repository.ListCollectionsAsync()).Where(c => c.Enabled).Select(c => c.Id).ToList();
        await RunAsync("Computing embeddings…", async ct =>
        {
            var n = await new EmbeddingIndexer(_knowledge.Repository).EmbedPendingAsync(provider, ids, new Progress<int>(d => Progress = $"{d} chunks embedded"), ct);
            Message = $"{n} chunk(s) embedded with {provider.DisplayName}.";
        });
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    private async Task RunAsync(string label, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        Progress = label;
        Message = "";
        _cts = new CancellationTokenSource();
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            Message = "Cancelled. Documents finished before cancelling were kept.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or DocumentImportException or System.Net.Http.HttpRequestException)
        {
            Message = ex.Message;
        }
        finally
        {
            IsBusy = false;
            Progress = "";
            _cts.Dispose();
            _cts = null;
            _knowledge.NotifyChanged();
        }
    }

    // ---- Search tester ----

    [RelayCommand]
    private async Task SearchAsync()
    {
        SearchResults.Clear();
        if (string.IsNullOrWhiteSpace(Query)) return;
        var s = _settings.Current;
        var collections = await _knowledge.EnabledCollectionsAsync(null, default);
        var result = await _knowledge.Retriever.RetrieveAsync(new RetrievalQuery
        {
            Question = Query,
            CollectionIds = collections,
            Mode = SearchMode,
            MaxResults = s.Knowledge.MaxChunks,
            CandidateCount = s.Knowledge.CandidateCount,
            TokenBudget = s.Knowledge.TokenBudget,
            MinRelevance = s.Knowledge.MinRelevance,
            Engine = string.IsNullOrWhiteSpace(SearchEngine) ? null : SearchEngine,
            ActiveProfileId = s.ActiveCandidateProfileId,
        }, default);
        foreach (var c in result.Chunks)
            SearchResults.Add(new SearchHitRow(c.Citation, c.Document.Title + (c.Chunk.Heading.Length > 0 ? " › " + c.Chunk.Heading : ""), c.CollectionName, c.Chunk.Location,
                $"{c.Score:0.000}", string.Join(" · ", c.Reasons), c.Chunk.Text.Length > 600 ? c.Chunk.Text[..600] + "…" : c.Chunk.Text,
                KnowledgeContextBuilder.TrustLabel(c.Document.Trust), c.Document.Version ?? ""));
        var t = result.Timings;
        SearchSummary = $"{result.Chunks.Count} result(s) from {result.CandidatesConsidered} candidates · ~{result.ContextTokens} tokens · total {t.TotalMs:0.0} ms "
                        + $"(query {t.QueryMs:0.0}, lexical {t.LexicalMs:0.0}, embedding {t.EmbeddingMs:0.0}, semantic {t.SemanticMs:0.0}, ranking {t.RankingMs:0.0}, assembly {t.AssemblyMs:0.0} ms)"
                        + (result.Limitation is { } l ? $"\n{l}" : "") + $"\nSearch terms: {result.ExpandedQuery}";
    }
}

/// <summary>User terminology row (English / Mandarin / synonyms separated by "|").</summary>
public sealed partial class TermRow : ObservableObject
{
    [ObservableProperty] private string _english = "";
    [ObservableProperty] private string _mandarin = "";
    [ObservableProperty] private string _synonyms = "";
    [ObservableProperty] private string _domain = "";
}

public sealed partial class KnowledgeSettingsViewModel : PageViewModel
{
    private readonly ISettingsService _settings;
    private readonly KnowledgeService _knowledge;
    private readonly ISecretStore _secrets;
    private readonly IDialogService _dialogs;
    private bool _loading;

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _useInLiveAnswers;
    [ObservableProperty] private bool _useInMockInterviews;
    [ObservableProperty] private RetrievalMode _mode;
    [ObservableProperty] private double _maxChunks;
    [ObservableProperty] private double _candidateCount;
    [ObservableProperty] private double _tokenBudget;
    [ObservableProperty] private double _minRelevance;
    [ObservableProperty] private double _retrievalTimeoutMs;
    [ObservableProperty] private double _chunkTargetTokens;
    [ObservableProperty] private double _chunkMaxTokens;
    [ObservableProperty] private double _chunkOverlapTokens;
    [ObservableProperty] private double _maxFileMegabytes;
    [ObservableProperty] private double _maxPdfPages;
    [ObservableProperty] private double _maxFilesPerImport;
    [ObservableProperty] private string _ignorePatterns = "";
    [ObservableProperty] private EmbeddingProviderKind _embeddingProvider;
    [ObservableProperty] private string _embeddingBaseUrl = "";
    [ObservableProperty] private string _embeddingModel = "";
    [ObservableProperty] private bool _allowExternalEmbeddings;
    [ObservableProperty] private bool _allowLlmExtraction;
    [ObservableProperty] private bool _storeAnswerSources;
    [ObservableProperty] private bool _showSourcesPanel;
    [ObservableProperty] private string _embeddingApiKey = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _embeddingStatus = "";

    public KnowledgeSettingsViewModel(ISettingsService settings, KnowledgeService knowledge, ISecretStore secrets, IDialogService dialogs)
    {
        _settings = settings;
        _knowledge = knowledge;
        _secrets = secrets;
        _dialogs = dialogs;
        Load();
    }

    public override string Title => "Knowledge & Retrieval";
    public override string Section => "Configure";
    public override string Subtitle => "Retrieval, chunking, import limits, embeddings and bilingual terminology. Local by default.";
    public override SymbolRegular Icon => SymbolRegular.BookSearch24;

    public IReadOnlyList<RetrievalMode> Modes { get; } = Enum.GetValues<RetrievalMode>();
    public IReadOnlyList<EmbeddingProviderKind> EmbeddingProviders { get; } = Enum.GetValues<EmbeddingProviderKind>();
    public ObservableCollection<TermRow> Terms { get; } = [];
    public int BuiltInTermCount => TechnicalTerminology.BuiltIn.Count;

    public string Disclosure =>
        "Data handling: documents, chunks, embeddings and profiles are stored only in the local database. Retrieved snippets (at most the token budget) are sent to the AI provider with each answer, exactly like the rest of the prompt. " +
        "A local embedding endpoint (localhost) keeps text on this computer. A remote embedding endpoint receives the text of every chunk of the enabled collections and each question — only after you allow it below. " +
        "AI extraction sends one resume or job description (up to 12,000 characters) to the AI provider shown in the confirmation, only when you start it.";

    public override async Task OnNavigatedToAsync()
    {
        Load();
        Terms.Clear();
        foreach (var t in await _knowledge.Repository.GetUserTermsAsync())
            Terms.Add(new TermRow { English = t.English, Mandarin = t.Mandarin, Synonyms = string.Join(" | ", t.Synonyms), Domain = t.Domain });
        EmbeddingStatus = _knowledge.EmbeddingStatus ?? "";
        EmbeddingApiKey = await _secrets.ExistsAsync(KnowledgeService.EmbeddingSecretName) ? "••••••••" : "";
    }

    private void Load()
    {
        _loading = true;
        var k = _settings.Current.Knowledge;
        Enabled = k.Enabled; UseInLiveAnswers = k.UseInLiveAnswers; UseInMockInterviews = k.UseInMockInterviews; Mode = k.Mode; MaxChunks = k.MaxChunks;
        CandidateCount = k.CandidateCount; TokenBudget = k.TokenBudget; MinRelevance = k.MinRelevance; RetrievalTimeoutMs = k.RetrievalTimeoutMs;
        ChunkTargetTokens = k.ChunkTargetTokens; ChunkMaxTokens = k.ChunkMaxTokens; ChunkOverlapTokens = k.ChunkOverlapTokens; MaxFileMegabytes = k.MaxFileMegabytes;
        MaxPdfPages = k.MaxPdfPages; MaxFilesPerImport = k.MaxFilesPerImport; IgnorePatterns = string.Join(Environment.NewLine, k.IgnorePatterns);
        EmbeddingProvider = k.EmbeddingProvider; EmbeddingBaseUrl = k.EmbeddingBaseUrl; EmbeddingModel = k.EmbeddingModel; AllowExternalEmbeddings = k.AllowExternalEmbeddings;
        AllowLlmExtraction = k.AllowLlmExtraction; StoreAnswerSources = k.StoreAnswerSources; ShowSourcesPanel = k.ShowSourcesPanel;
        _loading = false;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_loading) return;
        var before = _settings.Current.Knowledge;
        if (AllowExternalEmbeddings && !before.AllowExternalEmbeddings &&
            !_dialogs.Confirm("Allow external embeddings", "A remote embedding endpoint will receive the text of every chunk in the enabled collections and each question. Allow this?"))
            AllowExternalEmbeddings = false;
        if (AllowLlmExtraction && !before.AllowLlmExtraction &&
            !_dialogs.Confirm("Allow AI extraction", "Resume and job-description text can then be sent to your AI provider when you start an extraction (you confirm each one). Allow this?"))
            AllowLlmExtraction = false;
        await _settings.UpdateAsync(s => s with
        {
            Knowledge = new KnowledgeSettings
            {
                Enabled = Enabled, UseInLiveAnswers = UseInLiveAnswers, UseInMockInterviews = UseInMockInterviews, Mode = Mode, MaxChunks = (int)MaxChunks,
                CandidateCount = (int)CandidateCount, TokenBudget = (int)TokenBudget, MinRelevance = MinRelevance, RetrievalTimeoutMs = (int)RetrievalTimeoutMs,
                ChunkTargetTokens = (int)ChunkTargetTokens, ChunkMaxTokens = (int)ChunkMaxTokens, ChunkOverlapTokens = (int)ChunkOverlapTokens, MaxFileMegabytes = (int)MaxFileMegabytes,
                MaxPdfPages = (int)MaxPdfPages, MaxFilesPerImport = (int)MaxFilesPerImport,
                IgnorePatterns = IgnorePatterns.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                EmbeddingProvider = EmbeddingProvider, EmbeddingBaseUrl = EmbeddingBaseUrl, EmbeddingModel = EmbeddingModel, AllowExternalEmbeddings = AllowExternalEmbeddings,
                AllowLlmExtraction = AllowLlmExtraction, StoreAnswerSources = StoreAnswerSources, ShowSourcesPanel = ShowSourcesPanel,
            }.Normalize(),
        });
        if (!string.IsNullOrWhiteSpace(EmbeddingApiKey) && !EmbeddingApiKey.StartsWith('•'))
        {
            await _secrets.SetAsync(KnowledgeService.EmbeddingSecretName, EmbeddingApiKey.Trim());
            EmbeddingApiKey = "••••••••";
        }
        await _knowledge.RefreshEmbeddingProviderAsync();
        EmbeddingStatus = _knowledge.EmbeddingStatus ?? "";
        Load();
        var k = _settings.Current.Knowledge;
        var chunkingChanged = k.ChunkTargetTokens != before.ChunkTargetTokens || k.ChunkMaxTokens != before.ChunkMaxTokens || k.ChunkOverlapTokens != before.ChunkOverlapTokens;
        Message = $"Saved at {DateTime.Now:HH:mm:ss}." + (chunkingChanged ? " Chunk sizes changed: use \"Rebuild\" on the Knowledge Base page to re-chunk existing documents." : "");
    }

    [RelayCommand]
    private async Task ClearEmbeddingKeyAsync()
    {
        await _secrets.DeleteAsync(KnowledgeService.EmbeddingSecretName);
        EmbeddingApiKey = "";
        Message = "Embedding API key removed.";
    }

    [RelayCommand]
    private async Task TestEmbeddingAsync()
    {
        await SaveAsync();
        var provider = _knowledge.EmbeddingProvider;
        if (provider is null) { Message = _knowledge.EmbeddingStatus ?? "No embedding provider."; return; }
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var v = await provider.EmbedAsync(["client-side prediction", "客户端预测"], CancellationToken.None);
            Message = $"{provider.DisplayName}: {v[0].Length} dimensions, {sw.ElapsedMilliseconds} ms for 2 texts (measured now). Cross-language similarity: {VectorMath.Cosine(v[0], v[1]):0.00}.";
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or InvalidOperationException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Message = $"Embedding test failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ClearEmbeddingsAsync()
    {
        if (!_dialogs.Confirm("Delete embeddings", "Delete every stored embedding vector? Documents and the full-text index are kept.")) return;
        await _knowledge.Repository.ClearEmbeddingsAsync();
        _knowledge.NotifyChanged();
        Message = "Embeddings deleted.";
    }

    [RelayCommand]
    private void AddTerm() => Terms.Add(new TermRow());

    [RelayCommand]
    private void RemoveTerm(TermRow row) => Terms.Remove(row);

    [RelayCommand]
    private async Task SaveTermsAsync()
    {
        var entries = Terms.Where(t => !string.IsNullOrWhiteSpace(t.English) && !string.IsNullOrWhiteSpace(t.Mandarin))
            .Select(t => new TermEntry(t.English.Trim(), t.Mandarin.Trim(), t.Synonyms.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), t.Domain.Trim(), BuiltIn: false))
            .ToList();
        await _knowledge.Repository.ReplaceUserTermsAsync(entries);
        await _knowledge.ReloadTerminologyAsync();
        Message = $"{entries.Count} custom term(s) saved. Rebuild collections on the Knowledge Base page so existing documents are indexed with them.";
    }
}
