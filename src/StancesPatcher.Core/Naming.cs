using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StancesPatcher.Core;

/// <summary>Readable, searchable submod names for sections that only have a priority number.</summary>
public static partial class Naming
{
    static readonly string[] TypeNames =
    [
        "Unarmed", "Sword", "Dagger", "War Axe", "Mace", "Greatsword", "Battleaxe", "Bow", "Staff", "Crossbow",
        "Warhammer", "Shield", "Alteration", "Illusion", "Destruction", "Conjuration", "Restoration", "Scroll", "Torch",
    ];

    /// <summary>True for names that say nothing: empty or only digits (dar2oar names sections by priority).</summary>
    public static bool IsNumeric(string? name) => string.IsNullOrWhiteSpace(name) || name.Trim().All(char.IsDigit);

    /// <summary>Label (numbered within its section) if there is one, else a summary of the conditions, else "Section &lt;priority&gt;".</summary>
    public static string Auto(SectionLabel? label, JsonArray conditions, int priority)
    {
        if (label is not null) return Clean(label.Numbered);
        var summary = Summary(conditions);
        return summary.Length > 0 ? Clean(summary) : $"Section {priority}";
    }

    /// <summary>Short text from the conditions, e.g. "Player, Sword, not Sneaking". Stance conditions are left out.</summary>
    public static string Summary(JsonArray conditions)
    {
        var parts = conditions.OfType<JsonObject>().Where(c => !StanceForms.References(c))
                              .Select(Describe).Where(s => s.Length > 0).Distinct().Take(4).ToList();
        return string.Join(", ", parts);
    }

    static string Describe(JsonObject c)
    {
        var name = Oar.Str(c, "condition") ?? "";
        var neg = c["negated"]?.GetValue<bool>() ?? false;
        var left = c["Left hand"]?.GetValue<bool>() ?? false;
        string text;
        switch (name)
        {
            case "OR" or "AND":
                var inner = (c["Conditions"] as JsonArray ?? []).OfType<JsonObject>().Select(Describe).Where(s => s.Length > 0).Distinct().ToList();
                text = string.Join(name == "OR" ? "/" : " + ", inner);
                break;
            case "IsEquippedType":
                var v = c["Type"]?["value"]?.GetValue<double>() ?? -1;
                text = (left ? "Left " : "") + (v >= 0 && v < TypeNames.Length ? TypeNames[(int)v] : "Other");
                break;
            case "IsActorBase":
                var actor = c["Actor base"] as JsonObject;
                var isPlayer = actor is not null && Oar.NormalizeFormId(Oar.Str(actor, "formID") ?? "") == "7"
                               && string.Equals(Oar.Str(actor, "pluginName"), "Skyrim.esm", StringComparison.OrdinalIgnoreCase);
                if (isPlayer) return neg ? "NPCs" : "Player";
                text = $"Actor {PluginStem(actor)}";
                break;
            case "IsEquipped" or "IsWorn":
                text = (left ? "Left " : "") + PluginStem(c["Form"] as JsonObject);
                break;
            case "IsEquippedHasKeyword" or "HasKeyword" or "IsWornHasKeyword":
                var kw = c["Keyword"] as JsonObject;
                text = (left ? "Left " : "") + (Oar.Str(kw ?? [], "editorID") ?? FormText(kw?["form"] as JsonObject, "keyword"));
                break;
            case "HasMagicEffect" or "HasSpell" or "HasPerk":
                text = FormText((c["Magic effect"] ?? c["Spell"] ?? c["Perk"]) as JsonObject, name == "HasMagicEffect" ? "effect" : name[3..].ToLowerInvariant());
                break;
            case "IsRace":
                text = PluginStem(c["Race"] as JsonObject) + " race";
                break;
            case "CompareValues":
                var gv = c["Value B"]?["graphVariable"] ?? c["Value A"]?["graphVariable"];
                text = gv is null ? "" : gv.GetValue<string>();
                break;
            case "IsMovementDirection":
                var d = (int)(c["Direction"]?["value"]?.GetValue<double>() ?? 0);
                text = d switch { 1 => "Forward", 2 => "Right", 3 => "Back", 4 => "Left", _ => "Standing" };
                break;
            case "Random":
                var p = c["Numeric value"]?["value"]?.GetValue<double>();
                return p is null ? "Random" : $"Random {Math.Round(p.Value * 100).ToString(CultureInfo.InvariantCulture)}%";
            default:
                // Flag conditions: IsSneaking → Sneaking, IsInCombat → In Combat.
                if (!name.StartsWith("Is") || c.Count > 3 + (neg ? 1 : 0)) return "";
                text = SplitWords(name[2..]);
                break;
        }
        if (text.Length == 0) return "";
        return neg ? $"not {text}" : text;
    }

    /// <summary>"Keytrace effect 804": plugin without extension, what it is, local form ID.</summary>
    static string FormText(JsonObject? form, string what) =>
        form is null ? what : $"{PluginStem(form)} {what} {Oar.NormalizeFormId(Oar.Str(form, "formID") ?? "")}";

    static string PluginStem(JsonObject? form) =>
        form is null ? "" : Path.GetFileNameWithoutExtension(Oar.Str(form, "pluginName") ?? "").Trim();

    static string SplitWords(string s) => WordBoundary().Replace(s, " $1");

    [GeneratedRegex("(?<=[a-z])([A-Z])")]
    private static partial Regex WordBoundary();

    /// <summary>Usable as a folder name and readable in OAR's menu.</summary>
    public static string Clean(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(ch => bad.Contains(ch) ? ' ' : ch).ToArray());
        s = Spaces().Replace(s, " ").Trim().TrimEnd('.');
        return s.Length > 80 ? s[..80].TrimEnd() : s.Length == 0 ? "Section" : s;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
