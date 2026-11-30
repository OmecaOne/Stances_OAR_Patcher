using System.Text.Json.Nodes;

namespace StancesPatcher.Core;

public enum PriorityMode
{
    /// <summary>Keep each submod's priority.</summary>
    Keep,
    /// <summary>Original + a fixed offset.</summary>
    Offset,
    /// <summary>Base + rank of the original priority: same order, packed into one band.</summary>
    Band,
}

public enum DarMode
{
    /// <summary>A named OAR submod in the patch mod that uses the DAR folder's animations; the DAR folder is disabled.</summary>
    Upgrade,
    /// <summary>Patched _conditions.txt: exact DAR text, priority stays the folder name, no name.</summary>
    KeepDar,
}

public sealed class PatchOptions
{
    public required IReadOnlyCollection<Stance> Stances { get; init; }
    public PriorityMode Mode { get; init; } = PriorityMode.Band;
    public int Offset { get; init; } = 100_000_000;
    public int BandBase { get; init; } = DefaultBandBase;
    /// <summary>Per-item priority, by <see cref="PatchItem.SourceKey"/>; wins over the mode.</summary>
    public Dictionary<string, int> Manual { get; init; } = [];
    /// <summary>Per-item name, by <see cref="PatchItem.SourceKey"/>.</summary>
    public Dictionary<string, string> ManualNames { get; init; } = [];
    /// <summary>Give sections named only by their priority a readable name (label or condition summary).</summary>
    public bool ReadableNames { get; init; } = true;
    /// <summary>Drop existing conditions on Stances forms before adding the new stance condition.</summary>
    public bool ReplaceExistingStanceConditions { get; init; } = true;
    public DarMode Dar { get; init; } = DarMode.Upgrade;

    /// <summary>Below the BYO templates (2,140,000,000+) and the int32-max tier of dodges/counters/overlays.</summary>
    public const int DefaultBandBase = 2_120_000_000;
}

public enum PatchKind { OarUserJson, DarAsOar, DarConditionsTxt }

public sealed class PatchItem
{
    public required PatchKind Kind { get; init; }
    public required string SourceKey { get; init; }
    public required string Project { get; init; }
    /// <summary>Where it comes from, e.g. "Pack/Submod" or "DAR 123456".</summary>
    public required string Source { get; init; }
    /// <summary>Name shown in OAR's menu (null for kept DAR folders: OAR shows the priority).</summary>
    public string? DisplayName { get; set; }
    public required int OriginalPriority { get; init; }
    public int NewPriority { get; set; }
    /// <summary>Main file to write, relative to the patch mod root ('/'-separated).</summary>
    public string OutputPath { get; set; } = "";
    public JsonObject? Json { get; set; }
    public string? Text { get; set; }
    /// <summary>More files this item writes (DarAsOar: the user.json that disables the DAR folder, the pack's config.json).</summary>
    public List<(string Path, JsonObject Json)> ExtraFiles { get; } = [];
    public List<string> Notes { get; } = [];
    public bool PriorityEditable => Kind != PatchKind.DarConditionsTxt;
    public bool NameEditable => Kind != PatchKind.DarConditionsTxt;

    internal JsonArray? DarConditions;
    internal DarFolder? Dar;
    internal SectionLabel? Label;
    /// <summary>Pack the name must be unique in (OAR pack, or the generated "(DAR)" pack).</summary>
    internal string PackKey = "";
    /// <summary>Name made from the conditions (may repeat, gets numbered).</summary>
    internal bool AutoSummary;
}

public sealed class PatchPlan
{
    public required IReadOnlyCollection<Stance> Stances { get; init; }
    public List<PatchItem> Items { get; } = [];
    public List<string> Warnings { get; } = [];
}

/// <summary>Another submod's priority, for the duplicate check.</summary>
public readonly record struct PriorityUse(string Project, int Priority, string Key);

