using StancesPatcher.Core;

// Command-line front end: list / show / patch. The GUI uses the same core.
return Cli.Run(args);

static class Cli
{
    const string Usage = """
        Stances OAR Patcher
          list  --mods <MODS dir> --profile <profile dir>        installed movesets (OAR/DAR) and their stance state
          show  --mods <MODS dir> --mod <name>                   submods with priorities and stance state
          dar-check --mods <MODS dir> [--out <dir>]              try the DAR conversion on every DAR folder
          patch --mods <MODS dir> --mod <name> --stance High[,Mid,Low]
                [--only <submod path part>]...                   patch only submods whose path contains this text
                [--priority keep | offset:<n> | band:<base>]     default band:2120000000
                [--set <submod path part>=<priority>]...         priority per submod
                [--profile <dir>]                                check priorities against every enabled mod
                [--keep-dar] [--keep-existing] [--out <dir>] [--overwrite] [--dry-run]
        """;

    public static int Run(string[] args)
    {
        if (args.Length == 0) { Console.WriteLine(Usage); return 1; }
        try
        {
            var a = new Args(args[1..]);
            return args[0] switch
            {
                "list" => List(a),
                "show" => Show(a),
                "patch" => Patch(a),
                "dar-check" => DarCheck(a),
                _ => Fail($"unknown command {args[0]}\n{Usage}"),
            };
        }
        catch (Exception e) when (e is ArgumentException or IOException or FormatException)
        {
            return Fail(e.Message);
        }
    }

    static int List(Args a)
    {
        var mods = a.Required("mods");
        foreach (var name in ModList.Enabled(a.Required("profile")))
        {
            var dir = Path.Combine(mods, name);
            if (!Directory.Exists(dir)) continue;
            var scan = Scanner.ScanMod(dir, name);
            if (!scan.HasAnimations) continue;
            var gated = scan.Submods.Count(s => s.StancePerks.Count > 0);
            Console.WriteLine($"{name}: {scan.Submods.Count} OAR submods ({gated} stance-gated), {scan.DarFolders.Count} DAR folders");
        }
        return 0;
    }

    static int Show(Args a)
    {
        var scan = ScanOne(a);
        foreach (var s in scan.Submods.OrderBy(s => s.Project).ThenBy(s => s.Pack).ThenByDescending(s => s.Priority))
            Console.WriteLine($"OAR {s.Project,-22} {s.Priority,11}  {Stances(s.StancePerks),-14} {s.Pack}/{s.Name}" +
                              $"  ({s.AnimationCount} hkx{(s.FromUserJson ? ", user.json" : "")}{(s.Disabled ? ", disabled" : "")})");
        foreach (var d in scan.DarFolders)
            Console.WriteLine($"DAR {d.Project,-22} {d.Priority,11}  {"",-14} {d.RelativeDir[(d.RelativeDir.IndexOf("DynamicAnimationReplacer/") + 25)..]}  ({d.AnimationCount} hkx)");
        foreach (var e in scan.Errors) Console.WriteLine($"ERROR {e}");
        return 0;
    }

