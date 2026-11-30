using System.Text.Json;

namespace StancesPatcher.App;

/// <summary>Remembered paths, in %APPDATA%\StancesOARPatcher\settings.json.</summary>
sealed class Settings
{
    public string ModsDir { get; set; } = "";
    public string Profile { get; set; } = "";
    public bool ShowDisabled { get; set; } = true;

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StancesOARPatcher", "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
