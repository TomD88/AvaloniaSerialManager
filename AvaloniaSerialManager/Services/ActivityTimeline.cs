using AvaloniaSerialManager.Models;

namespace AvaloniaSerialManager.Services;

/// <summary>
/// Turns cumulative RX/TX byte counters into a bounded list of throughput
/// samples. Callers only pass totals; the timeline computes the deltas and
/// enforces a minimum interval so charts stay readable with fast polling.
/// </summary>
public sealed class ActivityTimeline
{
    private readonly List<ThroughputSample> _samples = [];
    private readonly int _capacity;
    private readonly TimeSpan _minimumInterval;

    private long _lastRx;
    private long _lastTx;
    private TimeSpan _lastOffset;
    private bool _hasBaseline;

    public ActivityTimeline(int capacity = 120, TimeSpan? minimumInterval = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);

        _capacity = capacity;
        _minimumInterval = minimumInterval ?? TimeSpan.Zero;
    }

    public IReadOnlyList<ThroughputSample> Samples => _samples;

    public void Reset(long rxTotal = 0, long txTotal = 0)
    {
        _samples.Clear();
        _lastRx = rxTotal;
        _lastTx = txTotal;
        _lastOffset = TimeSpan.Zero;
        _hasBaseline = true;
    }

    /// <summary>
    /// Records a sample if at least the configured minimum interval elapsed
    /// since the last one. Cumulative totals keep the rate correct even when
    /// intermediate samples are skipped.
    /// </summary>
    public void Add(TimeSpan offset, long rxTotal, long txTotal, bool force = false)
    {
        if (!_hasBaseline)
        {
            _hasBaseline = true;
            _lastRx = rxTotal;
            _lastTx = txTotal;
            _lastOffset = offset;
            Append(new ThroughputSample(offset, 0, 0));
            return;
        }

        var elapsed = offset - _lastOffset;
        if (elapsed <= TimeSpan.Zero)
            return;

        if (!force && elapsed < _minimumInterval)
            return;

        var seconds = elapsed.TotalSeconds;
        var rxRate = Math.Max(0, rxTotal - _lastRx) / seconds;
        var txRate = Math.Max(0, txTotal - _lastTx) / seconds;

        _lastRx = rxTotal;
        _lastTx = txTotal;
        _lastOffset = offset;

        Append(new ThroughputSample(offset, rxRate, txRate));
    }

    private void Append(ThroughputSample sample)
    {
        _samples.Add(sample);

        while (_samples.Count > _capacity)
            _samples.RemoveAt(0);
    }
}
