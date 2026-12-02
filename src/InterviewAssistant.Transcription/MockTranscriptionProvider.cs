using System.Runtime.CompilerServices;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Transcription;

public sealed record ScriptedUtterance(AudioChannel Channel, string Text, TimeSpan GapBefore);

public sealed class MockTranscriptionOptions
{
    public IReadOnlyList<ScriptedUtterance> Script { get; init; } = DefaultScript;
    /// <summary>Delay between partial updates. Zero for tests.</summary>
    public TimeSpan PartialInterval { get; init; } = TimeSpan.FromMilliseconds(120);
    /// <summary>Multiplier applied to <see cref="ScriptedUtterance.GapBefore"/>. Zero for tests.</summary>
    public double GapScale { get; init; } = 1.0;
    /// <summary>Re-send every final once more (simulates reconnect replay) to exercise de-duplication.</summary>
    public bool EmitDuplicateFinals { get; init; }
    /// <summary>Throw after this many finals (simulates provider failure).</summary>
    public int? FailAfterFinals { get; init; }

    public static readonly IReadOnlyList<ScriptedUtterance> DefaultScript =
    [
        new(AudioChannel.Interviewer, "Thanks for joining. Let's start with multiplayer.", TimeSpan.FromSeconds(1.5)),
        new(AudioChannel.Interviewer, "How would you implement client-side prediction and server reconciliation for player movement?", TimeSpan.FromSeconds(1)),
        new(AudioChannel.Candidate, "Sure, let me think about that for a second.", TimeSpan.FromSeconds(9)),
        new(AudioChannel.Interviewer, "在 Godot 里面，signal 是怎么用的？", TimeSpan.FromSeconds(4)),
        new(AudioChannel.Candidate, "好的，我来讲一下。", TimeSpan.FromSeconds(8)),
        new(AudioChannel.Interviewer, "你会怎么减少 Unity 里的 garbage collection 卡顿？", TimeSpan.FromSeconds(4)),
        new(AudioChannel.Interviewer, "And when would you use a ScriptableObject instead of a MonoBehaviour?", TimeSpan.FromSeconds(12)),
    ];
}

/// <summary>
/// Deterministic scripted transcription. Ignores audio content (it drains and disposes chunks) and
/// emits growing partial results followed by a final result for each scripted utterance on the
/// requested channel, with timestamps relative to session start. Honours the language mode by
/// skipping utterances in an excluded language.
/// </summary>
public sealed class MockTranscriptionProvider(MockTranscriptionOptions? options = null) : ITranscriptionProvider
{
    private readonly MockTranscriptionOptions _options = options ?? new();

    public string Name => "Mock transcription";
    public bool SupportsPartialResults => true;
    public bool SupportsVocabularyHints => false;
    public int InputSampleRate => 16000;
    public bool SendsAudioExternally => false;

    public async IAsyncEnumerable<TranscriptUpdate> TranscribeAsync(
        AudioChannel channel,
        IAsyncEnumerable<AudioChunk> audio,
        TranscriptionOptions options,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var drain = DrainAsync(audio, drainCts.Token);
        try
        {
            var clock = TimeSpan.Zero;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var finals = 0;
            var n = 0;
            foreach (var u in _options.Script)
            {
                clock += u.GapBefore;
                n++;
                if (u.Channel != channel) continue;
                if (_options.GapScale > 0)
                {
                    // Absolute schedule shared by both channels so their relative timing is realistic.
                    var wait = clock * _options.GapScale - sw.Elapsed;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
                }

                var lang = ScriptDetector.Detect(u.Text);
                if (options.LanguageMode == TranscriptionLanguageMode.EnglishOnly && lang == DetectedLanguage.Mandarin) continue;
                if (options.LanguageMode == TranscriptionLanguageMode.MandarinOnly && lang == DetectedLanguage.English) continue;

                var id = $"mock-{channel}-{n}";
                var pieces = SplitForPartials(u.Text);
                var start = clock;
                var acc = "";
                for (var p = 0; p < pieces.Count - 1; p++)
                {
                    acc += pieces[p];
                    yield return new TranscriptUpdate(id, channel, acc.Trim(), false, start, start + TimeSpan.FromMilliseconds(300 * (p + 1)), lang, null, Name);
                    if (_options.PartialInterval > TimeSpan.Zero) await Task.Delay(_options.PartialInterval, ct).ConfigureAwait(false);
                }
                var end = start + TimeSpan.FromMilliseconds(300 * pieces.Count);
                var final = new TranscriptUpdate(id, channel, u.Text, true, start, end, lang, 0.95, Name);
                yield return final;
                if (_options.EmitDuplicateFinals) yield return final with { UtteranceId = id + "-replay" };

                finals++;
                if (_options.FailAfterFinals is { } limit && finals >= limit)
                    throw new IOException("Simulated transcription provider failure.");
            }
            // Script finished: stay idle until cancelled, as a live provider would.
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
        finally
        {
            await drainCts.CancelAsync().ConfigureAwait(false);
            try { await drain.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    private static async Task DrainAsync(IAsyncEnumerable<AudioChunk> audio, CancellationToken ct)
    {
        await foreach (var chunk in audio.WithCancellation(ct).ConfigureAwait(false)) chunk.Dispose();
    }

    /// <summary>Words for Latin text, 2-character groups for Han text.</summary>
    internal static IReadOnlyList<string> SplitForPartials(string text)
    {
        var pieces = new List<string>();
        var current = "";
        foreach (var c in text)
        {
            current += c;
            var boundary = ScriptDetector.IsHan(c) ? current.Count(ScriptDetector.IsHan) >= 2 : c == ' ';
            if (boundary)
            {
                pieces.Add(current);
                current = "";
            }
        }
        if (current.Length > 0) pieces.Add(current);
        return pieces;
    }
}

