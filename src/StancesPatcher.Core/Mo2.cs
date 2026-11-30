namespace StancesPatcher.Core;

/// <summary>An MO2 instance's folders.</summary>
public sealed record Mo2Instance(string Name, string ModsDir, string ProfilesDir, string? OverwriteDir)
{
    public override string ToString() => $"{Name}  ({ModsDir})";
}

/// <summary>
/// Finds MO2 instances from MO2's own settings: global instances in %LOCALAPPDATA%\ModOrganizer\&lt;name&gt;\ModOrganizer.ini,
/// and a portable instance the tool itself sits in (a folder above the exe with ModOrganizer.ini or mods + profiles).
/// Only instances whose mods and profiles folders exist are returned.
/// </summary>
public static class Mo2
{
    static readonly EnumerationOptions AnyCase = new() { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true };

    public static List<Mo2Instance> Detect(string? toolDir)
    {
        var found = new List<Mo2Instance>();
        var global = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModOrganizer");
        if (Directory.Exists(global))
            foreach (var dir in Directory.EnumerateDirectories(global))
                if (FromIni(Path.Combine(dir, "ModOrganizer.ini"), Path.GetFileName(dir)) is { } i) found.Add(i);

        // Portable instance, or the tool installed as an MO2 mod (<base>\mods\<mod>\...).
        for (var dir = toolDir is null ? null : new DirectoryInfo(toolDir); dir is not null; dir = dir.Parent)
        {
            var inst = FromIni(Path.Combine(dir.FullName, "ModOrganizer.ini"), $"Portable: {dir.Name}") ?? FromBase(dir.FullName, dir.Name);
            if (inst is not null) { found.Add(inst); break; }
        }
        return found.DistinctBy(i => Path.GetFullPath(i.ModsDir).TrimEnd('\\').ToLowerInvariant()).ToList();
    }

    /// <summary>A folder the user picked: the mods folder itself (profiles/overwrite next to it) or the MO2 base folder.</summary>
    public static Mo2Instance? FromFolder(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        var full = Path.GetFullPath(folder).TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(full);
        return (parent is null ? null : FromBase(parent, Path.GetFileName(parent), modsDir: full)) ?? FromBase(full, Path.GetFileName(full));
    }

    static Mo2Instance? FromBase(string baseDir, string name, string? modsDir = null)
    {
        modsDir ??= Sub(baseDir, "mods");
        var profiles = Sub(baseDir, "profiles");
        if (modsDir is null || profiles is null || !Directory.Exists(modsDir)) return null;
        return new Mo2Instance(name, modsDir, profiles, Sub(baseDir, "overwrite"));
    }

    static Mo2Instance? FromIni(string ini, string name)
    {
        if (!File.Exists(ini)) return null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(ini))
        {
            var eq = line.IndexOf('=');
            if (eq > 0) values.TryAdd(line[..eq].Trim(), Unwrap(line[(eq + 1)..].Trim()));
        }
        var baseDir = values.GetValueOrDefault("base_directory") is { Length: > 0 } b ? b : Path.GetDirectoryName(ini)!;
        string Dir(string key, string fallback) =>
            (values.GetValueOrDefault(key) is { Length: > 0 } v ? v : $"%BASE_DIR%/{fallback}")
            .Replace("%BASE_DIR%", baseDir, StringComparison.OrdinalIgnoreCase).Replace('/', '\\');
        var mods = Dir("mod_directory", "mods");
        var profiles = Dir("profiles_directory", "profiles");
        var overwrite = Dir("overwrite_directory", "overwrite");
        if (!Directory.Exists(mods) || !Directory.Exists(profiles)) return null;
        return new Mo2Instance(name, mods, profiles, Directory.Exists(overwrite) ? overwrite : null);
    }

    /// <summary>Qt writes some values as @ByteArray(...) or in quotes.</summary>
    static string Unwrap(string v)
    {
        if (v.StartsWith("@ByteArray(") && v.EndsWith(')')) v = v[11..^1];
        return v.Trim('"');
    }

    static string? Sub(string dir, string name) =>
        Directory.Exists(dir) ? Directory.EnumerateDirectories(dir, name, AnyCase).FirstOrDefault() : null;

    /// <summary>Profiles that have a modlist.txt.</summary>
    public static List<string> Profiles(Mo2Instance inst) =>
        Directory.EnumerateDirectories(inst.ProfilesDir).Where(d => File.Exists(Path.Combine(d, "modlist.txt")))
                 .Select(Path.GetFileName).OfType<string>().ToList();
}
