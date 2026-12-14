using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using AvaloniaSerialManager.Models;
using AvaloniaSerialManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaloniaSerialManager.ViewModels;

/// <summary>
/// Terminal buffer and TX/RX logic. Incoming bytes are queued by the serial
/// background thread and rendered in batches on the UI thread.
/// </summary>
public partial class TerminalViewModel : ViewModelBase
{
    private const int MaxEntries = 5000;
    private const int MaxLineLength = 16 * 1024;

    private readonly SerialPortService _serial;
    private readonly ConcurrentQueue<byte[]> _pending = new();
    private readonly DispatcherTimer _flushTimer;
    private readonly DispatcherTimer _activityTimer;
    private readonly ActivityTimeline _timeline = new(capacity: 120, minimumInterval: TimeSpan.FromSeconds(0.9));
    private readonly Stopwatch _sessionClock = new();
    private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
    private readonly StringBuilder _lineBuffer = new();

    private DateTimeOffset _lineStarted;
    private DateTimeOffset _lastDataAt;
    private bool _skipNextLf;

    public TerminalViewModel(SerialPortService serial)
    {
        _serial = serial;

        _flushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        _flushTimer.Tick += (_, _) => FlushPending();
        _flushTimer.Start();

        _activityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _activityTimer.Tick += (_, _) => SampleActivity();
        _activityTimer.Start();
    }

    public ObservableCollection<TerminalEntry> Entries { get; } = [];

    public event Action<TerminalEntry>? EntryAdded;

    private static readonly LineEndingOption[] LineEndingOptions =
    [
        new("CRLF (\\r\\n)", "\r\n"),
        new("LF (\\n)", "\n"),
        new("CR (\\r)", "\r"),
        new("Nessuno", string.Empty)
    ];

    public IReadOnlyList<LineEndingOption> LineEndings => LineEndingOptions;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isHexView;

    [ObservableProperty]
    private bool _showTimestamps = true;

    [ObservableProperty]
    private bool _autoScroll = true;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private bool _showChart = true;

    /// <summary>
    /// Transfer-activity samples shown by the live chart. The list is replaced
    /// on every tick so the chart can repaint from a single property change.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<ThroughputSample> _samples = [];

    [ObservableProperty]
    private string _rxRateText = "RX 0 B/s";

    [ObservableProperty]
    private string _txRateText = "TX 0 B/s";

