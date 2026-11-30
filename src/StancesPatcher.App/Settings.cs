using System.Text.Json;

namespace StancesPatcher.App;

/// <summary>Everything the user chose last time, in %APPDATA%\StancesOARPatcher\settings.json.</summary>
sealed class Settings
{
    public string ModsDir { get; set; } = "";
    public string Profile { get; set; } = "";
    public bool ShowDisabled { get; set; } = true;
    public List<string> Stances { get; set; } = [];
    public string PriorityMode { get; set; } = "Band";
    public int OffsetValue { get; set; } = 100_000_000;
    public int BandBase { get; set; } = Core.PatchOptions.DefaultBandBase;
    public string DarMode { get; set; } = "Upgrade";
    public bool ReplaceExisting { get; set; } = true;
    public bool ReadableNames { get; set; } = true;
    public int WindowWidth { get; set; } = 1400;
    public int WindowHeight { get; set; } = 880;
    public bool Maximized { get; set; }
    public int SplitterDistance { get; set; } = 500;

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
