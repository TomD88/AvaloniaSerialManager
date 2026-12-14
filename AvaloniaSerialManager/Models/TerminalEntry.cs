namespace AvaloniaSerialManager.Models;

public enum TerminalDirection
{
    Rx,
    Tx,
    System
}

/// <summary>
/// One line (or one hex dump chunk) shown in the terminal and written to the log.
/// The display text is prepared when the entry is created so that changing the
/// terminal view mode does not rewrite already received data.
/// </summary>
public sealed record TerminalEntry(
    DateTimeOffset Timestamp,
    TerminalDirection Direction,
    string Text,
    bool IsHex = false)
{
    public string TimeText { get; init; } = string.Empty;

    public bool IsRx => Direction == TerminalDirection.Rx;
    public bool IsTx => Direction == TerminalDirection.Tx;
    public bool IsSystem => Direction == TerminalDirection.System;

    public string DirectionText => Direction switch
    {
        TerminalDirection.Rx => "RX",
        TerminalDirection.Tx => "TX",
        _ => "--"
    };

    public string DisplayText => string.IsNullOrEmpty(Text) ? " " : Text;

    public string ToLogLine()
        => $"{Timestamp:yyyy-MM-ddTHH:mm:ss.fffzzz} [{DirectionText}]{(IsHex ? " [HEX]" : string.Empty)} {Text}";
}

/// <summary>
/// Display names for the items of the send line-ending selector.
/// </summary>
public sealed record LineEndingOption(string Name, string Value)
{
    public override string ToString() => Name;
}