    [ObservableProperty]
    private string _sendText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTextLineEndingEnabled))]
    private bool _isHexSend;

    public bool IsTextLineEndingEnabled => !IsHexSend;

    [ObservableProperty]
    private bool _clearAfterSend;

    [ObservableProperty]
    private LineEndingOption _selectedLineEnding = LineEndingOptions[0];

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RxBytesText))]
    private long _rxBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TxBytesText))]
    private long _txBytes;

    public string RxBytesText => $"RX {FormatBytes(RxBytes)}";
    public string TxBytesText => $"TX {FormatBytes(TxBytes)}";

    public void HandleBytes(ReadOnlyMemory<byte> data)
    {
        if (!data.IsEmpty)
            _pending.Enqueue(data.ToArray());
    }

    public void AddSystem(string message)
    {
        Emit(new TerminalEntry(DateTimeOffset.Now, TerminalDirection.System, message) { TimeText = FormatTime(DateTimeOffset.Now) });
    }

    public void Clear()
    {
        Entries.Clear();
        RxBytes = 0;
        TxBytes = 0;
        StatusMessage = string.Empty;
        _lineBuffer.Clear();
        _skipNextLf = false;
        ResetActivity();
    }

    /// <summary>
    /// Flushes any partial line to the view. Called when the port is closed.
    /// </summary>
    public void Flush()
    {
        FlushPending();
        FlushLine(DateTimeOffset.Now);
    }

    public void ApplyPreferences(AppSettings settings)
    {
        IsHexView = settings.HexView;
        ShowTimestamps = settings.ShowTimestamps;
        AutoScroll = settings.AutoScroll;
        IsHexSend = settings.HexSend;
        ClearAfterSend = settings.ClearAfterSend;
        ShowChart = settings.ShowChart;
        SelectedLineEnding = LineEndings.FirstOrDefault(o => o.Value == settings.LineEnding) ?? LineEndings[0];
    }

    [RelayCommand]
    private async Task SendAsync()
    {
        if (!IsConnected)
        {
            StatusMessage = "Connetti la porta prima di inviare dati.";
            return;
        }

        if (string.IsNullOrEmpty(SendText))
            return;

        byte[] payload;
        try
        {
            payload = IsHexSend
                ? HexCodec.Parse(SendText)
                : Encoding.UTF8.GetBytes(SendText + (SelectedLineEnding?.Value ?? string.Empty));
        }
        catch (FormatException ex)
        {
            StatusMessage = ex.Message;
            return;
        }
        catch (ArgumentException ex)
        {
            StatusMessage = ex.Message;
            return;
        }

        if (payload.Length == 0)
        {
            StatusMessage = "Nessun byte da inviare.";
            return;
        }

        try
        {
            await _serial.WriteAsync(payload);
            TxBytes += payload.Length;

            var display = IsHexSend ? HexCodec.Format(payload) : SendText;
            Emit(new TerminalEntry(DateTimeOffset.Now, TerminalDirection.Tx, display, IsHexSend)
            {
                TimeText = FormatTime(DateTimeOffset.Now)
            });

            if (ClearAfterSend)
                SendText = string.Empty;

            StatusMessage = $"Inviati {payload.Length} byte.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Invio non riuscito: {ex.Message}";
            AddSystem(StatusMessage);
        }
    }

    [RelayCommand]
    private void ClearTerminal() => Clear();

    private void FlushPending()
    {
        var processed = 0;
        while (processed < 512 * 1024 && _pending.TryDequeue(out var chunk))
        {
            processed += chunk.Length;
            ProcessChunk(chunk);
        }

        if (_pending.IsEmpty
            && _lineBuffer.Length > 0
            && DateTimeOffset.Now - _lastDataAt > TimeSpan.FromMilliseconds(400))
        {
            FlushLine(DateTimeOffset.Now);
        }
    }

    private void ProcessChunk(byte[] chunk)
    {
        RxBytes += chunk.Length;
        _lastDataAt = DateTimeOffset.Now;

        if (IsHexView)
        {
            Emit(new TerminalEntry(_lastDataAt, TerminalDirection.Rx, HexCodec.Format(chunk), IsHex: true)
            {
                TimeText = FormatTime(_lastDataAt)
            });
            return;
        }

        var charCount = _decoder.GetCharCount(chunk, 0, chunk.Length);
        if (charCount == 0)
            return;

        var chars = new char[charCount];
        _decoder.GetChars(chunk, 0, chunk.Length, chars, 0);
        AppendChars(chars);
    }

    private void AppendChars(char[] chars)
    {
        var now = DateTimeOffset.Now;

        foreach (var c in chars)
        {
            if (c == '\r')
            {
                FlushLine(now);
                _skipNextLf = true;
                continue;
            }

            if (c == '\n')
            {
                if (_skipNextLf)
                    _skipNextLf = false;
                else
                    FlushLine(now);
                continue;
            }

            _skipNextLf = false;

            if (_lineBuffer.Length == 0)
                _lineStarted = now;

            _lineBuffer.Append(c);

            if (_lineBuffer.Length >= MaxLineLength)
                FlushLine(now);
        }
    }

    private void FlushLine(DateTimeOffset now)
    {
        var text = _lineBuffer.ToString();
        _lineBuffer.Clear();

        var timestamp = _lineStarted == default ? now : _lineStarted;
        _lineStarted = now;

        Emit(new TerminalEntry(timestamp, TerminalDirection.Rx, text)
        {
            TimeText = FormatTime(timestamp)
        });
    }

    private void Emit(TerminalEntry entry)
    {
        EntryAdded?.Invoke(entry);

        if (IsPaused)
            return;

        Entries.Add(entry);
        if (Entries.Count > MaxEntries)
            Entries.RemoveAt(0);
    }

    private string FormatTime(DateTimeOffset timestamp)
        => ShowTimestamps ? timestamp.ToString("HH:mm:ss.fff") : string.Empty;

    private void SampleActivity()
    {
        if (!IsConnected)
            return;

        _timeline.Add(_sessionClock.Elapsed, RxBytes, TxBytes);
        ApplyTimeline();
    }

    private void ResetActivity()
    {
        _sessionClock.Restart();
        _timeline.Reset(RxBytes, TxBytes);
        ApplyTimeline();
    }

    private void ApplyTimeline()
    {
        Samples = _timeline.Samples.ToArray();

        var last = _timeline.Samples.Count > 0 ? _timeline.Samples[^1] : default;
        RxRateText = $"RX {FormatRate(last.RxBytesPerSecond)}";
        TxRateText = $"TX {FormatRate(last.TxBytesPerSecond)}";
    }

    partial void OnIsConnectedChanged(bool value)
    {
        if (value)
            ResetActivity();
        else
            _sessionClock.Stop();
    }

    private static string FormatRate(double bytesPerSecond) => bytesPerSecond switch
    {
        >= 1024 * 1024 => $"{bytesPerSecond / (1024 * 1024):0.#} MB/s",
        >= 1024 => $"{bytesPerSecond / 1024:0.#} kB/s",
        >= 10 => $"{bytesPerSecond:0} B/s",
        > 0 => $"{bytesPerSecond:0.#} B/s",
        _ => "0 B/s"
    };

    private static string FormatBytes(long value) => value switch
    {
        >= 1024 * 1024 => $"{value / (1024.0 * 1024.0):0.0} MB",
        >= 1024 => $"{value / 1024.0:0.0} kB",
        _ => $"{value} B"
    };
}
