using System.Text.Json;

/// <summary>
/// Stores user preferences for the Racer S Bridge application.
/// </summary>
internal sealed class BridgeSettings
{
    /// <summary>Path to the JSON settings file in the current user's local application data folder.</summary>
    private static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RacerSBridge", "settings.json");

    /// <summary>Power adjustment in watts for each unit of gear ratio above the baseline.</summary>
    public double WattsPerGearRatio { get; set; } = 65;

    /// <summary>Power adjustment in watts for each percentage point of grade.</summary>
    public double WattsPerGradePercent { get; set; } = 20;

    /// <summary>Friendly name of the Bluetooth bike selected by the user.</summary>
    public string? SelectedBikeName { get; set; }

    /// <summary>Content fingerprint of the notice accepted by this Windows user.</summary>
    public string? AcceptedDisclaimerVersion { get; set; }

    /// <summary>UTC time of the most recent acceptance.</summary>
    public DateTimeOffset? DisclaimerAcceptedAtUtc { get; set; }

    /// <summary>Loads settings from disk, or returns defaults if the file is missing or unreadable.</summary>
    internal static BridgeSettings Load()
    {
        try
        {
            if (File.Exists(PathName))
                return JsonSerializer.Deserialize<BridgeSettings>(File.ReadAllText(PathName)) ?? new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"Settings | Could not read settings, using defaults: {error.Message}");
        }
        return new();
    }

    /// <summary>Persists the current settings as formatted JSON.</summary>
    internal void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            File.WriteAllText(PathName, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Could not save settings: {error.Message}", "Racer S Bridge");
        }
    }
}
