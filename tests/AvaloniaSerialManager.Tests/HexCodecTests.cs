using AvaloniaSerialManager.Services;

namespace AvaloniaSerialManager.Tests;

public class HexCodecTests
{
    [Theory]
    [InlineData("01 A2 ff", new byte[] { 0x01, 0xA2, 0xFF })]
    [InlineData("0x01,0xA2,0xFF", new byte[] { 0x01, 0xA2, 0xFF })]
    [InlineData("01-A2-FF", new byte[] { 0x01, 0xA2, 0xFF })]
    [InlineData("01:A2:FF", new byte[] { 0x01, 0xA2, 0xFF })]
    public void ParsesHexWithCommonSeparators(string input, byte[] expected)
    {
        Assert.Equal(expected, HexCodec.Parse(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyInputProducesEmptyPayload(string input)
    {
        Assert.Empty(HexCodec.Parse(input));
    }

    [Theory]
    [InlineData("ABC")]
    [InlineData("GG")]
    [InlineData("01 2")]
    public void RejectsInvalidHex(string input)
    {
        Assert.Throws<FormatException>(() => HexCodec.Parse(input));
    }

    [Fact]
    public void FormatsWithRows()
    {
        var formatted = HexCodec.Format(new byte[] { 1, 2, 3, 4 }, bytesPerRow: 2);

        Assert.Equal($"01 02{Environment.NewLine}03 04", formatted);
    }
}