    static int Patch(Args a)
    {
        var scan = ScanOne(a);
        var stances = a.Required("stance").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                       .Select(s => Enum.Parse<Stance>(s, ignoreCase: true)).ToList();
        var only = a.All("only");
        bool Selected(string rel) => only.Count == 0 || only.Any(o => rel.Contains(o, StringComparison.OrdinalIgnoreCase));
        var submods = scan.Submods.Where(s => Selected(s.RelativeDir)).ToList();
        var dars = scan.DarFolders.Where(d => Selected(d.RelativeDir)).ToList();
        if (submods.Count + dars.Count == 0) return Fail("nothing selected");

        var (mode, value) = ParsePriority(a.Optional("priority") ?? $"band:{PatchOptions.DefaultBandBase}");
        var manual = new Dictionary<string, int>();
        foreach (var set in a.All("set"))
        {
            var (part, prio) = (set[..set.LastIndexOf('=')], int.Parse(set[(set.LastIndexOf('=') + 1)..]));
            foreach (var key in submods.Select(s => (s.Key, s.RelativeDir)).Concat(dars.Select(d => (d.Key, d.RelativeDir)))
                                       .Where(x => x.RelativeDir.Contains(part, StringComparison.OrdinalIgnoreCase)))
                manual[key.Key] = prio;
        }
        var options = new PatchOptions
        {
            Stances = stances, Mode = mode,
            Offset = mode == PriorityMode.Offset ? value : 0,
            BandBase = mode == PriorityMode.Band ? value : PatchOptions.DefaultBandBase,
            Manual = manual,
            ReplaceExistingStanceConditions = !a.Flag("keep-existing"),
            Dar = a.Flag("keep-dar") ? DarMode.KeepDar : DarMode.Upgrade,
        };

        var others = a.Optional("profile") is { } profile ? AllPriorities(a.Required("mods"), profile) : null;
        var plan = Planner.Build(submods, dars, options, others);
        var outDir = a.Optional("out") ?? Path.Combine(a.Required("mods"), $"Stances Patch - {scan.ModName} ({string.Join(", ", plan.Stances)})");
        if (a.Optional("profile") is { } profileDir)
            new Providers(a.Required("mods"), ModList.Enabled(profileDir), scan.ModName, Mo2.FromFolder(a.Required("mods"))?.OverwriteDir).Annotate(plan, Path.GetFileName(outDir));

        foreach (var i in plan.Items)
            Console.WriteLine($"{i.Kind,-16} {i.Project,-22} {i.OriginalPriority,11} -> {i.NewPriority,11}  {i.Source}{(i.DisplayName is { } n ? $"  →  \"{n}\"" : "")}" +
                              (i.Notes.Count > 0 ? $"\n{"",17}- {string.Join($"\n{"",17}- ", i.Notes)}" : ""));
        foreach (var w in plan.Warnings) Console.WriteLine($"WARNING {w}");

        if (a.Flag("dry-run")) { Console.WriteLine($"dry run: would write {plan.Items.Count} files to {outDir}"); return 0; }
        Writer.Write(plan, scan.ModName, outDir, a.Flag("overwrite"));
        Console.WriteLine($"wrote {plan.Items.Count} files to {outDir}");
        return 0;
    }

    /// <summary>Tries the DAR → OAR conversion on every DAR folder of every mod in the folder.</summary>
    static int DarCheck(Args a)
    {
        int ok = 0, failed = 0, actorBase = 0;
        var reasons = new Dictionary<string, int>();
        var examples = new List<string>();
        foreach (var dir in Directory.EnumerateDirectories(a.Required("mods")))
        {
            foreach (var d in Scanner.ScanMod(dir).DarFolders)
            {
                if (d.IsActorBase) { actorBase++; continue; }
                var r = DarConditions.Convert(d.ConditionsText ?? "");
                if (a.Optional("out") is { } outDir)
                    Oar.Write(Path.Combine(outDir, d.ModName, d.RelativeDir, "conditions.json"),
                              new System.Text.Json.Nodes.JsonObject { ["conditions"] = r.Conditions.DeepClone(), ["errors"] = r.Errors.Count });
                if (r.Errors.Count == 0) { ok++; continue; }
                failed++;
                foreach (var e in r.Errors)
                {
                    var reason = System.Text.RegularExpressions.Regex.Replace(e, @"^line \d+: ", "");
                    reason = reason.Length > 70 ? reason[..70] : reason;
                    reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
                }
                if (examples.Count < 10) examples.Add($"{d.Key}: {r.Errors[0]}");
            }
        }
        Console.WriteLine($"converted {ok}, kept as DAR {failed}, actor-base folders {actorBase}");
        foreach (var (reason, n) in reasons.OrderByDescending(x => x.Value).Take(15)) Console.WriteLine($"{n,6}  {reason}");
        foreach (var e in examples) Console.WriteLine($"  e.g. {e}");
        return 0;
    }

    static ModScan ScanOne(Args a)
    {
        var name = a.Required("mod");
        var dir = Path.Combine(a.Required("mods"), name);
        if (!Directory.Exists(dir)) throw new ArgumentException($"mod folder not found: {dir}");
        return Scanner.ScanMod(dir, name);
    }

    static List<PriorityUse> AllPriorities(string mods, string profile)
    {
        var uses = new List<PriorityUse>();
        foreach (var name in ModList.Enabled(profile))
        {
            var dir = Path.Combine(mods, name);
            if (!Directory.Exists(dir)) continue;
            var scan = Scanner.ScanMod(dir, name);
            uses.AddRange(scan.Submods.Where(s => !s.Disabled).Select(s => new PriorityUse(s.Project, s.Priority, s.Key)));
            uses.AddRange(scan.DarFolders.Select(d => new PriorityUse(d.Project, d.Priority, d.Key)));
        }
        return uses;
    }

    static (PriorityMode, int) ParsePriority(string s)
    {
        if (s.Equals("keep", StringComparison.OrdinalIgnoreCase)) return (PriorityMode.Keep, 0);
        var parts = s.Split(':', 2);
        var mode = Enum.Parse<PriorityMode>(parts[0], ignoreCase: true);
        return (mode, int.Parse(parts[1]));
    }

    static string Stances(SortedSet<Stance> s) => s.Count == 0 ? "-" : string.Join("/", s);

    static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    /// <summary>--key value pairs, repeatable keys, and bare --flags.</summary>
    sealed class Args
    {
        readonly List<(string Key, string? Value)> items = [];

        public Args(string[] args)
        {
            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--")) throw new ArgumentException($"unexpected argument {args[i]}");
                var key = args[i][2..];
                var value = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null;
                items.Add((key, value));
            }
        }

        public string? Optional(string key) => items.LastOrDefault(x => x.Key == key).Value;
        public string Required(string key) => Optional(key) ?? throw new ArgumentException($"--{key} is required");
        public List<string> All(string key) => items.Where(x => x.Key == key && x.Value is not null).Select(x => x.Value!).ToList();
        public bool Flag(string key) => items.Any(x => x.Key == key);
    }
}
