using System.IO.Ports;

namespace AvaloniaSerialManager.Models;

/// <summary>
/// Immutable description of the parameters used to open a serial port.
/// </summary>
public sealed class SerialPortSettings
{
    public string PortName { get; set; } = string.Empty;
    public int BaudRate { get; set; } = 115200;
    public int DataBits { get; set; } = 8;
    public StopBits StopBits { get; set; } = StopBits.One;
    public Parity Parity { get; set; } = Parity.None;
    public Handshake Handshake { get; set; } = Handshake.None;
    public bool DtrEnable { get; set; }
    public bool RtsEnable { get; set; }
    public int ReadTimeoutMs { get; set; } = 200;
    public int WriteTimeoutMs { get; set; } = 1000;

    public SerialPortSettings Clone() => (SerialPortSettings)MemberwiseClone();

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(PortName))
            throw new ArgumentException("Seleziona una porta seriale.", nameof(PortName));

        if (BaudRate is < 50 or > 4_000_000)
            throw new ArgumentOutOfRangeException(nameof(BaudRate), "Il baud rate deve essere compreso tra 50 e 4.000.000.");

        if (DataBits is < 5 or > 8)
            throw new ArgumentOutOfRangeException(nameof(DataBits), "I bit di dati devono essere compresi tra 5 e 8.");

        if (StopBits == StopBits.None)
            throw new ArgumentOutOfRangeException(nameof(StopBits), "Stop bits non valido.");

        if (ReadTimeoutMs < 1 || WriteTimeoutMs < 1)
            throw new ArgumentOutOfRangeException(nameof(ReadTimeoutMs), "I timeout devono essere positivi.");
    }

    public string Describe()
        => $"{PortName} · {BaudRate} baud · {DataBits}{ParityShortName(Parity)}{StopBitsShortName(StopBits)} · {Handshake}";

    private static string ParityShortName(Parity parity) => parity switch
    {
        Parity.None => "N",
        Parity.Odd => "O",
        Parity.Even => "E",
        Parity.Mark => "M",
        Parity.Space => "S",
        _ => "?"
    };

    private static string StopBitsShortName(StopBits stopBits) => stopBits switch
    {
        StopBits.One => "1",
        StopBits.OnePointFive => "1.5",
        StopBits.Two => "2",
        _ => "?"
    };
}
