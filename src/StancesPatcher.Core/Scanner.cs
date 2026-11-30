using System.Text.Json.Nodes;

namespace StancesPatcher.Core;

/// <summary>One OAR submod as OAR would load it (user.json wins over config.json).</summary>
public sealed class OarSubmod
{
    public required string ModName { get; init; }
    /// <summary>Folder from the mod root, '/'-separated, original casing.</summary>
    public required string RelativeDir { get; init; }
    /// <summary>Behavior project, e.g. "character" or "character/_1stperson".</summary>
    public required string Project { get; init; }
    public required string Pack { get; init; }
    public required string Name { get; init; }
    public required JsonObject Config { get; init; }
    public required bool FromUserJson { get; init; }
    public required int AnimationCount { get; init; }

    public int Priority => Oar.Int(Config, "priority") ?? 0;
    public bool Disabled => Config["disabled"]?.GetValue<bool>() ?? false;
    public JsonArray Conditions => Config["conditions"] as JsonArray ?? [];
    public SortedSet<Stance> StancePerks => StanceForms.PerksIn(Config["conditions"]);
    public bool ReferencesStances => StanceForms.References(Config["conditions"]);
    public string Key => $"{ModName}|{RelativeDir}";
    /// <summary>Section label from an empty "&lt;priority&gt;-&lt;text&gt;" folder in the same pack, if any.</summary>
    public SectionLabel? Label { get; set; }
}

/// <summary>A legacy DAR folder: _CustomConditions/&lt;priority&gt; or &lt;Plugin&gt;/&lt;FormID&gt;.</summary>
public sealed class DarFolder
{
    public required string ModName { get; init; }
    public required string RelativeDir { get; init; }
    public required string Project { get; init; }
    /// <summary>The folder name: priority for _CustomConditions, form ID for actor-base folders.</summary>
    public required string Name { get; init; }
    public required bool IsActorBase { get; init; }
    /// <summary>Plugin of an actor-base folder.</summary>
    public string? ActorPlugin { get; init; }
    /// <summary>_conditions.txt text; null for actor-base folders.</summary>
    public string? ConditionsText { get; init; }
    public required int AnimationCount { get; init; }

    public int Priority => IsActorBase ? 0 : int.TryParse(Name, out var p) ? p : 0;
    public string Key => $"{ModName}|{RelativeDir}";
    public SectionLabel? Label { get; set; }
}

/// <summary>Label text for a section; Index/Count number the sections that share one label (1-based).</summary>
public sealed record SectionLabel(string Text, int Index, int Count)
{
    public string Numbered => Count > 1 ? $"{Text} ({Index})" : Text;
}

public sealed class ModScan
{
    public required string ModName { get; init; }
    public required string Root { get; init; }
    public List<OarSubmod> Submods { get; } = [];
    public List<DarFolder> DarFolders { get; } = [];
    public List<string> Errors { get; } = [];
    /// <summary>Empty label folders: container folder (pack or _CustomConditions, relative) → (priority, text).</summary>
    public Dictionary<string, List<(int Priority, string Text)>> Labels { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool HasAnimations => Submods.Count > 0 || DarFolders.Count > 0;
}

public static class Scanner
{
    static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        AttributesToSkip = System.IO.FileAttributes.ReparsePoint,
    };

    static readonly EnumerationOptions Flat = new()
    {
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
    };

    /// <summary>One level of the meshes walk; same attribute handling as <see cref="Recursive"/>.</summary>
    static readonly EnumerationOptions Walk = new()
    {
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        AttributesToSkip = System.IO.FileAttributes.ReparsePoint,
    };

