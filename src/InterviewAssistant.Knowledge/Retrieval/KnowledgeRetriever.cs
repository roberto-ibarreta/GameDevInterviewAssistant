using System.Collections.Concurrent;
using System.Diagnostics;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Knowledge.Embeddings;

namespace InterviewAssistant.Knowledge.Retrieval;

/// <summary>
/// Re-scores lexical / semantic candidates with metadata:
/// <list type="bullet">
/// <item>engine / framework mismatch is penalized unless the question is a comparison
///       (a Unity Netcode question does not get Godot documentation);</item>
/// <item>matching engine / framework, bilingual terminology overlap and heading matches are boosted;</item>
/// <item>authoritative documentation outranks unverified imports; AI-generated text ranks last;</item>
/// <item>an engine-version mismatch is a mild penalty (and is flagged to the prompt as a caution).</item>
/// </list>
/// Every adjustment is recorded in <see cref="RetrievedChunk.Reasons"/> for the source inspection panel.
/// </summary>
public sealed class KnowledgeRanker : IKnowledgeRanker
{
    public IReadOnlyList<RetrievedChunk> Rank(RetrievalQuery query, IReadOnlyList<RetrievedChunk> candidates)
    {
        var mention = TechMentions.Detect(query.Question);
        var engine = mention.Engine ?? (mention.Engines.Count == 0 ? query.Engine : null);
        var frameworks = mention.Frameworks.Count > 0 ? mention.Frameworks : string.IsNullOrWhiteSpace(query.Framework) ? [] : [query.Framework!];
        var comparison = query.IsComparison || mention.IsComparison;
        var queryTags = SearchText.Tokenize(query.Question).Where(t => t.StartsWith("zt", StringComparison.Ordinal)).ToHashSet();
        var queryWords = SearchText.Tokenize(query.Question, includeTags: false).ToHashSet();

        var ranked = new List<RetrievedChunk>(candidates.Count);
        foreach (var c in candidates)
        {
            var reasons = c.Reasons.ToList();
            var score = c.Score;
            var doc = c.Document;

            if (!comparison && engine is not null && doc.Engine is { Length: > 0 } de)
            {
                if (!de.Equals(engine, StringComparison.OrdinalIgnoreCase)) { score *= 0.25; reasons.Add($"engine mismatch ({de} ≠ {engine}) ×0.25"); }
                else { score *= 1.15; reasons.Add($"engine match ({de}) ×1.15"); }
            }
            if (!comparison && frameworks.Count > 0 && doc.Framework is { Length: > 0 } df)
            {
                if (frameworks.Any(f => TechMentions.SameFamily(f, df))) { score *= 1.3; reasons.Add($"framework match ({df}) ×1.3"); }
                else { score *= 0.35; reasons.Add($"different framework ({df}) ×0.35"); }
            }
            else if (!comparison && frameworks.Count == 0 && !string.IsNullOrEmpty(doc.Framework))
            {
                // A generic question ("how does reconciliation work?") prefers engine-neutral explanations.
                score *= 0.8;
                reasons.Add($"framework-specific ({doc.Framework}) for a generic question ×0.8");
            }
            else if (comparison && (frameworks.Any(f => doc.Framework is { } df2 && TechMentions.SameFamily(f, df2)) || mention.Engines.Any(e => e.Equals(doc.Engine, StringComparison.OrdinalIgnoreCase))))
            {
                score *= 1.1;
                reasons.Add("compared technology ×1.1");
            }

            if (queryTags.Count > 0)
            {
                var chunkTokens = c.Chunk.Normalized.Split(' ');
                var shared = queryTags.Count(t => chunkTokens.Contains(t));
                if (shared > 0)
                {
                    var boost = 1 + Math.Min(0.3, 0.12 * shared);
                    score *= boost;
                    reasons.Add($"{shared} shared technical term(s) ×{boost:0.00}");
                }
            }
            if (c.Chunk.Heading.Length > 0 && queryWords.Count > 0)
            {
                var headingTokens = SearchText.Tokenize(c.Chunk.Heading, includeTags: false);
                if (headingTokens.Any(queryWords.Contains)) { score *= 1.1; reasons.Add("heading match ×1.1"); }
            }

            var trust = doc.Trust switch
            {
                TrustLevel.AuthoritativeDocumentation => 1.15,
                TrustLevel.UserNotes => 1.0,
                TrustLevel.Unverified => 0.8,
                TrustLevel.AiGenerated => 0.6,
                _ => 1.0,
            };
            if (trust != 1.0) { score *= trust; reasons.Add($"trust {doc.Trust} ×{trust:0.00}"); }

            if (!string.IsNullOrWhiteSpace(query.EngineVersion) && !string.IsNullOrWhiteSpace(doc.Version) && Major(query.EngineVersion) is { } qv && Major(doc.Version) is { } dv && qv != dv)
            {
                score *= 0.85;
                reasons.Add($"version {doc.Version} vs {query.EngineVersion} ×0.85");
            }
            ranked.Add(c with { Score = score, Reasons = reasons });
        }
        return ranked.OrderByDescending(r => r.Score).ToList();
    }

