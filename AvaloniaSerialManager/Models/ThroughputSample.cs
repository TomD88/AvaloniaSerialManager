namespace AvaloniaSerialManager.Models;

/// <summary>
/// One point of the transfer-activity timeline. Rates are bytes per second
/// measured over the interval that ends at <see cref="Offset"/>.
/// </summary>
public readonly record struct ThroughputSample(TimeSpan Offset, double RxBytesPerSecond, double TxBytesPerSecond)
{
    public double MaxRate => Math.Max(RxBytesPerSecond, TxBytesPerSecond);
}
