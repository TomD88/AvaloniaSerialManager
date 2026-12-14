using System.Threading.Channels;
using AvaloniaSerialManager.Models;

namespace AvaloniaSerialManager.Services;

/// <summary>
/// Appends terminal entries to a log file on a background task so that writing to
/// disk never blocks the UI thread.
/// </summary>
public sealed class SessionLogWriter : IAsyncDisposable
{
    private readonly Channel<string> _channel;
    private readonly Task _writerTask;
    private int _completed;

    public SessionLogWriter(string filePath)
    {
        FilePath = filePath;
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

        _channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        _writerTask = Task.Run(WriteLoopAsync);
    }

    public string FilePath { get; }

    public void Enqueue(TerminalEntry entry) => _channel.Writer.TryWrite(entry.ToLogLine());

    public void Enqueue(string line) => _channel.Writer.TryWrite(line);

    private async Task WriteLoopAsync()
    {
        await using var stream = new FileStream(
            FilePath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite,
            8192,
            useAsync: true);
        await using var writer = new StreamWriter(stream) { AutoFlush = true };

        await foreach (var line in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
            await writer.WriteLineAsync(line).ConfigureAwait(false);
    }

    public async Task CompleteAsync()
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
            return;

        _channel.Writer.TryComplete();
        await _writerTask.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await CompleteAsync().ConfigureAwait(false);
}
