using System.Runtime.InteropServices;
using System.Text;

namespace AvaloniaSerialManager.Tests;

/// <summary>
/// Creates a Linux pseudo-terminal pair so serial I/O can be tested without hardware.
/// </summary>
internal sealed class PseudoTerminal : IDisposable
{
    private const int O_RdWr = 2;
    private const int O_NoCtty = 0x100;
    private const short PollIn = 0x0001;

    private int _masterFd;

    private PseudoTerminal(int masterFd, string slavePath)
    {
        _masterFd = masterFd;
        SlavePath = slavePath;
    }

    public string SlavePath { get; }

    public static bool IsSupported => OperatingSystem.IsLinux();

    public static PseudoTerminal Create()
    {
        if (!IsSupported)
            throw new PlatformNotSupportedException("Pseudo-terminal tests require Linux.");

        var master = posix_openpt(O_RdWr | O_NoCtty);
        if (master < 0)
            throw new InvalidOperationException($"posix_openpt failed (errno {Marshal.GetLastPInvokeError()}).");

        if (grantpt(master) != 0 || unlockpt(master) != 0)
        {
            close(master);
            throw new InvalidOperationException($"grantpt/unlockpt failed (errno {Marshal.GetLastPInvokeError()}).");
        }

        var namePtr = ptsname(master);
        var name = Marshal.PtrToStringAnsi(namePtr);
        if (string.IsNullOrWhiteSpace(name))
        {
            close(master);
            throw new InvalidOperationException("ptsname returned no path.");
        }

        return new PseudoTerminal(master, name);
    }

    public void WriteFromMaster(string text) => WriteFromMaster(Encoding.UTF8.GetBytes(text));

    public void WriteFromMaster(byte[] data)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            var written = write(_masterFd, data[offset..], (nuint)(data.Length - offset));
            if (written <= 0)
                throw new IOException($"write failed (errno {Marshal.GetLastPInvokeError()}).");
            offset += (int)written;
        }
    }

    public string ReadFromMaster(int timeoutMs = 3000)
    {
        var pollFd = new[] { new PollFd { Fd = _masterFd, Events = PollIn } };
        var ready = poll(pollFd, 1, timeoutMs);
        if (ready <= 0)
            return string.Empty;

        var buffer = new byte[4096];
        var readBytes = read(_masterFd, buffer, (nuint)buffer.Length);
        if (readBytes <= 0)
            return string.Empty;

        return Encoding.UTF8.GetString(buffer, 0, (int)readBytes);
    }

    public void Dispose()
    {
        if (_masterFd >= 0)
        {
            close(_masterFd);
            _masterFd = -1;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short ReturnedEvents;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int posix_openpt(int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int grantpt(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int unlockpt(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern IntPtr ptsname(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern nint write(int fd, byte[] buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    private static extern nint read(int fd, byte[] buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    private static extern int poll([In, Out] PollFd[] fds, nuint nfds, int timeout);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);
}
