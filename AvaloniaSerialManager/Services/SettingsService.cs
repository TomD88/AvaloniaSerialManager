using System.Text.Json;
using System.Text.Json.Serialization;

namespace AvaloniaSerialManager.Services;

public sealed class AppSettings
{
    public Models.SerialPortSettings Connection { get; set; } = new();
    public bool HexView { get; set; }
    public bool ShowTimestamps { get; set; } = true;
    public bool AutoScroll { get; set; } = true;
    public bool HexSend { get; set; }
    public string LineEnding { get; set; } = "CRLF";
    public bool ClearAfterSend { get; set; }
    public bool ShowChart { get; set; } = true;
    public bool LogToFile { get; set; } = true;
    public string Theme { get; set; } = "Default";
    public int ScanSeconds { get; set; } = 5;
    public int[] CandidateBaudRates { get; set; } =
        [300, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400];
}

/// <summary>
/// Loads and persists user preferences in the platform application-data directory.
/// Writes are atomic (temporary file + move) to avoid leaving a truncated JSON file.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() }
    };

    public SettingsService(string? appDataDirectory = null)
    {
        AppDataDirectory = appDataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AvaloniaSerialManager");
        LogsDirectory = Path.Combine(AppDataDirectory, "logs");
        SettingsFilePath = Path.Combine(AppDataDirectory, "settings.json");
    }

    public string AppDataDirectory { get; }
    public string LogsDirectory { get; }
    public string SettingsFilePath { get; }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
                return new AppSettings();

            var json = File.ReadAllText(SettingsFilePath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch (Exception)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppDataDirectory);
            var tempFile = SettingsFilePath + ".tmp";
            File.WriteAllText(tempFile, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(tempFile, SettingsFilePath, overwrite: true);
        }
        catch (Exception)
        {
            // Preferences are not critical: never crash the app because of a failed save.
        }
    }
}
