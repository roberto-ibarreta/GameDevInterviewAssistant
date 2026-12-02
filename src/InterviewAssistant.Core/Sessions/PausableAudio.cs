using System.Runtime.CompilerServices;
using InterviewAssistant.Core.Abstractions;

namespace InterviewAssistant.Core.Sessions;

/// <summary>Pause state shared by a session's audio streams.</summary>
public sealed class PauseGate
{
    private readonly object _gate = new();
    private CancellationTokenSource _pauseCts = new();
    private TaskCompletionSource _resumed = NewResumed(completed: true);

    public bool IsPaused { get; private set; }

    /// <summary>Cancelled when a pause begins; capture under this token stops immediately.</summary>
    public CancellationToken PausedToken
    {
        get { lock (_gate) return _pauseCts.Token; }
    }

    public void SetPaused(bool paused)
    {
        lock (_gate)
        {
            if (paused == IsPaused) return;
            IsPaused = paused;
            if (paused)
            {
                _resumed = NewResumed(completed: false);
                _pauseCts.Cancel();
            }
            else
            {
                _pauseCts.Dispose();
                _pauseCts = new CancellationTokenSource();
                _resumed.TrySetResult();
            }
        }
    }

    public Task WaitResumedAsync(CancellationToken ct)
    {
        Task t;
        lock (_gate) t = _resumed.Task;
        return t.WaitAsync(ct);
    }

    private static TaskCompletionSource NewResumed(bool completed)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (completed) tcs.SetResult();
        return tcs;
    }
}

/// <summary>
/// Presents one continuous audio sequence to a transcription provider while actually stopping the
/// capture device during pauses (privacy: nothing is recorded while paused) and restarting it on resume.
/// </summary>
public static class PausableAudio
{
    public static async IAsyncEnumerable<AudioChunk> ReadAsync(
        IAudioStreamSource source,
        AudioStreamRequest request,
        PauseGate gate,
        [EnumeratorCancellation] CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await gate.WaitResumedAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, gate.PausedToken);
            var enumerator = source.ReadAsync(request, linked.Token).GetAsyncEnumerator(linked.Token);
            try
            {
                while (true)
                {
                    bool hasNext;
                    try
                    {
                        hasNext = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break; // paused or session ended; outer loop decides
                    }
                    if (!hasNext) break;
                    yield return enumerator.Current;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }

            // Source ended on its own (not paused / cancelled): back off briefly before restarting.
            if (!ct.IsCancellationRequested && !gate.IsPaused)
            {
                try { await Task.Delay(500, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { yield break; }
            }
        }
    }
}
