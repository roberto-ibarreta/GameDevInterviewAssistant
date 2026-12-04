namespace InterviewAssistant.Core.Coding;

public enum PageAddOutcome { Added, ReplacedSameView, AddedDroppedOldest }

public sealed record PageAddResult(PageAddOutcome Outcome, int Index, CapturedPage? Dropped = null);

/// <summary>
/// The screenshots ("pages") captured during a Live Coding session, oldest first. A capture of the view that is
/// already in the set (same window, near-identical pixels) replaces that page instead of adding a duplicate; beyond
/// <see cref="MaxPages"/> the oldest page is dropped. After each capture, <see cref="SendDue"/> fires once the
/// auto-send delay has passed without another capture (so scrolling through a long file and capturing each screen
/// sends one request with every page). Thread-safe; events are raised outside the lock.
/// </summary>
public sealed class CodingPageSet : IDisposable
{
    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private readonly List<CapturedPage> _pages = [];
    private ITimer? _timer;
    private long _generation;
    private bool _dirty;

    public CodingPageSet(TimeProvider time, int maxPages = Settings.LiveCodingSettings.MaxPagesLimit)
    {
        _time = time;
        MaxPages = Math.Clamp(maxPages, 1, Settings.LiveCodingSettings.MaxPagesLimit);
    }

    public int MaxPages { get; set; }

    /// <summary>Raised (on a timer thread) when the auto-send delay has passed since the last capture.</summary>
    public event Action? SendDue;
    /// <summary>Raised after any change to the pages.</summary>
    public event Action? Changed;

    public IReadOnlyList<CapturedPage> Pages
    {
        get { lock (_gate) return [.. _pages]; }
    }

    public int Count
    {
        get { lock (_gate) return _pages.Count; }
    }

    /// <summary>True when pages changed since they were last taken with <see cref="TakeForSend"/>.</summary>
    public bool HasUnsentChanges
    {
        get { lock (_gate) return _dirty && _pages.Count > 0; }
    }

    /// <param name="autoSendDelay">Zero or negative = no auto-send (only an explicit send).</param>
    public PageAddResult Add(CapturedPage page, TimeSpan autoSendDelay)
    {
        PageAddResult result;
        lock (_gate)
        {
            var same = _pages.FindLastIndex(p => PageFingerprint.IsSameView(p, page));
            if (same >= 0)
            {
                _pages[same] = page;
                result = new PageAddResult(PageAddOutcome.ReplacedSameView, same);
            }
            else if (_pages.Count >= MaxPages)
            {
                var dropped = _pages[0];
                _pages.RemoveAt(0);
                _pages.Add(page);
                result = new PageAddResult(PageAddOutcome.AddedDroppedOldest, _pages.Count - 1, dropped);
            }
            else
            {
                _pages.Add(page);
                result = new PageAddResult(PageAddOutcome.Added, _pages.Count - 1);
            }
            _dirty = true;
            ScheduleLocked(autoSendDelay);
        }
        Changed?.Invoke();
        return result;
    }

    public bool RemoveAt(int index)
    {
        lock (_gate)
        {
            if (index < 0 || index >= _pages.Count) return false;
            _pages.RemoveAt(index);
            _dirty = true;
            if (_pages.Count == 0) CancelLocked();
        }
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _pages.Clear();
            _dirty = false;
            CancelLocked();
        }
        Changed?.Invoke();
    }

    /// <summary>Cancels a pending auto-send and returns the pages to send now.</summary>
    public IReadOnlyList<CapturedPage> TakeForSend()
    {
        lock (_gate)
        {
            CancelLocked();
            _dirty = false;
            return [.. _pages];
        }
    }

    private void ScheduleLocked(TimeSpan delay)
    {
        CancelLocked();
        if (delay <= TimeSpan.Zero) return;
        var generation = _generation;
        _timer = _time.CreateTimer(_ => OnTimer(generation), null, delay, Timeout.InfiniteTimeSpan);
    }

    private void CancelLocked()
    {
        _generation++;
        _timer?.Dispose();
        _timer = null;
    }

    private void OnTimer(long generation)
    {
        lock (_gate)
        {
            // A later capture, a send or a clear superseded this timer.
            if (generation != _generation || !_dirty || _pages.Count == 0) return;
            _timer?.Dispose();
            _timer = null;
        }
        SendDue?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate) CancelLocked();
    }
}