    public static ModScan ScanMod(string root, string? modName = null)
    {
        var scan = new ModScan { ModName = modName ?? Path.GetFileName(root.TrimEnd('\\', '/')), Root = root };
        var meshes = Directory.EnumerateDirectories(root, "meshes", Flat).FirstOrDefault();
        if (meshes is null) return scan;
        // Breadth-first like a recursive enumeration, but OAR/DAR folders are handed to their scanner and not walked again here.
        var queue = new Queue<string>([meshes]);
        while (queue.TryDequeue(out var parent))
        {
            var inAnimations = Path.GetFileName(parent).Equals("animations", StringComparison.OrdinalIgnoreCase);
            foreach (var dir in Directory.EnumerateDirectories(parent, "*", Walk))
            {
                var name = Path.GetFileName(dir);
                if (inAnimations && name.Equals("OpenAnimationReplacer", StringComparison.OrdinalIgnoreCase))
                    ScanOar(scan, dir);
                else if (inAnimations && name.Equals("DynamicAnimationReplacer", StringComparison.OrdinalIgnoreCase))
                    ScanDar(scan, dir);
                else
                    queue.Enqueue(dir);
            }
        }
        AssignLabels(scan);
        return scan;
    }

    static readonly System.Text.RegularExpressions.Regex LabelName = new(@"^(\d+)\s*[-_ ]+\s*(.*\S)\s*$");

    /// <summary>
    /// An empty folder named "&lt;priority&gt;-&lt;text&gt;" (no files at all) is a label some DAR/OAR movesets use as a
    /// separator: it names the section with that priority, or else every section above it up to the next label.
    /// </summary>
    static bool TryLabel(ModScan scan, string container, string dir)
    {
        var m = LabelName.Match(Path.GetFileName(dir));
        if (!m.Success || Directory.EnumerateFiles(dir, "*", Recursive).Any()) return false;
        var key = Rel(scan.Root, container);
        if (!scan.Labels.TryGetValue(key, out var list)) scan.Labels[key] = list = [];
        if (int.TryParse(m.Groups[1].Value, out var p)) list.Add((p, m.Groups[2].Value.Trim(' ', '-', '_')));
        return true;
    }

    static void AssignLabels(ModScan scan)
    {
        var items = scan.Submods.Select(s => (Container: Parent(s.RelativeDir), s.Priority, Set: (Action<SectionLabel>)(l => s.Label = l)))
            .Concat(scan.DarFolders.Where(d => !d.IsActorBase)
                        .Select(d => (Container: Parent(d.RelativeDir), d.Priority, Set: (Action<SectionLabel>)(l => d.Label = l))));
        foreach (var group in items.GroupBy(i => i.Container, StringComparer.OrdinalIgnoreCase))
        {
            if (!scan.Labels.TryGetValue(group.Key, out var labels) || labels.Count == 0) continue;
            var byPrio = labels.GroupBy(l => l.Priority).ToDictionary(g => g.Key, g => g.First().Text);
            var starts = byPrio.Keys.Order().ToList();
            var assigned = new List<(int Start, int Priority, Action<SectionLabel> Set)>();
            foreach (var item in group)
            {
                if (byPrio.ContainsKey(item.Priority)) { assigned.Add((item.Priority, item.Priority, item.Set)); continue; }
                var below = starts.LastOrDefault(p => p < item.Priority, int.MinValue);
                if (below != int.MinValue) assigned.Add((below, item.Priority, item.Set));
            }
            foreach (var section in assigned.GroupBy(a => a.Start))
            {
                var ordered = section.OrderBy(a => a.Priority).ToList();
                for (var i = 0; i < ordered.Count; i++)
                    ordered[i].Set(new SectionLabel(byPrio[section.Key], i + 1, ordered.Count));
            }
        }
    }

    static string Parent(string rel) => rel.Contains('/') ? rel[..rel.LastIndexOf('/')] : "";

