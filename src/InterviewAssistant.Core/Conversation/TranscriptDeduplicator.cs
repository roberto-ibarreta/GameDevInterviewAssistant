using System.Text;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Conversation;

public enum DedupDecision
{
    Accept,
    DropUnchangedPartial,
    DropAfterFinal,
    DropDuplicateFinal,
    DropEmpty,
}

/// <summary>
/// Prevents duplicate transcript entries: repeated partials, partials arriving after the final,
/// finals re-sent after reconnection, and near-identical finals from overlapping segments.
/// Not thread-safe: use from the single ingest loop.
/// </summary>
public sealed class TranscriptDeduplicator(TimeSpan? window = null, int capacity = 256)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromSeconds(10);
    private readonly Dictionary<string, string> _lastPartial = [];
    private readonly HashSet<string> _finalized = [];
    private readonly Queue<string> _finalizedOrder = new();
    private readonly List<(AudioChannel Channel, string Normalized, TimeSpan End)> _recentFinals = [];

    public DedupDecision Evaluate(TranscriptUpdate update)
    {
        var key = $"{(int)update.Channel}:{update.UtteranceId}";
        if (_finalized.Contains(key)) return DedupDecision.DropAfterFinal;

        var normalized = Normalize(update.Text);
        if (normalized.Length == 0)
        {
            if (update.IsFinal) MarkFinalized(key);
            return DedupDecision.DropEmpty;
        }

        if (!update.IsFinal)
        {
            if (_lastPartial.TryGetValue(key, out var prev) && prev == update.Text) return DedupDecision.DropUnchangedPartial;
            _lastPartial[key] = update.Text;
            return DedupDecision.Accept;
        }

        _lastPartial.Remove(key);
        MarkFinalized(key);
        _recentFinals.RemoveAll(f => update.End - f.End > _window);
        foreach (var f in _recentFinals)
        {
            if (f.Channel != update.Channel) continue;
            if (f.Normalized == normalized || IsNearDuplicate(f.Normalized, normalized)) return DedupDecision.DropDuplicateFinal;
        }
        _recentFinals.Add((update.Channel, normalized, update.End));
        return DedupDecision.Accept;
    }

    private void MarkFinalized(string key)
    {
        if (!_finalized.Add(key)) return;
        _finalizedOrder.Enqueue(key);
        while (_finalizedOrder.Count > capacity) _finalized.Remove(_finalizedOrder.Dequeue());
    }

    private static bool IsNearDuplicate(string a, string b)
    {
        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        return shorter.Length >= 8 && longer.Contains(shorter, StringComparison.Ordinal) && shorter.Length >= longer.Length * 0.85;
    }

    /// <summary>Lower-case letters/digits/Han only, so punctuation and spacing differences do not matter.</summary>
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
