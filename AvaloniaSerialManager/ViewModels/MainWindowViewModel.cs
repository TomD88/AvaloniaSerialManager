using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaSerialManager.Models;
using AvaloniaSerialManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaloniaSerialManager.ViewModels;

public partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly SerialPortService _serial;
    private readonly SettingsService _settingsService;
    private readonly PortActivityScanner _scanner;
    private readonly DispatcherTimer _portRefreshTimer;
    private readonly DispatcherTimer _saveTimer;
    private AppSettings _settings;

    private SessionLogWriter? _logWriter;
    private bool _initialized;
    private bool _disposed;

    public MainWindowViewModel()
    {
        _serial = new SerialPortService();
        _settingsService = new SettingsService();
        _scanner = new PortActivityScanner();
        _settings = _settingsService.Load();

        Terminal = new TerminalViewModel(_serial);
        Scanner = new ScannerViewModel(_scanner, BuildSettingsForScanner);

        Terminal.EntryAdded += entry => _logWriter?.Enqueue(entry);
        Scanner.BaudRateSuggested += baud =>
        {
            BaudRateText = baud.ToString(CultureInfo.InvariantCulture);
            StatusMessage = $"Baud rate impostato a {baud}.";
        };

        _serial.BytesReceived += Terminal.HandleBytes;
        _serial.StateChanged += OnSerialStateChanged;
        _serial.ErrorOccurred += OnSerialError;

        Terminal.PropertyChanged += OnChildPropertyChanged;
        Scanner.PropertyChanged += OnChildPropertyChanged;

        ApplySettings(_settings);

        _portRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _portRefreshTimer.Tick += (_, _) => RefreshPorts(silent: true);
        if (AutoRefreshPorts)
            _portRefreshTimer.Start();

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveSettings();
        };

        RefreshPorts(silent: true);
        _initialized = true;
    }

    public TerminalViewModel Terminal { get; }
    public ScannerViewModel Scanner { get; }

    public ObservableCollection<SerialPortInfo> Ports { get; } = [];
    public ObservableCollection<string> PortNames { get; } = [];

    public int[] BaudRates { get; } =
        [300, 600, 1200, 2400, 4800, 9600, 14400, 19200, 28800, 38400, 57600, 115200, 230400, 460800, 921600];

    public int[] DataBitsOptions { get; } = [5, 6, 7, 8];
    public Parity[] Parities { get; } = Enum.GetValues<Parity>();
    public StopBits[] StopBitsOptions { get; } = [StopBits.One, StopBits.OnePointFive, StopBits.Two];
    public Handshake[] Handshakes { get; } = Enum.GetValues<Handshake>();

    [ObservableProperty]
    private string _portName = string.Empty;

    [ObservableProperty]
    private string _portDescription = "Nessuna porta selezionata";

    [ObservableProperty]
    private string _baudRateText = "115200";

    [ObservableProperty]
    private int _dataBits = 8;

    [ObservableProperty]
    private Parity _parity = Parity.None;

    [ObservableProperty]
    private StopBits _stopBits = StopBits.One;

    [ObservableProperty]
    private Handshake _handshake = Handshake.None;

    [ObservableProperty]
    private bool _dtrEnable;

    [ObservableProperty]
    private bool _rtsEnable;

    [ObservableProperty]
    private bool _autoRefreshPorts = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditConnection))]
    [NotifyPropertyChangedFor(nameof(ConnectionButtonText))]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(CanEditConnection))]
    [NotifyPropertyChangedFor(nameof(ConnectionButtonText))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusText))]
    private SerialConnectionState _connectionState = SerialConnectionState.Disconnected;

    [ObservableProperty]
    private string _statusMessage = "Pronto.";

    [ObservableProperty]
    private bool _logToFile;

    [ObservableProperty]
    private string _logFilePath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeButtonText))]
    private string _themeName = "Default";

    public bool IsNotBusy => !IsBusy;
    public bool CanEditConnection => !IsConnected && !IsBusy;
    public bool IsConnectedState => IsConnected;

    public string ConnectionStatusText => ConnectionState switch
    {
        SerialConnectionState.Connected => "Connesso",
        SerialConnectionState.Connecting => "Connessione…",
        SerialConnectionState.Disconnecting => "Chiusura…",
        SerialConnectionState.Error => "Errore",
        _ => "Disconnesso"
    };

    public string ConnectionButtonText => IsConnected ? "Disconnetti" : "Connetti";

    public string ThemeButtonText => ThemeName == "Dark" ? "Tema chiaro" : "Tema scuro";

    [RelayCommand]
    private void RefreshPorts() => RefreshPorts(silent: false);

    [RelayCommand]
    private async Task ToggleConnectionAsync()
    {
        if (IsBusy)
            return;

        if (IsConnected)
        {
            await DisconnectAsync();
            return;
        }

        if (!TryCreateSettings(out var settings, out var error))
        {
            StatusMessage = error;
            Terminal.AddSystem(error);
            return;
        }

        IsBusy = true;
        StatusMessage = $"Apertura di {settings.PortName}…";

        try
        {
            await _serial.OpenAsync(settings);
            if (LogToFile)
                await StartLogSessionAsync(settings);

            StatusMessage = $"Connesso a {settings.PortName} ({settings.BaudRate} baud).";
            Terminal.AddSystem($"Connesso: {settings.Describe()}");
            ScheduleSave();
        }
        catch (SerialPortOpenException ex)
        {
            StatusMessage = ex.Message;
            Terminal.AddSystem(ex.Message);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Errore di connessione: {ex.Message}";
            Terminal.AddSystem(StatusMessage);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        var next = ThemeName switch
        {
            "Dark" => "Light",
            "Light" => "Dark",
            _ => "Dark"
        };

        ApplyTheme(next);
        ScheduleSave();
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(_settingsService.LogsDirectory);
            var path = _settingsService.LogsDirectory;

            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", path);
            else
                Process.Start("xdg-open", path);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Impossibile aprire la cartella log: {ex.Message}";
        }
    }

    private async Task DisconnectAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        StatusMessage = "Chiusura porta…";

        try
        {
            await _serial.CloseAsync();
            Terminal.Flush();
            StatusMessage = "Porta chiusa.";
            Terminal.AddSystem("Porta chiusa.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Errore durante la chiusura: {ex.Message}";
        }
        finally
        {
            await StopLogSessionAsync();
            IsBusy = false;
        }
    }

    private void RefreshPorts(bool silent)
    {
        var detected = SerialPortCatalog.GetPorts();

        if (!detected.SequenceEqual(Ports))
        {
            Ports.Clear();
            PortNames.Clear();

            foreach (var port in detected)
            {
                Ports.Add(port);
                PortNames.Add(port.PortName);
            }

            if (string.IsNullOrWhiteSpace(PortName) && PortNames.Count > 0)
                PortName = PortNames[0];
            else if (!PortNames.Contains(PortName) && detected.Count > 0 && string.IsNullOrWhiteSpace(PortName))
                PortName = PortNames[0];
        }

        UpdatePortDescription();

        if (!silent)
        {
            StatusMessage = detected.Count == 0
                ? "Nessuna porta seriale rilevata. Collega un dispositivo o inserisci il percorso manualmente."
                : $"{detected.Count} porte seriali rilevate.";
        }
    }

    private void UpdatePortDescription()
    {
        var info = Ports.FirstOrDefault(p => string.Equals(p.PortName, PortName, StringComparison.Ordinal));
        PortDescription = info?.DisplayName
                          ?? (string.IsNullOrWhiteSpace(PortName) ? "Nessuna porta selezionata" : $"Porta manuale: {PortName}");
    }

    private SerialPortSettings? BuildSettingsForScanner()
        => TryCreateSettings(out var settings, out _) ? settings : null;

    private bool TryCreateSettings(out SerialPortSettings settings, out string error)
    {
        settings = new SerialPortSettings
        {
            PortName = PortName.Trim(),
            DataBits = DataBits,
            Parity = Parity,
            StopBits = StopBits,
            Handshake = Handshake,
            DtrEnable = DtrEnable,
            RtsEnable = RtsEnable
        };

        if (!int.TryParse(BaudRateText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var baud))
        {
            error = "Il baud rate deve essere un numero intero.";
            return false;
        }

        settings.BaudRate = baud;

        try
        {
            settings.Validate();
            error = string.Empty;
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private async Task StartLogSessionAsync(SerialPortSettings settings)
    {
        await StopLogSessionAsync();

        var safePort = new string(settings.PortName
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)
            .ToArray());
        safePort = safePort.Trim('_');
        if (string.IsNullOrWhiteSpace(safePort))
            safePort = "serial";

        var path = Path.Combine(
            _settingsService.LogsDirectory,
            $"serial-{safePort}-{DateTime.Now:yyyyMMdd-HHmmss}.log");

        var writer = new SessionLogWriter(path);
        writer.Enqueue($"# Avalonia Serial Manager - sessione {DateTimeOffset.Now:O}");
        writer.Enqueue($"# {settings.Describe()}");
        writer.Enqueue(string.Empty);

        _logWriter = writer;
        LogFilePath = path;
    }

    private async Task StopLogSessionAsync()
    {
        var writer = _logWriter;
        _logWriter = null;

        if (writer is null)
            return;

        try
        {
            await writer.CompleteAsync();
        }
        catch (Exception)
        {
            // Logging must never break the application.
        }
    }

    private void OnSerialStateChanged(SerialConnectionState state)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ConnectionState = state;
            IsConnected = state == SerialConnectionState.Connected;
            Scanner.IsConnectionOpen = state is SerialConnectionState.Connected or SerialConnectionState.Connecting;
            Terminal.IsConnected = state == SerialConnectionState.Connected;

            if (state == SerialConnectionState.Disconnected)
                Terminal.Flush();
        });
    }

    private void OnSerialError(string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            StatusMessage = message;
            Terminal.AddSystem(message);
            _ = DisconnectAsync();
        });
    }

    private void ApplySettings(AppSettings settings)
    {
        PortName = settings.Connection.PortName;
        BaudRateText = settings.Connection.BaudRate.ToString(CultureInfo.InvariantCulture);
        DataBits = settings.Connection.DataBits;
        Parity = settings.Connection.Parity;
        StopBits = settings.Connection.StopBits;
        Handshake = settings.Connection.Handshake;
        DtrEnable = settings.Connection.DtrEnable;
        RtsEnable = settings.Connection.RtsEnable;

        LogToFile = settings.LogToFile;
        AutoRefreshPorts = true;
        ThemeName = settings.Theme;

        Terminal.ApplyPreferences(settings);
        Scanner.ScanSeconds = Math.Clamp(settings.ScanSeconds, 1, 60);
        Scanner.CandidateBaudRates = settings.CandidateBaudRates is { Length: > 0 }
            ? settings.CandidateBaudRates
            : [300, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400];

        ApplyTheme(settings.Theme);
    }

    private void ApplyTheme(string theme)
    {
        ThemeName = theme;

        if (Application.Current is not { } app)
            return;

        app.RequestedThemeVariant = theme switch
        {
            "Dark" => ThemeVariant.Dark,
            "Light" => ThemeVariant.Light,
            _ => ThemeVariant.Default
        };
    }

    private void SaveSettings()
    {
        if (!_initialized)
            return;

        var baud = int.TryParse(BaudRateText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : _settings.Connection.BaudRate;

        _settings = new AppSettings
        {
            Connection = new SerialPortSettings
            {
                PortName = PortName.Trim(),
                BaudRate = baud,
                DataBits = DataBits,
                Parity = Parity,
                StopBits = StopBits,
                Handshake = Handshake,
                DtrEnable = DtrEnable,
                RtsEnable = RtsEnable
            },
            HexView = Terminal.IsHexView,
            ShowTimestamps = Terminal.ShowTimestamps,
            AutoScroll = Terminal.AutoScroll,
            HexSend = Terminal.IsHexSend,
            LineEnding = Terminal.SelectedLineEnding?.Value ?? "CRLF",
            ClearAfterSend = Terminal.ClearAfterSend,
            ShowChart = Terminal.ShowChart,
            LogToFile = LogToFile,
            Theme = ThemeName,
            ScanSeconds = Scanner.ScanSeconds,
            CandidateBaudRates = Scanner.CandidateBaudRates
        };

        _settingsService.Save(_settings);
    }

    private void ScheduleSave()
    {
        if (!_initialized)
            return;

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnChildPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TerminalViewModel.StatusMessage)
            or nameof(TerminalViewModel.IsConnected)
            or nameof(TerminalViewModel.RxBytes)
            or nameof(TerminalViewModel.TxBytes)
            or nameof(TerminalViewModel.RxBytesText)
            or nameof(TerminalViewModel.TxBytesText)
            or nameof(ScannerViewModel.Progress)
            or nameof(ScannerViewModel.Status)
            or nameof(ScannerViewModel.Report)
            or nameof(ScannerViewModel.HasReport)
            or nameof(ScannerViewModel.CanApplySuggestion)
            or nameof(ScannerViewModel.CanStartScan)
            or nameof(ScannerViewModel.IsScanning)
            or nameof(ScannerViewModel.IsConnectionOpen))
        {
            return;
        }

        ScheduleSave();
    }

    partial void OnPortNameChanged(string value) => UpdatePortDescription();

    partial void OnConnectionStateChanged(SerialConnectionState value)
        => IsConnected = value == SerialConnectionState.Connected;

    partial void OnAutoRefreshPortsChanged(bool value)
    {
        if (value)
            _portRefreshTimer.Start();
        else
            _portRefreshTimer.Stop();
    }

    partial void OnLogToFileChanged(bool value)
    {
        if (!_initialized)
            return;

        if (value)
        {
            if (IsConnected && _serial.CurrentSettings is { } settings)
                _ = StartLogSessionAsync(settings);
        }
        else
        {
            _ = StopLogSessionAsync();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _portRefreshTimer.Stop();
        _saveTimer.Stop();
        SaveSettings();

        try
        {
            _serial.CloseAsync().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Ignore shutdown errors.
        }

        try
        {
            StopLogSessionAsync().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Ignore shutdown errors.
        }

        _serial.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
