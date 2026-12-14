using System.Collections.ObjectModel;
using AvaloniaSerialManager.Models;
using AvaloniaSerialManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaloniaSerialManager.ViewModels;

/// <summary>
/// Drives the passive port analysis and the heuristic baud-rate detection.
/// </summary>
public partial class ScannerViewModel : ViewModelBase
{
    private readonly PortActivityScanner _scanner;
    private readonly Func<SerialPortSettings?> _settingsFactory;
    private CancellationTokenSource? _scanCts;

    public ScannerViewModel(PortActivityScanner scanner, Func<SerialPortSettings?> settingsFactory)
    {
        _scanner = scanner;
        _settingsFactory = settingsFactory;
    }

    public ObservableCollection<BaudCandidate> Candidates { get; } = [];

    public IReadOnlyList<int> ScanDurations { get; } = [3, 5, 10, 15, 20, 30];

    public int[] CandidateBaudRates { get; set; } =
        [300, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400];

    public event Action<int>? BaudRateSuggested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartScan))]
    private bool _isScanning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartScan))]
    private bool _isConnectionOpen;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _status = "Pronto per l'analisi.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    [NotifyPropertyChangedFor(nameof(CanApplySuggestion))]
    private ScanReport? _report;

    [ObservableProperty]
    private int _scanSeconds = 5;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualDurationEnabled))]
    private bool _autoDetectBaud = true;

    public bool CanStartScan => !IsScanning && !IsConnectionOpen;
    public bool IsManualDurationEnabled => !AutoDetectBaud;
    public bool HasReport => Report is not null;
    public bool CanApplySuggestion => Report?.SuggestedBaudRate is not null;

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (!CanStartScan)
            return;

        var settings = _settingsFactory();
        if (settings is null)
        {
            Status = "Configurazione non valida: controlla porta e baud rate.";
            return;
        }

        Candidates.Clear();
        Report = null;
        Progress = 0;
        IsScanning = true;
        _scanCts = new CancellationTokenSource();

        var progress = new Progress<ScanProgress>(p =>
        {
            Progress = p.Percent;
            Status = p.Message;
        });

        try
        {
            var report = AutoDetectBaud
                ? await _scanner.AutoDetectBaudAsync(
                    settings,
                    CandidateBaudRates,
                    TimeSpan.FromSeconds(1),
                    progress,
                    _scanCts.Token)
                : await _scanner.ScanActivityAsync(
                    settings,
                    TimeSpan.FromSeconds(ScanSeconds),
                    progress,
                    _scanCts.Token);

            Report = report;
            foreach (var candidate in report.Candidates)
                Candidates.Add(candidate);

            Status = report.TotalBytes == 0
                ? "Nessun dato ricevuto: verifica che il dispositivo stia trasmettendo."
                : $"Analisi completata: {report.TotalBytes} byte, attività {report.ActivityLevel.ToLowerInvariant()}." +
                  (report.SuggestedBaudRate is int baud ? $" Baud suggerito: {baud} ({report.ConfidenceText})." : string.Empty);
        }
        catch (OperationCanceledException)
        {
            Status = "Analisi annullata.";
        }
        catch (SerialPortOpenException ex)
        {
            Status = ex.Message;
        }
        catch (Exception ex)
        {
            Status = $"Analisi non riuscita: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
            Progress = Report is null ? 0 : 100;
            _scanCts?.Dispose();
            _scanCts = null;
        }
    }

    [RelayCommand]
    private void CancelScan() => _scanCts?.Cancel();

    [RelayCommand]
    private void ApplySuggestion()
    {
        if (Report?.SuggestedBaudRate is not int baud)
            return;

        BaudRateSuggested?.Invoke(baud);
        Status = $"Baud rate {baud} applicato alla configurazione.";
    }
}
