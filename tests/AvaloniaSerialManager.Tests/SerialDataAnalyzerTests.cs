using System.Text;
using AvaloniaSerialManager.Models;
using AvaloniaSerialManager.Services;

namespace AvaloniaSerialManager.Tests;

public class SerialDataAnalyzerTests
{
    [Fact]
    public void DetectsJsonLines()
    {
        var data = Encoding.UTF8.GetBytes("{\"device\":\"sensor\",\"value\":42}\r\n{\"device\":\"sensor\",\"value\":43}\r\n");

        var profile = SerialDataAnalyzer.Analyze(data);

        Assert.Equal("Testo", profile.DataKind);
        Assert.Equal("JSON", profile.ProtocolHint);
        Assert.Equal("CRLF", profile.LineEnding);
        Assert.Equal(2, profile.LineCount);
        Assert.Equal(2, profile.CrLfCount);
        Assert.True(profile.IsValidUtf8);
        Assert.InRange(profile.PrintableRatio, 0.99, 1.0);
        Assert.True(SerialDataAnalyzer.Score(profile) > 0.8);
    }

    [Fact]
    public void DetectsNmeaSentences()
    {
        var data = Encoding.ASCII.GetBytes("$GPGGA,123519,4807.038,N,01131.000,E,1,08,0.9,545.4,M,46.9,M,,*47\r\n");

        var profile = SerialDataAnalyzer.Analyze(data);

        Assert.Equal("NMEA 0183", profile.ProtocolHint);
        Assert.Equal("Testo", profile.DataKind);
    }

    [Fact]
    public void DetectsAtCommands()
    {
        var data = Encoding.ASCII.GetBytes("AT\r\nOK\r\n");

        var profile = SerialDataAnalyzer.Analyze(data);

        Assert.Equal("Comandi AT", profile.ProtocolHint);
        Assert.Equal(2, profile.LineCount);
    }

    [Fact]
    public void DetectsBinaryPayloads()
    {
        byte[] data = [0x00, 0x01, 0xFF, 0xFE, 0x00];

        var profile = SerialDataAnalyzer.Analyze(data);

        Assert.Equal("Binario", profile.DataKind);
        Assert.Contains("Binario", profile.ProtocolHint);
        Assert.False(profile.IsValidUtf8);
        Assert.True(profile.NullRatio > 0);
        Assert.True(SerialDataAnalyzer.Score(profile) < 0.2);
    }

    [Theory]
    [InlineData("a\r\nb\r\n", "CRLF")]
    [InlineData("a\nb\n", "LF")]
    [InlineData("a\rb\r", "CR")]
    [InlineData("abc", "Nessuno")]
    public void DetectsLineEndings(string text, string expected)
    {
        var profile = SerialDataAnalyzer.Analyze(Encoding.ASCII.GetBytes(text));

        Assert.Equal(expected, profile.LineEnding);
    }

    [Fact]
    public void CountsTrailingPartialLine()
    {
        var profile = SerialDataAnalyzer.Analyze(Encoding.ASCII.GetBytes("one\ntwo"));

        Assert.Equal(2, profile.LineCount);
        Assert.Equal(3, profile.MaxLineLength);
    }

    [Fact]
    public void AcceptsUtf8Text()
    {
        var profile = SerialDataAnalyzer.Analyze(Encoding.UTF8.GetBytes("Città: 25 °C\n"));

        Assert.True(profile.IsValidUtf8);
        Assert.Equal("Testo", profile.DataKind);
    }

    [Fact]
    public void EmptyDataProducesEmptyProfile()
    {
        var profile = SerialDataAnalyzer.Analyze(ReadOnlySpan<byte>.Empty);

        Assert.Equal(0, profile.TotalBytes);
        Assert.Equal("Nessuno", profile.LineEnding);
        Assert.Equal("Nessun dato", profile.DataKind);
        Assert.Equal(0, SerialDataAnalyzer.Score(profile));
    }

    [Fact]
    public void TextScoresHigherThanBinary()
    {
        var text = SerialDataAnalyzer.Analyze(Encoding.ASCII.GetBytes("temp=21.5\r\ntemp=21.6\r\n"));
        var binary = SerialDataAnalyzer.Analyze(new byte[] { 0x00, 0x10, 0xFF, 0x00, 0x7F });

        Assert.True(SerialDataAnalyzer.Score(text) > SerialDataAnalyzer.Score(binary));
    }
}
