namespace StancesPatcher.Core;

/// <summary>
/// Who else provides the files a patch writes. MO2's Overwrite folder beats every mod (OAR's in-game editor saves
/// its user.json files there), so a user.json there or in another mod would hide the patch's. Results are cached
/// per path, so re-planning on every GUI change stays cheap.
/// </summary>
public sealed class Providers
{
    const string OverwriteName = "MO2 Overwrite";
    readonly List<(string Name, string Root)> roots;
    readonly Dictionary<string, List<string>> cache = new(StringComparer.OrdinalIgnoreCase);

    public Providers(string modsDir, IEnumerable<string> enabledMods, string sourceMod)
    {
        roots = enabledMods.Where(m => !m.Equals(sourceMod, StringComparison.OrdinalIgnoreCase))
                           .Select(m => (m, Path.Combine(modsDir, m)))
                           .Where(m => Directory.Exists(m.Item2))
                           .ToList();
        if (OverwriteDir(modsDir) is { } overwrite) roots.Add((OverwriteName, overwrite));
    }

    public List<string> Of(string relativePath)
    {
        if (cache.TryGetValue(relativePath, out var hit)) return hit;
        var rel = relativePath.Replace('/', Path.DirectorySeparatorChar);
        return cache[relativePath] = roots.Where(r => File.Exists(Path.Combine(r.Root, rel))).Select(r => r.Name).ToList();
    }

    /// <summary>Adds a note to every item whose output file another mod (not the patch itself) or Overwrite also has.</summary>
    public void Annotate(PatchPlan plan, string outModName)
    {
        foreach (var item in plan.Items)
        {
            var hits = Of(item.OutputPath).Where(n => !n.Equals(outModName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) continue;
            item.Notes.Add($"{Path.GetFileName(item.OutputPath)} also in {string.Join(", ", hits)}" +
                           (hits.Contains(OverwriteName) ? " (Overwrite wins over the patch: move or delete it there)"
                                                         : " (the one lower in MO2's list wins)"));
        }
    }

    /// <summary>MO2 keeps "overwrite" next to "mods" in the base folder.</summary>
    public static string? OverwriteDir(string modsDir)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(modsDir).TrimEnd('\\', '/'));
        return parent is null ? null
            : Directory.EnumerateDirectories(parent, "overwrite", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault();
    }
}
