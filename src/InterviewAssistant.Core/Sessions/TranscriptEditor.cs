using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Sessions;

/// <summary>
/// Pure transcript-correction operations. They return edit records; the original transcript segments are
/// never changed, so the provider's transcription can always be exported or restored.
/// Pinyin is not stored: it is recomputed from the corrected text whenever it is displayed or exported.
/// </summary>
public static class TranscriptEditor
{
    /// <summary>Merges the stored originals with their edits into the reviewed transcript.</summary>
    public static IReadOnlyList<TranscriptLine> Compose(string sessionId, IReadOnlyList<StoredTranscriptSegment> originals, IReadOnlyList<TranscriptEdit> edits)
    {
        var bySource = edits.Where(e => e.SourceSegmentId is not null).GroupBy(e => e.SourceSegmentId!.Value).ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.Revision).First());
        var lines = new List<TranscriptLine>();
        foreach (var s in originals)
        {
            var e = bySource.GetValueOrDefault(s.Id);
            lines.Add(new TranscriptLine
            {
                SourceSegmentId = s.Id, EditId = e?.Id, OriginalChannel = s.Channel, Channel = e?.Channel ?? s.Channel,
                OriginalText = s.Text, Text = e?.Text ?? s.Text, Start = e?.Start ?? s.Start, End = e?.End ?? s.End,
                Language = e?.Language ?? s.Language, Confidence = s.Confidence, Removed = e?.Removed ?? false, Note = e?.Note ?? "",
                Revision = e?.Revision ?? 0, EditedUtc = e?.EditedUtc, Origin = e?.Origin ?? "",
            });
        }
        foreach (var e in edits.Where(e => e.SourceSegmentId is null))
            lines.Add(new TranscriptLine
            {
                EditId = e.Id, Channel = e.Channel, OriginalChannel = e.Channel, Text = e.Text, Start = e.Start, End = e.End, Language = e.Language,
                Removed = e.Removed, Note = e.Note, Revision = e.Revision, EditedUtc = e.EditedUtc, Origin = e.Origin,
            });
        return lines.OrderBy(l => l.Start).ThenBy(l => l.SourceSegmentId ?? long.MaxValue).ToList();
    }

    private static TranscriptEdit Base(string sessionId, TranscriptLine line, DateTimeOffset now, string origin) => new()
    {
        SessionId = sessionId, SourceSegmentId = line.SourceSegmentId, Channel = line.Channel, Text = line.Text, Start = line.Start, End = line.End,
        Language = line.Language, Removed = line.Removed, Note = line.Note, Revision = line.Revision + 1, EditedUtc = now, Origin = origin,
        Id = line.EditId ?? 0,
    };

    /// <summary>Corrects text, speaker label and / or the personal note of a line.</summary>
    public static TranscriptEdit Edit(string sessionId, TranscriptLine line, string text, AudioChannel channel, string note, DateTimeOffset now)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) throw new ArgumentException("A transcript line cannot be empty; remove it instead.");
        return Base(sessionId, line, now, "edit") with { Text = t, Channel = channel, Note = (note ?? "").Trim(), Language = ScriptDetector.Detect(t) };
    }

    public static TranscriptEdit Remove(string sessionId, TranscriptLine line, bool removed, DateTimeOffset now) =>
        Base(sessionId, line, now, removed ? "remove" : "edit") with { Removed = removed };

    /// <summary>Merges <paramref name="second"/> into <paramref name="first"/> (same speaker; adjacent in time).</summary>
    public static (TranscriptEdit First, TranscriptEdit Second) Merge(string sessionId, TranscriptLine first, TranscriptLine second, DateTimeOffset now)
    {
        if (second.Start < first.Start) (first, second) = (second, first);
        if (first.Channel != second.Channel) throw new InvalidOperationException("Only lines of the same speaker can be merged; change the speaker label first.");
        var joined = Join(first.Text, second.Text);
        return (Base(sessionId, first, now, "merge") with { Text = joined, End = second.End > first.End ? second.End : first.End, Language = ScriptDetector.Detect(joined) },
                Base(sessionId, second, now, "merge") with { Removed = true, Note = Append(second.Note, "merged into the previous line") });
    }

    /// <summary>Splits a line at a character position; the new second line gets a proportional start time.</summary>
    public static (TranscriptEdit First, TranscriptEdit Second) Split(string sessionId, TranscriptLine line, int position, DateTimeOffset now)
    {
        var text = line.Text;
        if (position <= 0 || position >= text.Length) throw new ArgumentOutOfRangeException(nameof(position), "Choose a split point inside the text.");
        var left = text[..position].Trim();
        var right = text[position..].Trim();
        if (left.Length == 0 || right.Length == 0) throw new ArgumentOutOfRangeException(nameof(position), "Both parts must contain text.");
        var duration = line.End - line.Start;
        var mid = line.Start + TimeSpan.FromTicks((long)(duration.Ticks * ((double)position / text.Length)));
        var first = Base(sessionId, line, now, "split") with { Text = left, End = mid, Language = ScriptDetector.Detect(left) };
        var second = new TranscriptEdit
        {
            SessionId = sessionId, SourceSegmentId = null, Channel = line.Channel, Text = right, Start = mid, End = line.End, Language = ScriptDetector.Detect(right),
            Revision = 1, EditedUtc = now, Origin = "split",
        };
        return (first, second);
    }

    private static string Join(string a, string b)
    {
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        // No space between Chinese characters; one space otherwise.
        return ScriptDetector.IsHan(a[^1]) && ScriptDetector.IsHan(b[0]) ? a + b : a.TrimEnd() + " " + b.TrimStart();
    }

    private static string Append(string note, string extra) => string.IsNullOrWhiteSpace(note) ? extra : note + "; " + extra;
}
