using System.Globalization;
using System.IO.Ports;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace AvaloniaSerialManager.Converters;

/// <summary>
/// Presents serial enum values with short Italian labels in the UI while keeping
/// the bound value as the original enum member.
/// </summary>
public sealed class EnumDisplayConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        Parity.None => "Nessuna",
        Parity.Odd => "Dispari",
        Parity.Even => "Pari",
        Parity.Mark => "Mark",
        Parity.Space => "Space",
        StopBits.One => "1",
        StopBits.OnePointFive => "1,5",
        StopBits.Two => "2",
        Handshake.None => "Nessuno",
        Handshake.XOnXOff => "XOn/XOff",
        Handshake.RequestToSend => "RTS/CTS",
        Handshake.RequestToSendXOnXOff => "RTS/CTS + XOn/XOff",
        _ => value?.ToString()
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => BindingOperations.DoNothing;
}
