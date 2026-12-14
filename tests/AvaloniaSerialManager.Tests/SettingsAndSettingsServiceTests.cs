using System.IO.Ports;
using AvaloniaSerialManager.Models;
using AvaloniaSerialManager.Services;

namespace AvaloniaSerialManager.Tests;

public class SerialPortSettingsTests
{
    [Fact]
    public void ValidateAcceptsDefaultSettings()
    {
        var settings = new SerialPortSettings { PortName = "/dev/ttyUSB0" };

        settings.Validate();
    }

    [Theory]
    [InlineData("", 115200, 8)]
    [InlineData("COM1", 0, 8)]
    [InlineData("COM1", 115200, 4)]
    [InlineData("COM1", 115200, 9)]
    public void ValidateRejectsInvalidParameters(string port, int baudRate, int dataBits)
    {
        var settings = new SerialPortSettings { PortName = port, BaudRate = baudRate, DataBits = dataBits };

        Assert.ThrowsAny<ArgumentException>(settings.Validate);
    }

    [Fact]
    public void CloneIsIndependent()
    {
        var settings = new SerialPortSettings { PortName = "COM3", BaudRate = 9600 };
        var clone = settings.Clone();
        clone.BaudRate = 19200;

        Assert.Equal(9600, settings.BaudRate);
        Assert.Equal(19200, clone.BaudRate);
    }

    [Fact]
    public void DescribeUsesSerialShorthand()
    {
        var settings = new SerialPortSettings
        {
            PortName = "COM3",
            BaudRate = 9600,
            DataBits = 8,
            Parity = Parity.Even,
            StopBits = StopBits.One,
            Handshake = Handshake.None
        };

        Assert.Equal("COM3 · 9600 baud · 8E1 · None", settings.Describe());
    }
}

public class SettingsServiceTests
{
    [Fact]
    public void SavesAndLoadsSettings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "avaloniaserialmanager-tests-" + Guid.NewGuid());
        try
        {
            var service = new SettingsService(directory);
            var settings = new AppSettings
            {
                Connection = new SerialPortSettings
                {
                    PortName = "COM7",
                    BaudRate = 57600,
                    Parity = Parity.Even,
                    StopBits = StopBits.Two
                },
                Theme = "Dark",
                ScanSeconds = 12,
                CandidateBaudRates = [9600, 115200]
            };

            service.Save(settings);
            var loaded = service.Load();

            Assert.True(File.Exists(service.SettingsFilePath));
            Assert.Equal("COM7", loaded.Connection.PortName);
            Assert.Equal(57600, loaded.Connection.BaudRate);
            Assert.Equal(Parity.Even, loaded.Connection.Parity);
            Assert.Equal(StopBits.Two, loaded.Connection.StopBits);
            Assert.Equal("Dark", loaded.Theme);
            Assert.Equal(12, loaded.ScanSeconds);
            Assert.Equal([9600, 115200], loaded.CandidateBaudRates);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CorruptedFileFallsBackToDefaults()
    {
        var directory = Path.Combine(Path.GetTempPath(), "avaloniaserialmanager-tests-" + Guid.NewGuid());
        try
        {
            var service = new SettingsService(directory);
            Directory.CreateDirectory(directory);
            File.WriteAllText(service.SettingsFilePath, "{ this is not json");

            var loaded = service.Load();

            Assert.Equal(115200, loaded.Connection.BaudRate);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
