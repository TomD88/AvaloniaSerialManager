namespace AvaloniaSerialManager.Models;

/// <summary>
/// A serial port detected on the machine.
/// </summary>
public sealed record SerialPortInfo(string PortName, string DisplayName, bool IsUsb)
{
    public override string ToString() => DisplayName;
}
