using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Prompting;

namespace InterviewAssistant.Knowledge.Indexing;

/// <summary>
/// Splits extracted documents into retrieval chunks of roughly <see cref="ChunkingOptions.TargetTokens"/>
/// estimated tokens, following document structure:
/// <list type="bullet">
/// <item>a chunk never spans two headings (the heading path is stored with the chunk);</item>
/// <item>code blocks are kept whole unless they exceed the hard maximum;</item>
/// <item>paragraphs are kept whole; over-long paragraphs are split on sentence boundaries;</item>
/// <item>consecutive chunks of one section overlap by about <see cref="ChunkingOptions.OverlapTokens"/> tokens;</item>
/// <item>tiny sections under the same heading path (e.g. PDF pages) are merged.</item>
/// </list>
/// The normalized search text includes the heading and document title so heading words are searchable.
/// </summary>
public sealed partial class StructureAwareChunker(TechnicalTerminology? terminology = null) : IDocumentChunker
{
    private readonly TechnicalTerminology _terminology = terminology ?? TechnicalTerminology.Default;

    [GeneratedRegex(@"(?<=[.!?。！？])\s+|(?<=[。！？])")]
    private static partial Regex SentenceBoundary();

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex BlankLine();

    public IReadOnlyList<KnowledgeChunk> Chunk(string documentId, ExtractedDocument document, ChunkingOptions options)
    {
        var target = Math.Max(50, options.TargetTokens);
        var max = Math.Max(target, options.MaxTokens);
        var overlap = Math.Clamp(options.OverlapTokens, 0, target / 2);

        var drafts = new List<(string Heading, string Text, string Location)>();
        string? curHeading = null;
        var cur = new StringBuilder();
        var curTokens = 0;
        string firstLoc = "", lastLoc = "";

        void Emit(bool keepOverlap)
        {
            var text = cur.ToString().Trim();
            if (text.Length > 0)
                drafts.Add((curHeading ?? "", text, firstLoc == lastLoc || lastLoc.Length == 0 ? firstLoc : RangeOf(firstLoc, lastLoc)));
            cur.Clear();
            curTokens = 0;
            firstLoc = lastLoc;
            if (keepOverlap && overlap > 0 && text.Length > 0)
            {
                var tail = OverlapTail(text, overlap);
                if (tail.Length > 0)
                {
                    cur.Append(tail).Append("\n\n");
                    curTokens = TokenEstimator.Estimate(tail);
                }
            }
        }

        foreach (var section in document.Sections)
        {
            if (string.IsNullOrWhiteSpace(section.Text)) continue;
            if (curHeading is not null && section.Heading != curHeading)
            {
                Emit(keepOverlap: false);
                firstLoc = "";
            }
            curHeading = section.Heading;
            if (firstLoc.Length == 0 || cur.Length == 0) firstLoc = section.Location;
            lastLoc = section.Location;

            foreach (var unit in Units(section, max))
            {
                var tokens = TokenEstimator.Estimate(unit);
                if (curTokens > 0 && curTokens + tokens > target && cur.Length > 0)
                {
                    Emit(keepOverlap: !section.IsCode);
                    if (cur.Length == 0) firstLoc = section.Location;
                }
                cur.Append(unit).Append("\n\n");
                curTokens += tokens;
                if (curTokens >= max) Emit(keepOverlap: !section.IsCode);
            }
        }
        Emit(keepOverlap: false);

        var chunks = new List<KnowledgeChunk>(drafts.Count);
        for (var i = 0; i < drafts.Count; i++)
        {
            var (heading, text, location) = drafts[i];
            chunks.Add(new KnowledgeChunk
            {
                DocumentId = documentId,
                Sequence = i,
                Heading = heading,
                Text = text,
                // Title words are searchable, but only the chunk's own heading and text contribute
                // terminology tags (a title mentioning "signals" must not tag every chunk as about signals).
                Normalized = string.Join(' ', SearchText.Tokenize(document.Title, includeTags: false).Concat(SearchText.Tokenize($"{heading}\n{text}", _terminology))),
                Location = location,
                TokenEstimate = TokenEstimator.Estimate(text),
                ContentHash = Hash(text),
            });
        }
        return chunks;
    }

    /// <summary>Paragraphs (or a whole code block) no larger than <paramref name="max"/> tokens.</summary>
    private static IEnumerable<string> Units(TextSection section, int max)
    {
        if (section.IsCode && TokenEstimator.Estimate(section.Text) <= max)
        {
            yield return section.Text.Trim();
            yield break;
        }
        foreach (var raw in BlankLine().Split(section.Text))
        {
            var para = raw.Trim();
            if (para.Length == 0) continue;
            if (TokenEstimator.Estimate(para) <= max)
            {
                yield return para;
                continue;
            }
            // Over-long paragraph (or code block): split on sentences, then on lines, then hard-cut.
            var pieces = section.IsCode ? para.Split('\n') : SentenceBoundary().Split(para);
            var sb = new StringBuilder();
            var sbTokens = 0;
            foreach (var piece in pieces)
            {
                var p = piece;
                while (TokenEstimator.Estimate(p) > max)
                {
                    var head = TokenEstimator.Truncate(p, max).TrimEnd('…');
                    if (head.Length == 0) break;
                    if (sb.Length > 0) { yield return sb.ToString().Trim(); sb.Clear(); sbTokens = 0; }
                    yield return head;
                    p = p[head.Length..];
                }
                var t = TokenEstimator.Estimate(p);
                if (sbTokens + t > max && sb.Length > 0)
                {
                    yield return sb.ToString().Trim();
                    sb.Clear();
                    sbTokens = 0;
                }
                sb.Append(p).Append(section.IsCode ? "\n" : " ");
                sbTokens += t;
            }
            if (sb.Length > 0) yield return sb.ToString().Trim();
        }
    }

    /// <summary>The last ~<paramref name="tokens"/> tokens of a chunk, starting on a sentence or line boundary when possible.</summary>
    internal static string OverlapTail(string text, int tokens)
    {
        var tail = TokenEstimator.Truncate(text, tokens, keepEnd: true).TrimStart('…');
        if (tail.Length >= text.Length) return "";
        var cut = tail.IndexOfAny(['.', '。', '!', '?', '！', '？', '\n']);
        if (cut >= 0 && cut < tail.Length - 20) tail = tail[(cut + 1)..];
        return tail.Trim();
    }

    private static string RangeOf(string first, string last)
    {
        // "p. 3" + "p. 5" → "p. 3–5"; "lines 1–9" + "lines 10–20" → "lines 1–20"
        var a = first.Split(' ', 2);
        var b = last.Split(' ', 2);
        if (a.Length == 2 && b.Length == 2 && a[0] == b[0])
        {
            var startNum = a[1].Split('–')[0];
            var endNum = b[1].Split('–')[^1];
            return $"{a[0]} {startNum}–{endNum}";
        }
        return $"{first} – {last}";
    }

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
