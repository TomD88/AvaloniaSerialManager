using System.Text;
using System.Text.RegularExpressions;
using AvaloniaSerialManager.Models;

namespace AvaloniaSerialManager.Services;

/// <summary>
/// Pure, UI-independent analysis of raw serial data.
/// Used both by the scanner and by unit tests.
/// </summary>
public static partial class SerialDataAnalyzer
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static DataProfile Analyze(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return new DataProfile();

        var printable = 0;
        var highBit = 0;
        var zero = 0;

        foreach (var b in data)
        {
            if (b is >= 0x20 and <= 0x7E || b is (byte)'\r' or (byte)'\n' or (byte)'\t')
                printable++;
            if (b >= 0x80)
                highBit++;
            if (b == 0)
                zero++;
        }

        var (lineCount, crlf, loneCr, loneLf, maxLine, averageLine) = CountLines(data);
        var validUtf8 = IsValidUtf8(data);
        var printableRatio = (double)printable / data.Length;
        var highBitRatio = (double)highBit / data.Length;
        var nullRatio = (double)zero / data.Length;
        var lineEnding = DetectLineEnding(crlf, loneCr, loneLf);
        var dataKind = ClassifyData(printableRatio, validUtf8, highBitRatio);
        var text = DecodeSample(data);

        return new DataProfile
        {
            TotalBytes = data.Length,
            PrintableRatio = printableRatio,
            HighBitRatio = highBitRatio,
            NullRatio = nullRatio,
            LineCount = lineCount,
            CrLfCount = crlf,
            LoneCrCount = loneCr,
            LoneLfCount = loneLf,
            MaxLineLength = maxLine,
            AverageLineLength = averageLine,
            IsValidUtf8 = validUtf8,
            LineEnding = lineEnding,
            DataKind = dataKind,
            ProtocolHint = DetectProtocol(text, dataKind),
            SampleText = text,
            SampleHex = ToHex(data[..Math.Min(data.Length, 64)])
        };
    }

    /// <summary>
    /// Heuristic score (0..1) used to compare the same device captured at different baud rates.
    /// It rewards printable text, UTF-8 payloads, line framing and the absence of NUL bytes.
    /// </summary>
    public static double Score(DataProfile profile)
    {
        if (profile.TotalBytes == 0)
            return 0;

        var score = profile.PrintableRatio * 0.50
                    + Math.Min(profile.LineCount, 10) / 10.0 * 0.20
                    + (profile.IsValidUtf8 ? 0.10 : 0)
                    + (profile.LineEnding != "Nessuno" ? 0.10 : 0)
                    + (profile.NullRatio < 0.01 ? 0.10 : 0);

        return Math.Clamp(score, 0, 1);
    }

    public static BaudCandidate ToCandidate(int baudRate, DataProfile profile)
    {
        var preview = profile.SampleText.ReplaceLineEndings(" ");
        if (preview.Length > 100)
            preview = preview[..100] + "…";

        return new BaudCandidate(baudRate, profile.TotalBytes, Score(profile), profile.PrintableRatio, profile.LineCount, preview);
    }

    private static (int Lines, int CrLf, int LoneCr, int LoneLf, int MaxLine, double AverageLine) CountLines(ReadOnlySpan<byte> data)
    {
        var crlf = 0;
        var loneCr = 0;
        var loneLf = 0;
        var maxLine = 0;
        var currentLine = 0;

        for (var i = 0; i < data.Length; i++)
        {
            var b = data[i];
            if (b == (byte)'\r')
            {
                maxLine = Math.Max(maxLine, currentLine);
                currentLine = 0;
                if (i + 1 < data.Length && data[i + 1] == (byte)'\n')
                {
                    crlf++;
                    i++;
                }
                else
                {
                    loneCr++;
                }
            }
            else if (b == (byte)'\n')
            {
                maxLine = Math.Max(maxLine, currentLine);
                currentLine = 0;
                loneLf++;
            }
            else
            {
                currentLine++;
            }
        }

        var terminators = crlf + loneCr + loneLf;
        var lines = terminators + (data[^1] is not ((byte)'\r' or (byte)'\n') ? 1 : 0);
        return (lines, crlf, loneCr, loneLf, maxLine, lines > 0 ? (double)data.Length / lines : 0);
    }

    private static string DetectLineEnding(int crlf, int loneCr, int loneLf)
    {
        if (crlf > 0 && crlf >= loneLf && crlf >= loneCr)
            return "CRLF";
        if (loneLf > 0 && loneLf >= loneCr)
            return "LF";
        if (loneCr > 0)
            return "CR";
        return "Nessuno";
    }

    private static string ClassifyData(double printableRatio, bool validUtf8, double highBitRatio)
    {
        if (printableRatio >= 0.85 || (validUtf8 && printableRatio + highBitRatio >= 0.90))
            return "Testo";
        if (printableRatio <= 0.20)
            return "Binario";
        return "Misto";
    }

    private static string DetectProtocol(string text, string dataKind)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "Nessuno";

        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            return "JSON";

        if (trimmed.StartsWith("$G", StringComparison.Ordinal) || trimmed.StartsWith("$P", StringComparison.Ordinal))
            return "NMEA 0183";

        if (AtCommandRegex().IsMatch(trimmed))
            return "Comandi AT";

        if (dataKind == "Binario")
            return "Binario (possibile protocollo custom / Modbus RTU)";

        if (dataKind == "Testo")
            return "Testo generico";

        return "Sconosciuto";
    }

    private static string DecodeSample(ReadOnlySpan<byte> data)
    {
        const int max = 512;
        var slice = data[..Math.Min(data.Length, max)];
        string text;
        try
        {
            text = StrictUtf8.GetString(slice);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(slice);
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\r' or '\n' or '\t' || !char.IsControl(c))
                builder.Append(c);
            else
                builder.Append('·');
        }

        if (data.Length > max)
            builder.Append('…');

        return builder.ToString().TrimEnd();
    }

    private static bool IsValidUtf8(ReadOnlySpan<byte> data)
    {
        try
        {
            StrictUtf8.GetCharCount(data);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static string ToHex(ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder(data.Length * 3);
        for (var i = 0; i < data.Length; i++)
        {
            if (i > 0)
                builder.Append(' ');
            builder.Append(data[i].ToString("X2"));
        }
        return builder.ToString();
    }

    [GeneratedRegex(@"(?m)^AT[+A-Z0-9]?", RegexOptions.CultureInvariant)]
    private static partial Regex AtCommandRegex();
}
