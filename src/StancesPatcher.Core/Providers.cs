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

    public Providers(string modsDir, IEnumerable<string> enabledMods, string sourceMod, string? overwriteDir)
    {
        roots = enabledMods.Where(m => !m.Equals(sourceMod, StringComparison.OrdinalIgnoreCase))
                           .Select(m => (m, Path.Combine(modsDir, m)))
                           .Where(m => Directory.Exists(m.Item2))
                           .ToList();
        if (overwriteDir is not null && Directory.Exists(overwriteDir)) roots.Add((OverwriteName, overwriteDir));
    }

    public List<string> Of(string relativePath)
    {
        if (cache.TryGetValue(relativePath, out var hit)) return hit;
        var rel = relativePath.Replace('/', Path.DirectorySeparatorChar);
        return cache[relativePath] = roots.Where(r => File.Exists(Path.Combine(r.Root, rel))).Select(r => r.Name).ToList();
    }

    /// <summary>Adds a note to every item whose files another mod (not the patch itself) or Overwrite also has.</summary>
    public void Annotate(PatchPlan plan, string outModName)
    {
        foreach (var item in plan.Items)
        {
            // The pack's config.json is shared by design; the submod files and the DAR switch-off must win.
            var paths = item.ExtraFiles.Select(f => f.Path).Where(p => p.Contains("DynamicAnimationReplacer", StringComparison.OrdinalIgnoreCase))
                            .Prepend(item.OutputPath);
            foreach (var path in paths)
            {
                var hits = Of(path).Where(n => !n.Equals(outModName, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hits.Count == 0) continue;
                item.Notes.Add($"{Path.GetFileName(path)} also in {string.Join(", ", hits)}" +
                               (hits.Contains(OverwriteName) ? " (Overwrite wins over the patch: move or delete it there)"
                                                             : " (the one lower in MO2's list wins)"));
            }
        }
    }
}