public static class Planner
{
    public static PatchPlan Build(IEnumerable<OarSubmod> submods, IEnumerable<DarFolder> darFolders,
                                  PatchOptions options, IEnumerable<PriorityUse>? others = null)
    {
        var plan = new PatchPlan { Stances = options.Stances.Distinct().OrderBy(s => s).ToList() };
        var stanceCondition = StanceForms.Condition(plan.Stances);

        foreach (var sub in submods)
            plan.Items.Add(PlanOar(sub, stanceCondition, options, plan.Stances));
        foreach (var dar in darFolders)
            plan.Items.Add(PlanDar(dar, stanceCondition, options, plan.Stances));

        AssignPriorities(plan, options);
        NumberRepeatedNames(plan);
        PlaceDarSubmods(plan);
        CheckDuplicates(plan, others ?? []);
        return plan;
    }

    static PatchItem PlanOar(OarSubmod sub, JsonObject stanceCondition, PatchOptions options, IReadOnlyCollection<Stance> stances)
    {
        var item = new PatchItem
        {
            Kind = PatchKind.OarUserJson, SourceKey = sub.Key, Project = sub.Project, Source = $"{sub.Pack}/{sub.Name}",
            OriginalPriority = sub.Priority, OutputPath = $"{sub.RelativeDir}/{Oar.UserFile}", Label = sub.Label,
        };
        var json = (JsonObject)sub.Config.DeepClone();
        var kept = KeepConditions(sub.Conditions, options, item).ToList();
        json["conditions"] = new JsonArray([stanceCondition.DeepClone(), .. kept]);

        var original = Oar.Str(json, "name") ?? sub.Name;
        item.DisplayName = options.ManualNames.TryGetValue(item.SourceKey, out var manual) ? Naming.Clean(manual)
            : options.ReadableNames && Naming.IsNumeric(original) ? Naming.Auto(sub.Label, new JsonArray([.. kept.Select(k => k.DeepClone())]), sub.Priority)
            : original;
        item.PackKey = $"{sub.Project}|{sub.Pack}";
        item.AutoSummary = !options.ManualNames.ContainsKey(item.SourceKey) && options.ReadableNames
                           && Naming.IsNumeric(original) && sub.Label is null;
        json["description"] = Describe(Oar.Str(json, "description"), sub.Label, stances);
        if (sub.FromUserJson) item.Notes.Add("based on the mod's own user.json");
        if (sub.Disabled) item.Notes.Add("submod is disabled in the original; stays disabled");
        item.Json = json;
        return item;
    }

    /// <summary>Numbers names made from conditions that repeat in one pack ("Sword, Player (1)", "(2)"), by priority.</summary>
    static void NumberRepeatedNames(PatchPlan plan)
    {
        foreach (var g in plan.Items.Where(i => i.AutoSummary && i.DisplayName is not null)
                                    .GroupBy(i => (i.PackKey, i.DisplayName!.ToLowerInvariant())).Where(g => g.Count() > 1))
        {
            var n = 0;
            foreach (var item in g.OrderBy(i => i.OriginalPriority))
                item.DisplayName = Naming.Clean($"{item.DisplayName} ({++n})");
        }
        foreach (var item in plan.Items.Where(i => i.Kind == PatchKind.OarUserJson))
            item.Json!["name"] = item.DisplayName;
    }