    private static string? Major(string version)
    {
        var digits = new string(version.SkipWhile(c => !char.IsDigit(c)).TakeWhile(c => char.IsDigit(c)).ToArray());
        return digits.Length > 0 ? digits : null;
    }
}

public sealed record RetrieverOptions
{
    /// <summary>Weight of the semantic score in hybrid mode (0–1).</summary>
    public double SemanticWeight { get; init; } = 0.45;
    /// <summary>Minimum cosine similarity for a semantic-only match to count as relevant.</summary>
    public double MinSemanticSimilarity { get; init; } = 0.35;
    /// <summary>At most this many chunks from one document in the final context.</summary>
    public int MaxChunksPerDocument { get; init; } = 2;
    /// <summary>Chunks scoring below this fraction of the best chunk are left out (keeps weak matches out of the prompt).</summary>
    public double RelativeCutoff { get; init; } = 0.4;
    /// <summary>Weight of a matched bilingual terminology tag relative to a matched word in the coverage score.</summary>
    public double TagWeight { get; init; } = 3;
    /// <summary>How long cached embedding vectors stay valid (they are also invalidated after imports).</summary>
    public TimeSpan EmbeddingCacheLifetime { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Local retrieval: FTS5 lexical search (bm25 + query-term coverage), optional semantic search over stored
/// embeddings (exact cosine scan — fine for the tens of thousands of chunks a personal knowledge base
/// holds), hybrid fusion, metadata ranking, de-duplication and token budgeting. Every stage is timed.
/// No LLM is called during retrieval; cross-language matching uses the terminology dictionary.
/// </summary>
public sealed class KnowledgeRetriever(
    IKnowledgeRepository repository,
    IKnowledgeRanker? ranker = null,
    Func<IEmbeddingProvider?>? embeddingProvider = null,
    Func<TechnicalTerminology>? terminology = null,
    RetrieverOptions? options = null) : IKnowledgeRetriever
{
    private readonly IKnowledgeRanker _ranker = ranker ?? new KnowledgeRanker();
    private readonly RetrieverOptions _options = options ?? new RetrieverOptions();
    private readonly ConcurrentDictionary<string, (DateTimeOffset Loaded, IReadOnlyList<(long ChunkId, float[] Vector)> Vectors)> _vectorCache = new();
    private readonly ConcurrentDictionary<string, float[]> _queryCache = new();
    private readonly ConcurrentDictionary<string, KnowledgeDocument> _documentCache = new();
    private readonly ConcurrentDictionary<string, string> _collectionNames = new();

    /// <summary>Drops cached vectors, documents and names (call after imports, deletions or settings changes).</summary>
    public void Invalidate()
    {
        _vectorCache.Clear();
        _documentCache.Clear();
        _collectionNames.Clear();
    }

    public async Task<RetrievalResult> RetrieveAsync(RetrievalQuery query, CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        var sw = Stopwatch.StartNew();
        if (query.CollectionIds.Count == 0) return RetrievalResult.Empty("No knowledge collections are enabled for this session.");
        var terms = terminology?.Invoke() ?? TechnicalTerminology.Default;

        // 1. Query processing: question tokens + bilingual terminology tags. Short follow-ups borrow
        //    technical terms from the recent conversation ("and how would you handle reconciliation?").
        var questionTokens = SearchText.Tokenize(query.Question, terms).ToList();
        var contentTokens = questionTokens.Distinct().ToList();
        if (contentTokens.Count(t => !t.StartsWith("zt", StringComparison.Ordinal)) < 3 && !string.IsNullOrWhiteSpace(query.ConversationContext))
            contentTokens.AddRange(terms.Find(query.ConversationContext).Select(t => t.Tag).Where(t => !contentTokens.Contains(t)).Take(4));
        var expanded = string.Join(' ', contentTokens);
        var fts = SearchText.ToFtsQuery(contentTokens);
        var queryMs = sw.Elapsed.TotalMilliseconds;
        if (fts.Length == 0) return RetrievalResult.Empty("The question has no searchable terms.", Timings(queryMs, 0, 0, 0, 0, 0, total));

        // 2. Lexical candidates.
        sw.Restart();
        var lexical = query.Mode == RetrievalMode.Semantic ? [] :
            await repository.SearchLexicalAsync(fts, query.CollectionIds, Math.Max(query.CandidateCount * 2, 20), ct).ConfigureAwait(false);
        var lexicalMs = sw.Elapsed.TotalMilliseconds;

        // 3. Semantic candidates (optional).
        double embeddingMs = 0, semanticMs = 0;
        var semantic = new Dictionary<long, double>();
        string? limitation = null;
        var provider = query.Mode == RetrievalMode.Lexical ? null : embeddingProvider?.Invoke();
        if (query.Mode != RetrievalMode.Lexical && provider is null) limitation = "Semantic retrieval is not configured; lexical results only.";
        if (provider is not null)
        {
            try
            {
                sw.Restart();
                var qv = await EmbedQueryAsync(provider, query.Question, ct).ConfigureAwait(false);
                embeddingMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                var vectors = await GetVectorsAsync(provider.Key, query.CollectionIds, ct).ConfigureAwait(false);
                foreach (var (id, score) in vectors.Select(v => (v.ChunkId, (double)VectorMath.Cosine(qv, v.Vector)))
                             .OrderByDescending(x => x.Item2).Take(Math.Max(query.CandidateCount * 2, 20)))
                    semantic[id] = score;
                semanticMs = sw.Elapsed.TotalMilliseconds;
                if (vectors.Count == 0) limitation = "No embeddings have been computed yet; lexical results only.";
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                limitation = "Semantic retrieval failed; lexical results only.";
            }
        }

        // 4. Fusion + relevance gate.
        sw.Restart();
        var maxBm25 = lexical.Count > 0 ? lexical.Max(h => h.Score) : 1;
        var lexById = lexical.ToDictionary(h => h.ChunkId, h => h.Score);
        var ids = lexById.Keys.Concat(semantic.Keys).Distinct().ToList();
        var chunks = await repository.GetChunksByIdAsync(ids, ct).ConfigureAwait(false);
        var queryTags = contentTokens.Where(t => t.StartsWith("zt", StringComparison.Ordinal)).ToHashSet();
        var queryWords = contentTokens.Where(t => !t.StartsWith("zt", StringComparison.Ordinal)).ToHashSet();
        var candidates = new List<RetrievedChunk>();
        foreach (var chunk in chunks)
        {
            var doc = await GetDocumentAsync(chunk.DocumentId, ct).ConfigureAwait(false);
            if (doc is null || doc.Status != DocumentStatus.Indexed) continue;
            if (doc.ProfileId is not null && doc.ProfileId != query.ActiveProfileId) continue;
            var chunkTokens = chunk.Normalized.Split(' ').ToHashSet();
            // Coverage of the question: bilingual terminology tags weigh more than single words, so a
            // Mandarin question about an English document is not diluted by unmatched Chinese bigrams.
            var matchedTags = queryTags.Count(chunkTokens.Contains);
            var matchedWords = queryWords.Count(chunkTokens.Contains);
            var denominator = queryWords.Count + _options.TagWeight * queryTags.Count;
            var coverage = denominator == 0 ? 0 : (matchedWords + _options.TagWeight * matchedTags) / denominator;
            // One incidental shared word ("world", "point") is not evidence of relevance.
            var significant = matchedTags > 0 || matchedWords >= 2 || (queryWords.Count <= 2 && matchedWords == 1);
            var hasLex = lexById.TryGetValue(chunk.Id, out var bm25);
            var lexScore = hasLex ? 0.5 * (bm25 / maxBm25) + 0.5 * coverage : 0;
            double? sem = semantic.TryGetValue(chunk.Id, out var s) ? s : null;
            var relevant = (hasLex && significant && coverage >= query.MinRelevance) || (sem ?? 0) >= _options.MinSemanticSimilarity;
            if (!relevant) continue;
            var score = query.Mode switch
            {
                RetrievalMode.Semantic => sem ?? 0,
                RetrievalMode.Hybrid when provider is not null => (1 - _options.SemanticWeight) * lexScore + _options.SemanticWeight * Math.Max(0, sem ?? 0),
                _ => lexScore,
            };
            var reasons = new List<string>();
            if (hasLex) reasons.Add($"lexical {lexScore:0.00} (coverage {coverage:P0})");
            if (sem is { } sv) reasons.Add($"semantic {sv:0.00}");
            candidates.Add(new RetrievedChunk(chunk, doc, await CollectionNameAsync(doc.CollectionId, ct).ConfigureAwait(false), score, lexScore, sem, reasons));
        }
        var ranked = _ranker.Rank(query, candidates.OrderByDescending(c => c.Score).Take(Math.Max(query.CandidateCount, 1)).ToList());
        var rankingMs = sw.Elapsed.TotalMilliseconds;

        // 5. De-duplicate and fit the token budget.
        sw.Restart();
        var selected = new List<RetrievedChunk>();
        var seenHashes = new HashSet<string>();
        var perDoc = new Dictionary<string, int>();
        var used = 0;
        var top = ranked.Count > 0 ? ranked[0].Score : 0;
        foreach (var c in ranked)
        {
            if (selected.Count >= query.MaxResults) break;
            if (c.Score <= 0.02 || c.Score < top * _options.RelativeCutoff) break;
            if (!seenHashes.Add(c.Chunk.ContentHash)) continue;
            if (perDoc.GetValueOrDefault(c.Document.Id) >= _options.MaxChunksPerDocument) continue;
            var remaining = query.TokenBudget - used;
            if (remaining < 60) break;
            var chunk = c.Chunk;
            if (chunk.TokenEstimate > remaining)
                chunk = chunk with { Text = TokenEstimator.Truncate(chunk.Text, remaining), TokenEstimate = remaining };
            used += chunk.TokenEstimate;
            perDoc[c.Document.Id] = perDoc.GetValueOrDefault(c.Document.Id) + 1;
            selected.Add(c with { Chunk = chunk, Citation = $"K{selected.Count + 1}" });
        }
        var assemblyMs = sw.Elapsed.TotalMilliseconds;
        if (selected.Count == 0) limitation ??= "No relevant documents were found in the enabled knowledge collections.";
        return new RetrievalResult(selected, Timings(queryMs, lexicalMs, embeddingMs, semanticMs, rankingMs, assemblyMs, total), candidates.Count, used, expanded, limitation);
    }

    private static RetrievalTimings Timings(double q, double l, double e, double s, double r, double a, Stopwatch total) =>
        new(q, l, e, s, r, a, total.Elapsed.TotalMilliseconds);

    private async Task<float[]> EmbedQueryAsync(IEmbeddingProvider provider, string question, CancellationToken ct)
    {
        var key = provider.Key + "\n" + question;
        if (_queryCache.TryGetValue(key, out var cached)) return cached;
        var v = (await provider.EmbedAsync([question], ct).ConfigureAwait(false))[0];
        if (_queryCache.Count > 256) _queryCache.Clear();
        _queryCache[key] = v;
        return v;
    }

    private async Task<IReadOnlyList<(long ChunkId, float[] Vector)>> GetVectorsAsync(string providerKey, IReadOnlyCollection<string> collections, CancellationToken ct)
    {
        var key = providerKey + "|" + string.Join(",", collections.Order(StringComparer.Ordinal));
        if (_vectorCache.TryGetValue(key, out var entry) && DateTimeOffset.UtcNow - entry.Loaded < _options.EmbeddingCacheLifetime) return entry.Vectors;
        var vectors = await repository.GetEmbeddingsAsync(providerKey, collections, ct).ConfigureAwait(false);
        _vectorCache[key] = (DateTimeOffset.UtcNow, vectors);
        return vectors;
    }

    private async Task<KnowledgeDocument?> GetDocumentAsync(string id, CancellationToken ct)
    {
        if (_documentCache.TryGetValue(id, out var d)) return d;
        d = await repository.GetDocumentAsync(id, ct).ConfigureAwait(false);
        if (d is not null) _documentCache[id] = d;
        return d;
    }

    private async Task<string> CollectionNameAsync(string id, CancellationToken ct)
    {
        if (_collectionNames.TryGetValue(id, out var n)) return n;
        foreach (var c in await repository.ListCollectionsAsync(ct).ConfigureAwait(false)) _collectionNames[c.Id] = c.Name;
        return _collectionNames.GetValueOrDefault(id, "");
    }
}
