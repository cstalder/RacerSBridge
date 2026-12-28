using System.Text.Json;

internal sealed class BridgeSettings
{
    private static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RacerSBridge", "settings.json");

    internal double WattsPerGearRatio { get; set; } = 65;
    internal double WattsPerGradePercent { get; set; } = 20;
    internal string? SelectedBikeName { get; set; }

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
