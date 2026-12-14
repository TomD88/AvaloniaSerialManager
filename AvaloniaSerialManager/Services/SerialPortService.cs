using System.IO.Ports;
using AvaloniaSerialManager.Models;

namespace AvaloniaSerialManager.Services;

public enum SerialConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Disconnecting,
    Error
}

public sealed class SerialPortOpenException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Owns a <see cref="SerialPort"/> and exposes a safe, asynchronous byte stream.
/// All reads happen on a background task; consumers receive raw byte chunks and
/// are responsible for marshalling them to the UI thread.
/// </summary>
public sealed class SerialPortService : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private SerialPort? _port;
    private CancellationTokenSource? _readCts;
    private Task? _readTask;

    public event Action<ReadOnlyMemory<byte>>? BytesReceived;
    public event Action<SerialConnectionState>? StateChanged;
    public event Action<string>? ErrorOccurred;

    public SerialPortSettings? CurrentSettings { get; private set; }

    public bool IsOpen
    {
        get
        {
            lock (_gate)
                return _port?.IsOpen == true;
        }
    }

    public async Task OpenAsync(SerialPortSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        SerialPort port;
        lock (_gate)
        {
            if (_port is not null)
                throw new InvalidOperationException("Una porta è già aperta.");

            port = CreatePort(settings);
        }

        StateChanged?.Invoke(SerialConnectionState.Connecting);

        try
        {
            await Task.Run(port.Open, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            port.Dispose();
            StateChanged?.Invoke(SerialConnectionState.Disconnected);
            throw new SerialPortOpenException(BuildOpenErrorMessage(settings.PortName, ex), ex);
        }

        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            _port = port;
            _readCts = cts;
            CurrentSettings = settings.Clone();
            _readTask = Task.Run(() => ReadLoopAsync(port, cts.Token), CancellationToken.None);
        }

        StateChanged?.Invoke(SerialConnectionState.Connected);
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        if (data.IsEmpty)
            return;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var port = _port;
            if (port is null || !port.IsOpen)
                throw new InvalidOperationException("La porta seriale non è aperta.");

            await port.BaseStream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            await port.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task CloseAsync()
    {
        SerialPort? port;
        CancellationTokenSource? cts;
        Task? readTask;

        lock (_gate)
        {
            port = _port;
            cts = _readCts;
            readTask = _readTask;
            _port = null;
            _readCts = null;
            _readTask = null;
        }

        if (port is null && cts is null)
            return;

        StateChanged?.Invoke(SerialConnectionState.Disconnecting);
        cts?.Cancel();

        try
        {
            port?.Close();
        }
        catch (Exception)
        {
            // Closing an already removed device can throw; disposal below still runs.
        }

        if (readTask is not null)
            await Task.WhenAny(readTask, Task.Delay(1000)).ConfigureAwait(false);

        try
        {
            port?.Dispose();
        }
        catch (Exception)
        {
            // Ignore disposal errors on unplugged devices.
        }

        cts?.Dispose();
        CurrentSettings = null;
        StateChanged?.Invoke(SerialConnectionState.Disconnected);
    }

    private async Task ReadLoopAsync(SerialPort port, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var read = await port.BaseStream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                    break;

                BytesReceived?.Invoke(buffer.AsSpan(0, read).ToArray());
            }
            catch (TimeoutException)
            {
                // Normal with a finite ReadTimeout: loop again and check cancellation.
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                if (!cancellationToken.IsCancellationRequested)
                    ErrorOccurred?.Invoke($"Connessione interrotta: {ex.Message}");
                break;
            }
        }
    }

    private static SerialPort CreatePort(SerialPortSettings settings)
    {
        var port = new SerialPort(
            settings.PortName,
            settings.BaudRate,
            settings.Parity,
            settings.DataBits,
            settings.StopBits)
        {
            Handshake = settings.Handshake,
            ReadTimeout = settings.ReadTimeoutMs,
            WriteTimeout = settings.WriteTimeoutMs
        };

        try
        {
            port.DtrEnable = settings.DtrEnable;
            port.RtsEnable = settings.RtsEnable;
        }
        catch (PlatformNotSupportedException)
        {
            // Some platforms do not expose modem control lines.
        }

        return port;
    }

    private static string BuildOpenErrorMessage(string portName, Exception ex)
    {
        var hint = ex switch
        {
            UnauthorizedAccessException =>
                "Porta occupata o permessi insufficienti. Su Linux aggiungi l'utente al gruppo 'dialout' e riavvia la sessione.",
            FileNotFoundException or DirectoryNotFoundException =>
                "Porta non trovata. Verifica che il dispositivo sia collegato.",
            IOException =>
                "Impossibile aprire la porta. Potrebbe essere in uso da un altro programma o il dispositivo è stato rimosso.",
            ArgumentException =>
                "Il nome della porta o i parametri seriali non sono validi.",
            _ => ex.Message
        };

        return $"Apertura di {portName} non riuscita. {hint}";
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        _writeLock.Dispose();
    }
}