    static PatchItem PlanDar(DarFolder dar, JsonObject stanceCondition, PatchOptions options, IReadOnlyCollection<Stance> stances)
    {
        var source = dar.IsActorBase ? $"DAR {dar.ActorPlugin}/{dar.Name}" : $"DAR {dar.Name}";
        JsonArray? converted = null;
        string? failure = null;
        if (dar.IsActorBase)
            converted = [ActorBase(dar.ActorPlugin!, dar.Name)];
        else if (options.Dar == DarMode.Upgrade)
        {
            var result = DarConditions.Convert(dar.ConditionsText ?? "");
            if (result.Errors.Count == 0) converted = result.Conditions;
            else failure = string.Join("; ", result.Errors);
        }

        if (converted is not null)
        {
            var item = new PatchItem
            {
                Kind = PatchKind.DarAsOar, SourceKey = dar.Key, Project = dar.Project, Source = source,
                OriginalPriority = dar.Priority, Dar = dar, Label = dar.Label,
            };
            var kept = KeepConditions(converted, options, item).ToList();
            item.DarConditions = new JsonArray([stanceCondition.DeepClone(), .. kept]);
            item.DisplayName = options.ManualNames.TryGetValue(item.SourceKey, out var manual) ? Naming.Clean(manual)
                : options.ReadableNames ? Naming.Auto(dar.Label, new JsonArray([.. kept.Select(k => k.DeepClone())]), dar.Priority)
                : dar.Name;
            item.Text = Describe(null, dar.Label, stances);
            item.PackKey = $"{dar.Project}|DAR";
            item.AutoSummary = !options.ManualNames.ContainsKey(item.SourceKey) && options.ReadableNames && dar.Label is null;
            item.Notes.Add("DAR → named OAR submod (uses the DAR folder's animations; the DAR folder is disabled)");
            return item;
        }

        var keep = new PatchItem
        {
            Kind = PatchKind.DarConditionsTxt, SourceKey = dar.Key, Project = dar.Project, Source = source,
            OriginalPriority = dar.Priority, OutputPath = $"{dar.RelativeDir}/_conditions.txt",
            Text = DarConditions.Prepend(dar.ConditionsText ?? "", stances),
        };
        keep.Notes.Add(failure is not null
            ? $"kept as DAR (could not convert: {failure}); priority = folder name, no name in OAR"
            : "kept as DAR; priority = folder name, no name in OAR");
        return keep;
    }

