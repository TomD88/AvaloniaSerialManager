using AvaloniaSerialManager.Services;

namespace AvaloniaSerialManager.Tests;

public class ActivityTimelineTests
{
    [Fact]
    public void ComputesRatesFromCumulativeCounters()
    {
        var timeline = new ActivityTimeline();
        timeline.Reset();

        timeline.Add(TimeSpan.FromSeconds(1), 1000, 100);
        timeline.Add(TimeSpan.FromSeconds(2), 1500, 300);

        Assert.Equal(2, timeline.Samples.Count);
        Assert.Equal(1000, timeline.Samples[0].RxBytesPerSecond);
        Assert.Equal(500, timeline.Samples[1].RxBytesPerSecond);
        Assert.Equal(200, timeline.Samples[1].TxBytesPerSecond);
    }

    [Fact]
    public void SkipsSamplesCloserThanMinimumInterval()
    {
        var timeline = new ActivityTimeline(minimumInterval: TimeSpan.FromSeconds(1));
        timeline.Reset();

        timeline.Add(TimeSpan.FromSeconds(1), 100, 0);   // baseline
        timeline.Add(TimeSpan.FromMilliseconds(1500), 900, 0); // too early, skipped
        timeline.Add(TimeSpan.FromSeconds(2), 1100, 0);

        Assert.Equal(2, timeline.Samples.Count);
        Assert.Equal(1000, timeline.Samples[1].RxBytesPerSecond);
    }

    [Fact]
    public void KeepsOnlyConfiguredCapacity()
    {
        var timeline = new ActivityTimeline(capacity: 3);
        timeline.Reset();

        for (var i = 1; i <= 6; i++)
            timeline.Add(TimeSpan.FromSeconds(i), i * 100, 0);

        Assert.Equal(3, timeline.Samples.Count);
        Assert.Equal(6, timeline.Samples[^1].Offset.TotalSeconds);
    }

    [Fact]
    public void IgnoresBackwardsTimeAndCounterResets()
    {
        var timeline = new ActivityTimeline();
        timeline.Reset();

        timeline.Add(TimeSpan.FromSeconds(5), 1000, 100);
        timeline.Add(TimeSpan.FromSeconds(4), 2000, 200);
        timeline.Add(TimeSpan.FromSeconds(6), 500, 50);

        Assert.Equal(2, timeline.Samples.Count);
        Assert.Equal(0, timeline.Samples[^1].RxBytesPerSecond);
        Assert.Equal(0, timeline.Samples[^1].TxBytesPerSecond);
    }

    [Fact]
    public void ForceRecordsFinalPartialInterval()
    {
        var timeline = new ActivityTimeline(minimumInterval: TimeSpan.FromSeconds(1));
        timeline.Reset();

        timeline.Add(TimeSpan.FromSeconds(1), 0, 0);
        timeline.Add(TimeSpan.FromMilliseconds(1200), 400, 0);
        timeline.Add(TimeSpan.FromMilliseconds(1200), 800, 0, force: true);

        Assert.Equal(2, timeline.Samples.Count);
        Assert.Equal(4000, timeline.Samples[^1].RxBytesPerSecond, 3);
    }

    [Fact]
    public void ResetClearsHistoryAndBaseline()
    {
        var timeline = new ActivityTimeline();
        timeline.Reset();
        timeline.Add(TimeSpan.FromSeconds(1), 1000, 100);

        timeline.Reset(rxTotal: 5000, txTotal: 500);
        timeline.Add(TimeSpan.FromSeconds(2), 6000, 700);

        Assert.Single(timeline.Samples);
        Assert.Equal(500, timeline.Samples[0].RxBytesPerSecond);
        Assert.Equal(100, timeline.Samples[0].TxBytesPerSecond);
    }
}
