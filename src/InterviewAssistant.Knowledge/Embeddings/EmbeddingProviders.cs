using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using InterviewAssistant.Core.Knowledge;

namespace InterviewAssistant.Knowledge.Embeddings;

public static class VectorMath
{
    public static float Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return na == 0 || nb == 0 ? 0 : (float)(dot / (Math.Sqrt(na) * Math.Sqrt(nb)));
    }

    public static float[] Normalize(float[] v)
    {
        double n = 0;
        foreach (var x in v) n += x * x;
        if (n == 0) return v;
        var inv = (float)(1 / Math.Sqrt(n));
        for (var i = 0; i < v.Length; i++) v[i] *= inv;
        return v;
    }
}

/// <summary>
/// Deterministic, fully local "embedding": feature hashing of the same search tokens the lexical index
/// uses (words, CJK bigrams, bilingual terminology tags). It is NOT a semantic model — it cannot match
/// paraphrases with no shared terms — but it is free, instant, offline and reproducible, so it is used
/// for tests and as a baseline in the retrieval evaluation.
/// </summary>
public sealed class HashingEmbeddingProvider(int dimensions = 384, TechnicalTerminology? terminology = null) : IEmbeddingProvider
{
    public string Key => $"hash-{dimensions}";
    public string DisplayName => "Local feature hashing (offline, lexical features)";
    public bool IsExternal => false;

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        var result = new List<float[]>(texts.Count);
        foreach (var t in texts)
        {
            ct.ThrowIfCancellationRequested();
            var v = new float[dimensions];
            foreach (var token in SearchText.Tokenize(t, terminology))
            {
                var h = Fnv1a(token);
                var weight = token.StartsWith("zt", StringComparison.Ordinal) ? 2f : 1f;
                v[(int)(h % (uint)dimensions)] += (h & 0x8000_0000) == 0 ? weight : -weight;
            }
            result.Add(VectorMath.Normalize(v));
        }
        return Task.FromResult<IReadOnlyList<float[]>>(result);
    }

    private static uint Fnv1a(string s)
    {
        var h = 2166136261u;
        foreach (var c in s)
        {
            h ^= c;
            h *= 16777619u;
        }
        return h;
    }
}

/// <summary>
/// Embeddings through an OpenAI-compatible <c>/embeddings</c> endpoint — e.g. a local Ollama server
/// (<c>http://localhost:11434/v1</c>, model <c>bge-m3</c> or <c>nomic-embed-text</c>) or a cloud provider.
/// A non-loopback endpoint is external: chunk text is sent to that provider, so it is only used after the
/// user explicitly enabled external embeddings (checked by the caller and disclosed in settings).
/// </summary>
public sealed class OpenAiCompatibleEmbeddingProvider : IEmbeddingProvider
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string _model;
    private readonly string? _apiKey;
    private readonly int _batchSize;

    public OpenAiCompatibleEmbeddingProvider(HttpClient http, string baseUrl, string model, string? apiKey, int batchSize = 32)
    {
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("An embedding model is required.");
        _http = http;
        _endpoint = new Uri(baseUrl.TrimEnd('/') + "/embeddings");
        if (_endpoint.Scheme != Uri.UriSchemeHttps && !_endpoint.IsLoopback)
            throw new ArgumentException("Embedding endpoints must use HTTPS unless they are on this computer.");
        _model = model.Trim();
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
        _batchSize = Math.Clamp(batchSize, 1, 256);
    }

    public string Key => $"oai:{_endpoint.Host}:{_endpoint.Port}:{_model}";
    public string DisplayName => $"{_model} @ {_endpoint.Host}" + (IsExternal ? " (external)" : " (local)");
    public bool IsExternal => !_endpoint.IsLoopback;

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        var all = new List<float[]>(texts.Count);
        for (var i = 0; i < texts.Count; i += _batchSize)
        {
            var batch = texts.Skip(i).Take(_batchSize).ToList();
            using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = JsonContent.Create(new EmbeddingRequest(_model, batch)),
            };
            if (_apiKey is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"Embedding request failed: HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}.", null, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<EmbeddingResponse>(ct).ConfigureAwait(false)
                       ?? throw new InvalidOperationException("Empty embedding response.");
            var data = body.Data.OrderBy(d => d.Index).ToList();
            if (data.Count != batch.Count) throw new InvalidOperationException($"The embedding provider returned {data.Count} vectors for {batch.Count} texts.");
            all.AddRange(data.Select(d => VectorMath.Normalize(d.Embedding)));
        }
        return all;
    }

    private sealed record EmbeddingRequest([property: JsonPropertyName("model")] string Model, [property: JsonPropertyName("input")] IReadOnlyList<string> Input);

    private sealed record EmbeddingResponse([property: JsonPropertyName("data")] List<EmbeddingData> Data);

    private sealed record EmbeddingData([property: JsonPropertyName("index")] int Index, [property: JsonPropertyName("embedding")] float[] Embedding);
}

/// <summary>Computes missing embeddings for the given collections in batches (background, cancellable).</summary>
public sealed class EmbeddingIndexer(IKnowledgeRepository repository)
{
    public async Task<int> EmbedPendingAsync(IEmbeddingProvider provider, IReadOnlyCollection<string> collectionIds, IProgress<int>? progress, CancellationToken ct, int batchSize = 32)
    {
        var done = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var ids = await repository.GetChunkIdsWithoutEmbeddingAsync(provider.Key, collectionIds, batchSize, ct).ConfigureAwait(false);
            if (ids.Count == 0) return done;
            var chunks = await repository.GetChunksByIdAsync(ids, ct).ConfigureAwait(false);
            var texts = chunks.Select(c => string.IsNullOrEmpty(c.Heading) ? c.Text : c.Heading + "\n" + c.Text).ToList();
            var vectors = await provider.EmbedAsync(texts, ct).ConfigureAwait(false);
            await repository.SaveEmbeddingsAsync(provider.Key, chunks.Select((c, i) => (c.Id, vectors[i])).ToList(), ct).ConfigureAwait(false);
            done += chunks.Count;
            progress?.Report(done);
            if (chunks.Count == 0) return done;
        }
    }
}