    /// <summary>
    /// DAR → OAR: a submod "&lt;name&gt;" in the pack "&lt;mod&gt; (DAR)" next to the DAR folder, pointing at the DAR folder's
    /// animations with overrideAnimationsFolder (relative to the pack folder); a user.json in the DAR folder disables it.
    /// </summary>
    static void PlaceDarSubmods(PatchPlan plan)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in plan.Items.Where(i => i.Kind == PatchKind.DarAsOar))
        {
            var dar = item.Dar!;
            var parts = dar.RelativeDir.Split('/');
            // parts[anim] = "animations", the folder that holds DynamicAnimationReplacer
            var anim = Array.FindIndex(parts, p => p.Equals("DynamicAnimationReplacer", StringComparison.OrdinalIgnoreCase)) - 1;
            var animationsDir = string.Join('/', parts[..(anim + 1)]);
            var packName = Naming.Clean($"{dar.ModName} (DAR)");
            var packDir = $"{animationsDir}/OpenAnimationReplacer/{packName}";

            var folder = item.DisplayName!;
            if (!used.Add($"{packDir}/{folder}"))
            {
                folder = Naming.Clean($"{item.DisplayName} {item.OriginalPriority}");
                used.Add($"{packDir}/{folder}");
            }
            item.OutputPath = $"{packDir}/{folder}/{Oar.ConfigFile}";
            item.Json = new JsonObject
            {
                ["name"] = item.DisplayName,
                ["description"] = item.Text,
                ["priority"] = item.NewPriority,
                ["overrideAnimationsFolder"] = "../../" + string.Join('/', parts[(anim + 1)..]),
                ["conditions"] = item.DarConditions,
            };
            item.Text = null;
            item.ExtraFiles.Add(($"{dar.RelativeDir}/{Oar.UserFile}", new JsonObject { ["priority"] = dar.Priority, ["disabled"] = true }));
            item.ExtraFiles.Add(($"{packDir}/{Oar.ConfigFile}", new JsonObject
            {
                ["name"] = packName,
                ["author"] = "",
                ["description"] = $"DAR sections of {dar.ModName} as OAR submods, made stance-exclusive by Stances OAR Patcher.",
            }));
        }
    }

    static IEnumerable<JsonNode> KeepConditions(JsonArray conditions, PatchOptions options, PatchItem item)
    {
        foreach (var c in conditions)
        {
            if (c is null) continue;
            if (StanceForms.References(c))
            {
                if (options.ReplaceExistingStanceConditions)
                {
                    item.Notes.Add($"removed existing Stances condition {Oar.Str((JsonObject)c, "condition")}");
                    continue;
                }
                item.Notes.Add("already has a Stances condition (kept, both must pass)");
            }
            yield return c.DeepClone();
        }
    }

    static JsonObject ActorBase(string plugin, string formId) => new()
    {
        ["condition"] = "IsActorBase",
        ["requiredVersion"] = "1.0.0.0",
        ["Actor base"] = new JsonObject { ["pluginName"] = plugin, ["formID"] = Oar.NormalizeFormId(formId) },
    };

    /// <summary>"[Stances: High or Mid] &lt;section label&gt; - &lt;original description&gt;", searchable in OAR's menu.</summary>
    static string Describe(string? original, SectionLabel? label, IReadOnlyCollection<Stance> stances)
    {
        var parts = new List<string> { $"[Stances: {string.Join(" or ", stances)}]" };
        if (label is not null && (original is null || !original.Contains(label.Text, StringComparison.OrdinalIgnoreCase)))
            parts.Add(label.Text);
        if (!string.IsNullOrWhiteSpace(original)) parts.Add(original.Trim());
        return string.Join(" - ", parts).Replace("] - ", "] ");
    }

    static void AssignPriorities(PatchPlan plan, PatchOptions options)
    {
        var ranks = plan.Items.Where(i => i.PriorityEditable).Select(i => i.OriginalPriority).Distinct().Order()
                        .Select((p, rank) => (p, rank)).ToDictionary(x => x.p, x => x.rank);
        foreach (var item in plan.Items)
        {
            long p = !item.PriorityEditable ? item.OriginalPriority : options.Mode switch
            {
                PriorityMode.Keep => item.OriginalPriority,
                PriorityMode.Offset => (long)item.OriginalPriority + options.Offset,
                _ => (long)options.BandBase + ranks[item.OriginalPriority],
            };
            if (options.Manual.TryGetValue(item.SourceKey, out var manual))
            {
                if (item.PriorityEditable) p = manual;
                else item.Notes.Add("priority can't change for a kept DAR folder (it is the folder name)");
            }
            if (p > int.MaxValue || p < int.MinValue)
            {
                plan.Warnings.Add($"{item.Source}: priority {p} out of range, clamped");
                p = Math.Clamp(p, int.MinValue, int.MaxValue);
            }
            item.NewPriority = (int)p;
            if (item.Json is not null) item.Json["priority"] = item.NewPriority;
        }
    }

    static void CheckDuplicates(PatchPlan plan, IEnumerable<PriorityUse> others)
    {
        var mine = plan.Items.Select(i => i.SourceKey).ToHashSet();
        var taken = others.Where(o => !mine.Contains(o.Key))
                          .ToLookup(o => (o.Project, o.Priority), o => o.Key);
        foreach (var item in plan.Items)
        {
            var clash = taken[(item.Project, item.NewPriority)].Take(3).ToList();
            if (clash.Count > 0)
                item.Notes.Add($"same priority as {string.Join(", ", clash)}");
        }
        foreach (var g in plan.Items.GroupBy(i => (i.Project, i.NewPriority)).Where(g => g.Count() > 1))
            if (g.Select(i => i.OriginalPriority).Distinct().Count() > 1)
                plan.Warnings.Add($"{g.Key.Project} priority {g.Key.NewPriority} is now shared by {g.Count()} submods that had different priorities");
    }
}
