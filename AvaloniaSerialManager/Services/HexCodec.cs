using System.Text;

namespace AvaloniaSerialManager.Services;

/// <summary>
/// Parses and formats hexadecimal payloads. Accepts separators and 0x prefixes.
/// </summary>
public static class HexCodec
{
    public static byte[] Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        var digits = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || c is ',' or ';' or '-' or ':' or '|')
                continue;

            if (c is 'x' or 'X')
            {
                if (digits.Length > 0 && digits[^1] == '0')
                    digits.Length--;
                continue;
            }

            if (!Uri.IsHexDigit(c))
                throw new FormatException($"Carattere non esadecimale: '{c}'.");

            digits.Append(c);
        }

        if (digits.Length == 0)
            return [];

        if (digits.Length % 2 != 0)
            throw new FormatException("Il numero di cifre esadecimali deve essere pari (es. 01 A2 FF).");

        var result = new byte[digits.Length / 2];
        for (var i = 0; i < result.Length; i++)
            result[i] = Convert.ToByte(digits.ToString(i * 2, 2), 16);

        return result;
    }

    public static string Format(ReadOnlySpan<byte> data) => Format(data, 16);

    public static string Format(ReadOnlySpan<byte> data, int bytesPerRow)
    {
        if (data.IsEmpty)
            return string.Empty;

        var builder = new StringBuilder(data.Length * 3);
        for (var i = 0; i < data.Length; i++)
        {
            if (i > 0)
                builder.Append(i % bytesPerRow == 0 ? Environment.NewLine : " ");
            builder.Append(data[i].ToString("X2"));
        }
        return builder.ToString();
    }
}
