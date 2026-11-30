using System.Text;
using System.Text.Json.Nodes;

namespace StancesPatcher.Core;

/// <summary>Writes a plan as a new MO2 mod. The original mod is never touched.</summary>
public static class Writer
{
    public const string ManifestFile = "StancesPatch.json";
    public const string ToolVersion = "1.0.0";

    public static void Write(PatchPlan plan, string sourceMod, string outRoot, bool overwrite)
    {
        if (Directory.Exists(outRoot) && Directory.EnumerateFileSystemEntries(outRoot).Any())
        {
            if (!File.Exists(Path.Combine(outRoot, ManifestFile)))
                throw new IOException($"{outRoot} exists and is not a Stances patch; choose another folder");
            if (!overwrite)
                throw new IOException($"{outRoot} already exists; allow overwriting to replace it");
            RemovePrevious(outRoot);
        }
        Directory.CreateDirectory(outRoot);

        foreach (var item in plan.Items)
        {
            var path = Path.Combine(outRoot, item.OutputPath.Replace('/', Path.DirectorySeparatorChar));
            if (item.Json is not null) Oar.Write(path, item.Json);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, item.Text!.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(false));
            }
            foreach (var (rel, json) in item.ExtraFiles)
                Oar.Write(Path.Combine(outRoot, rel.Replace('/', Path.DirectorySeparatorChar)), json);
        }

        WriteManifest(plan, sourceMod, outRoot);
    }

    /// <summary>Deletes only what the previous run wrote (MO2's meta.ini and anything else stays), then empty folders.</summary>
    static void RemovePrevious(string outRoot)
    {
        var manifest = Oar.ReadObject(Path.Combine(outRoot, ManifestFile));
        var files = (manifest["items"] as JsonArray ?? [])
            .SelectMany(n => new[] { n?["file"] }.Concat(n?["extraFiles"] as JsonArray ?? []))
            .Select(f => f?.GetValue<string>());
        foreach (var rel in files)
        {
            if (rel is null || rel.Contains("..") || Path.IsPathRooted(rel)) continue;
            var path = Path.Combine(outRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path)) File.Delete(path);
        }
        File.Delete(Path.Combine(outRoot, ManifestFile));
        foreach (var dir in Directory.EnumerateDirectories(outRoot, "*", SearchOption.AllDirectories)
                                     .OrderByDescending(d => d.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    static void WriteManifest(PatchPlan plan, string sourceMod, string outRoot)
    {
        Oar.Write(Path.Combine(outRoot, ManifestFile), new JsonObject
        {
            ["tool"] = $"Stances OAR Patcher {ToolVersion}",
            ["created"] = DateTime.UtcNow.ToString("u"),
            ["sourceMod"] = sourceMod,
            ["stances"] = new JsonArray(plan.Stances.Select(s => (JsonNode)s.ToString()).ToArray()),
            ["items"] = new JsonArray(plan.Items.Select(i => (JsonNode)new JsonObject
            {
                ["source"] = i.SourceKey,
                ["file"] = i.OutputPath,
                ["extraFiles"] = new JsonArray(i.ExtraFiles.Select(f => (JsonNode)f.Path).ToArray()),
                ["name"] = i.DisplayName,
                ["originalPriority"] = i.OriginalPriority,
                ["priority"] = i.NewPriority,
            }).ToArray()),
        });
    }
}
