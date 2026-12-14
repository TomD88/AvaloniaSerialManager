namespace AvaloniaSerialManager.Models;

/// <summary>
/// Result of analysing a block of raw serial bytes.
/// </summary>
public sealed record DataProfile
{
    public int TotalBytes { get; init; }
    public double PrintableRatio { get; init; }
    public double HighBitRatio { get; init; }
    public double NullRatio { get; init; }
    public int LineCount { get; init; }
    public int CrLfCount { get; init; }
    public int LoneCrCount { get; init; }
    public int LoneLfCount { get; init; }
    public int MaxLineLength { get; init; }
    public double AverageLineLength { get; init; }
    public bool IsValidUtf8 { get; init; }
    public string LineEnding { get; init; } = "Nessuno";
    public string DataKind { get; init; } = "Nessun dato";
    public string ProtocolHint { get; init; } = "Sconosciuto";
    public string SampleText { get; init; } = string.Empty;
    public string SampleHex { get; init; } = string.Empty;

    public string PrintablePercentText => $"{PrintableRatio * 100:0}%";
    public string AverageLineText => $"{AverageLineLength:0} byte";
    public string MaxLineText => $"{MaxLineLength} byte";
}

public sealed record BaudCandidate(
    int BaudRate,
    int TotalBytes,
    double Score,
    double PrintableRatio,
    int LineCount,
    string Preview)
{
    public string ScoreText => $"{Score * 100:0}%";
    public string PreviewText => string.IsNullOrWhiteSpace(Preview) ? "(nessun dato leggibile)" : Preview;
    public string BaudRateText => $"{BaudRate} baud";
    public string BytesText => $"{TotalBytes} B";
    public string LinesText => $"{LineCount}";
}

public sealed record ScanReport
{
    public required string PortName { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required TimeSpan Duration { get; init; }
    public required int TotalBytes { get; init; }
    public required double BytesPerSecond { get; init; }
    public required int ChunkCount { get; init; }
    public required DataProfile Profile { get; init; }
    public int? SuggestedBaudRate { get; init; }
    public double Confidence { get; init; }
    public IReadOnlyList<BaudCandidate> Candidates { get; init; } = [];
    public IReadOnlyList<ThroughputSample> Timeline { get; init; } = [];

    public string ActivityLevel => TotalBytes switch
    {
        0 => "Nessuna",
        < 500 => "Bassa",
        < 20_000 => "Media",
        < 200_000 => "Alta",
        _ => "Molto alta"
    };

    public string DataRateText => BytesPerSecond switch
    {
        >= 1024 * 1024 => $"{BytesPerSecond / (1024 * 1024):0.0} MB/s",
        >= 1024 => $"{BytesPerSecond / 1024:0.0} kB/s",
        _ => $"{BytesPerSecond:0} B/s"
    };

    public string ConfidenceText => SuggestedBaudRate is null ? "n/d" : $"{Confidence * 100:0}%";
    public bool HasSuggestion => SuggestedBaudRate is not null;
    public string SuggestedBaudText => SuggestedBaudRate is int baud ? $"{baud} baud" : "n/d";
    public string BytesText => TotalBytes switch
    {
        >= 1024 * 1024 => $"{TotalBytes / (1024.0 * 1024.0):0.0} MB",
        >= 1024 => $"{TotalBytes / 1024.0:0.0} kB",
        _ => $"{TotalBytes} B"
    };
    public string DurationText => $"{Duration.TotalSeconds:0.0} s";
    public string TimelineSpanText => Timeline.Count == 0
        ? "nessun dato"
        : $"finestra {Timeline[^1].Offset.TotalSeconds:0.0} s";
}

public sealed record ScanProgress(double Percent, string Message);
