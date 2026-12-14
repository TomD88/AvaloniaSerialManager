using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using AvaloniaSerialManager.Models;

namespace AvaloniaSerialManager.Services;

/// <summary>
/// Enumerates serial ports and enriches them with the USB names exposed by Linux.
/// </summary>
public static partial class SerialPortCatalog
{
    public static IReadOnlyList<SerialPortInfo> GetPorts()
    {
        try
        {
            var names = SerialPort.GetPortNames()
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (OperatingSystem.IsMacOS())
                names = FilterMacPorts(names);

            var usbNames = OperatingSystem.IsLinux() ? GetLinuxUsbNames() : new Dictionary<string, string>();

            return names
                .Select(name =>
                {
                    var clean = name.Trim();
                    if (usbNames.TryGetValue(clean, out var description))
                        return new SerialPortInfo(clean, $"{description} ({clean})", true);
                    return new SerialPortInfo(clean, clean, false);
                })
                .OrderBy(info => info.PortName, NaturalStringComparer.Instance)
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static List<string> FilterMacPorts(List<string> names)
    {
        // On macOS both /dev/tty.* and /dev/cu.* are reported for the same device.
        // The "callout" (cu) device is the one applications should normally use.
        var callouts = names.Where(n => n.StartsWith("/dev/cu.", StringComparison.Ordinal)).ToList();
        var others = names.Where(n => !n.StartsWith("/dev/tty.", StringComparison.Ordinal)).ToList();
        return callouts.Concat(others).Distinct(StringComparer.Ordinal).ToList();
    }

    private static Dictionary<string, string> GetLinuxUsbNames()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            var directory = new DirectoryInfo("/dev/serial/by-id");
            if (!directory.Exists)
                return result;

            foreach (var link in directory.EnumerateFiles())
            {
                try
                {
                    var target = link.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is null)
                        continue;

                    var portName = Path.GetFileName(target.FullName);
                    if (string.IsNullOrWhiteSpace(portName))
                        continue;

                    result[portName] = PrettyUsbName(link.Name);
                }
                catch (IOException)
                {
                    // A device can disappear while enumerating.
                }
            }
        }
        catch (Exception)
        {
            // /dev/serial may not exist or may not be readable; fall back to plain names.
        }

        return result;
    }

    private static string PrettyUsbName(string byIdName)
    {
        var name = byIdName;
        if (name.StartsWith("usb-", StringComparison.OrdinalIgnoreCase))
            name = name[4..];

        name = InterfaceSuffixRegex().Replace(name, string.Empty);
        name = name.Replace('_', ' ').Trim();

        return string.IsNullOrWhiteSpace(name) ? "Dispositivo USB seriale" : name;
    }

    [GeneratedRegex(@"-if\d+(-port\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex InterfaceSuffixRegex();

    private sealed class NaturalStringComparer : IComparer<string>
    {
        public static readonly NaturalStringComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var ix = 0;
            var iy = 0;

            while (ix < x.Length && iy < y.Length)
            {
                if (char.IsDigit(x[ix]) && char.IsDigit(y[iy]))
                {
                    var startX = ix;
                    var startY = iy;
                    while (ix < x.Length && char.IsDigit(x[ix])) ix++;
                    while (iy < y.Length && char.IsDigit(y[iy])) iy++;

                    var nx = long.Parse(x.AsSpan(startX, ix - startX));
                    var ny = long.Parse(y.AsSpan(startY, iy - startY));
                    if (nx != ny)
                        return nx.CompareTo(ny);
                }
                else
                {
                    var comparison = char.ToUpperInvariant(x[ix]).CompareTo(char.ToUpperInvariant(y[iy]));
                    if (comparison != 0)
                        return comparison;
                    ix++;
                    iy++;
                }
            }

            return (x.Length - ix).CompareTo(y.Length - iy);
        }
    }
}
