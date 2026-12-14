using System.Text;
using AvaloniaSerialManager.Models;
using AvaloniaSerialManager.Services;

namespace AvaloniaSerialManager.Tests;

public class SerialPortServiceTests
{
    [Fact]
    public async Task ReceivesBytesFromPseudoTerminal()
    {
        if (!PseudoTerminal.IsSupported)
            return;

        using var pty = PseudoTerminal.Create();
        await using var service = new SerialPortService();
        var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);

        service.BytesReceived += data =>
        {
            if (!received.Task.IsCompleted)
                received.TrySetResult(data.ToArray());
        };

        await service.OpenAsync(new SerialPortSettings
        {
            PortName = pty.SlavePath,
            BaudRate = 115200,
            ReadTimeoutMs = 100
        });

        pty.WriteFromMaster("hello from pty\n");

        var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("hello from pty", Encoding.UTF8.GetString(payload));
        await service.CloseAsync();
        Assert.False(service.IsOpen);
    }

    [Fact]
    public async Task WritesBytesToPseudoTerminal()
    {
        if (!PseudoTerminal.IsSupported)
            return;

        using var pty = PseudoTerminal.Create();
        await using var service = new SerialPortService();

        await service.OpenAsync(new SerialPortSettings
        {
            PortName = pty.SlavePath,
            BaudRate = 115200,
            ReadTimeoutMs = 100
        });

        await service.WriteAsync(Encoding.UTF8.GetBytes("ping"));

        var received = pty.ReadFromMaster();
        Assert.Contains("ping", received);

        await service.CloseAsync();
    }

    [Fact]
    public async Task OpeningMissingPortThrowsFriendlyException()
    {
        await using var service = new SerialPortService();

        var exception = await Assert.ThrowsAsync<SerialPortOpenException>(() =>
            service.OpenAsync(new SerialPortSettings { PortName = "/dev/does-not-exist-asm" }));

        Assert.Contains("non riuscita", exception.Message);
    }
}
