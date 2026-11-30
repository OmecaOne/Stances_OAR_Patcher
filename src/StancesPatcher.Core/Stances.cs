using System.Text.Json.Nodes;

namespace StancesPatcher.Core;

public enum Stance { High, Mid, Low }

/// <summary>Forms of "Stances - Dynamic Animation Sets" that conditions refer to.</summary>
public static class StanceForms
{
    public const string Plugin = "Stances - Dynamic Weapon Movesets SE.esp";

    // The stance perks: the state since 1.0, set by 1.5.x and 2.x, overridden by the Add-On.
    public static string PerkId(Stance s) => s switch
    {
        Stance.High => "42518",
        Stance.Mid => "42519",
        Stance.Low => "4251A",
        _ => throw new ArgumentOutOfRangeException(nameof(s)),
    };

    public static Stance? FromPerkId(string formId) => Oar.NormalizeFormId(formId) switch
    {
        "42518" => Stance.High,
        "42519" => Stance.Mid,
        "4251A" => Stance.Low,
        _ => null,
    };

    /// <summary>DAR spelling of a perk check, e.g. HasPerk("Stances - ....esp" | 0x042518).</summary>
    public static string DarPerk(Stance s) => $"HasPerk(\"{Plugin}\" | 0x0{PerkId(s)})";

    /// <summary>One HasPerk for one stance, an OR of them for several.</summary>
    public static JsonObject Condition(IReadOnlyCollection<Stance> stances)
    {
        if (stances.Count == 0)
            throw new ArgumentException("at least one stance is required", nameof(stances));
        var perks = stances.Distinct().OrderBy(s => s).Select(PerkCondition).ToList();
        return perks.Count == 1 ? perks[0] : Oar.Multi("OR", perks);
    }

    static JsonObject PerkCondition(Stance s) => new()
    {
        ["condition"] = "HasPerk",
        ["requiredVersion"] = "1.0.0.0",
        ["Perk"] = new JsonObject { ["pluginName"] = Plugin, ["formID"] = PerkId(s) },
    };

    /// <summary>True if the node (a condition or any part of it) names a form of the Stances plugin.</summary>
    public static bool References(JsonNode? node) => node switch
    {
        JsonObject o => (o["pluginName"] is JsonValue v && v.TryGetValue(out string? p)
                         && string.Equals(p, Plugin, StringComparison.OrdinalIgnoreCase))
                        || o.Any(kv => References(kv.Value)),
        JsonArray a => a.Any(References),
        _ => false,
    };

    /// <summary>The stances a condition list gates on through the perks (top level and inside OR/AND groups).</summary>
    public static SortedSet<Stance> PerksIn(JsonNode? node)
    {
        var found = new SortedSet<Stance>();
        Walk(node);
        return found;

        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    if (Oar.Str(o, "condition") == "HasPerk" && o["Perk"] is JsonObject perk
                        && string.Equals(Oar.Str(perk, "pluginName"), Plugin, StringComparison.OrdinalIgnoreCase)
                        && FromPerkId(Oar.Str(perk, "formID") ?? "") is { } s
                        && !(o["negated"]?.GetValue<bool>() ?? false))
                        found.Add(s);
                    foreach (var kv in o) Walk(kv.Value);
                    break;
                case JsonArray a:
                    foreach (var item in a) Walk(item);
                    break;
            }
        }
    }
}
