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
    internal double WattsPerGearRatio { get; set; } = 65;

    /// <summary>Power adjustment in watts for each percentage point of grade.</summary>
    internal double WattsPerGradePercent { get; set; } = 20;

    /// <summary>Friendly name of the Bluetooth bike selected by the user.</summary>
    internal string? SelectedBikeName { get; set; }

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
            Console.WriteLine($"Réglages | Lecture impossible, valeurs par défaut utilisées : {error.Message}");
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
            MessageBox.Show($"Impossible d’enregistrer les réglages : {error.Message}", "Racer S Bridge");
        }
    }
}