    static void ScanOar(ModScan scan, string oarDir)
    {
        var project = ProjectOf(scan.Root, oarDir);
        foreach (var packDir in Directory.EnumerateDirectories(oarDir))
        {
            foreach (var subDir in Directory.EnumerateDirectories(packDir))
            {
                if (TryLabel(scan, packDir, subDir)) continue;
                var user = Path.Combine(subDir, Oar.UserFile);
                var author = Path.Combine(subDir, Oar.ConfigFile);
                var fromUser = File.Exists(user);
                if (!fromUser && !File.Exists(author)) continue;
                try
                {
                    scan.Submods.Add(new OarSubmod
                    {
                        ModName = scan.ModName,
                        RelativeDir = Rel(scan.Root, subDir),
                        Project = project,
                        Pack = Path.GetFileName(packDir),
                        Name = Path.GetFileName(subDir),
                        Config = Oar.ReadObject(fromUser ? user : author),
                        FromUserJson = fromUser,
                        AnimationCount = CountHkx(subDir),
                    });
                }
                catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException)
                {
                    scan.Errors.Add($"{Rel(scan.Root, subDir)}: {e.Message}");
                }
            }
        }
    }

    static void ScanDar(ModScan scan, string darDir)
    {
        var project = ProjectOf(scan.Root, darDir);
        foreach (var top in Directory.EnumerateDirectories(darDir))
        {
            var topName = Path.GetFileName(top);
            if (topName.Equals("_CustomConditions", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var dir in Directory.EnumerateDirectories(top))
                {
                    if (TryLabel(scan, top, dir)) continue;
                    var cond = Directory.EnumerateFiles(dir, "_conditions.txt", Flat).FirstOrDefault();
                    if (cond is null || !int.TryParse(Path.GetFileName(dir), out _)) continue;
                    scan.DarFolders.Add(new DarFolder
                    {
                        ModName = scan.ModName, RelativeDir = Rel(scan.Root, dir), Project = project,
                        Name = Path.GetFileName(dir), IsActorBase = false,
                        ConditionsText = File.ReadAllText(cond), AnimationCount = CountHkx(dir),
                    });
                }
            }
            else if (Path.GetExtension(topName).ToLowerInvariant() is ".esp" or ".esm" or ".esl")
            {
                foreach (var dir in Directory.EnumerateDirectories(top))
                    scan.DarFolders.Add(new DarFolder
                    {
                        ModName = scan.ModName, RelativeDir = Rel(scan.Root, dir), Project = project,
                        Name = Path.GetFileName(dir), IsActorBase = true, ActorPlugin = topName,
                        AnimationCount = CountHkx(dir),
                    });
            }
        }
    }

    /// <summary>"meshes/actors/&lt;project&gt;/animations/..." → project ("character", "character/_1stperson").</summary>
    static string ProjectOf(string root, string replacerDir)
    {
        var parts = Rel(root, Path.GetDirectoryName(replacerDir)!).Split('/');
        var actors = Array.FindIndex(parts, p => p.Equals("actors", StringComparison.OrdinalIgnoreCase));
        return actors < 0 ? "?" : string.Join('/', parts[(actors + 1)..^1]).ToLowerInvariant();
    }

    static int CountHkx(string dir) => Directory.EnumerateFiles(dir, "*.hkx", Recursive).Count();

    public static string Rel(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}

/// <summary>An MO2 profile's mod list (modlist.txt: first line = highest priority).</summary>
public static class ModList
{
    /// <summary>Enabled mods, lowest priority first (the order MO2 stacks them).</summary>
    public static List<string> Enabled(string profileDir) => All(profileDir).Where(m => m.Enabled).Select(m => m.Name).ToList();

    /// <summary>Every managed mod of the profile with its state, lowest priority first.</summary>
    public static List<(string Name, bool Enabled)> All(string profileDir) =>
        File.ReadAllLines(Path.Combine(profileDir, "modlist.txt"))
            .Where(l => l.StartsWith('+') || l.StartsWith('-'))
            .Select(l => (Name: l[1..].Trim(), Enabled: l[0] == '+'))
            .Where(m => !m.Name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
            .Reverse()
            .ToList();
}
