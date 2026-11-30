using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StancesPatcher.Core;

/// <summary>
/// DAR _conditions.txt → OAR conditions. Grouping as OAR reads the file: a run of lines ending in OR plus
/// the next condition line form one OR group; groups and other lines are ANDed. Function names and JSON
/// keys follow SARDONYX's dar-to-oar converter (MIT OR Apache-2.0).
/// </summary>
public static partial class DarConditions
{
    public static DarConversion Convert(string text)
    {
        var result = new DarConversion();
        List<JsonNode>? group = null;
        var lineNo = 0;
        foreach (var raw in text.Replace("﻿", "").Split('\n'))
        {
            lineNo++;
            var line = StripComment(raw).Trim();
            if (line.Length == 0) continue;
            var m = LinePattern().Match(line);
            if (!m.Success)
            {
                result.Errors.Add($"line {lineNo}: can't read '{line}'");
                continue;
            }
            var op = m.Groups["op"].Value.ToUpperInvariant();
            JsonObject condition;
            try
            {
                condition = Build(m.Groups["fn"].Value, SplitArgs(m.Groups["args"].Value), m.Groups["not"].Success);
            }
            catch (FormatException e)
            {
                result.Errors.Add($"line {lineNo}: {e.Message}");
                continue;
            }
            if (op == "OR")
                (group ??= []).Add(condition);
            else if (group is not null)
            {
                group.Add(condition);
                result.Conditions.Add(Oar.Multi("OR", group));
                group = null;
            }
            else
                result.Conditions.Add(condition);
        }
        if (group is not null) result.Conditions.Add(Oar.Multi("OR", group));
        return result;
    }

    static string StripComment(string line)
    {
        var inQuote = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuote = !inQuote;
            else if (line[i] == ';' && !inQuote) return line[..i];
        }
        return line;
    }

    [GeneratedRegex(@"^(?<not>NOT\s+)?(?<fn>[A-Za-z_][A-Za-z0-9_]*)\s*(\((?<args>.*)\))?\s*(?<op>AND|OR)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LinePattern();

    static List<string> SplitArgs(string args)
    {
        var list = new List<string>();
        if (args.Trim().Length == 0) return list;
        var inQuote = false;
        var start = 0;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == '"') inQuote = !inQuote;
            else if (args[i] == ',' && !inQuote)
            {
                list.Add(args[start..i].Trim());
                start = i + 1;
            }
        }
        list.Add(args[start..].Trim());
        return list;
    }

    // --- argument shapes ----------------------------------------------------------------------

    [GeneratedRegex(@"^""(?<plugin>[^""]+)""\s*\|\s*(?<id>\S+)$")]
    private static partial Regex PluginPattern();

    static bool IsPlugin(string arg) => PluginPattern().IsMatch(arg);

    /// <summary>"File.esp" | 0x00ABCD → { pluginName, formID } (local hex, no leading zeros).</summary>
    static JsonObject Plugin(string arg)
    {
        var m = PluginPattern().Match(arg);
        if (!m.Success) throw new FormatException($"expected \"Plugin.esp\" | FormID, got '{arg}'");
        return new JsonObject { ["pluginName"] = m.Groups["plugin"].Value, ["formID"] = FormId(m.Groups["id"].Value) };
    }

    static string FormId(string id)
    {
        if (id.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!ulong.TryParse(id[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
                throw new FormatException($"bad form ID '{id}'");
            return hex.ToString("X");
        }
        // Without 0x the base is a guess: dar2oar reads "00807" as decimal (= 0x327, another form), authors mean hex.
        // Such folders stay DAR so OAR reads them as it always has.
        throw new FormatException($"form ID '{id}' without 0x (kept as DAR)");
    }

    static double Number(string arg)
    {
        if (arg.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && ulong.TryParse(arg[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return hex;
        if (double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        throw new FormatException($"expected a number, got '{arg}'");
    }

    /// <summary>{ "value": n } with a decimal point (1.0, not 1), as OAR and its editor write numbers.</summary>
    static JsonObject Value(double v) => new() { ["value"] = Decimal(v) };

    static decimal Decimal(double v)
    {
        var d = (decimal)v;
        return d == Math.Truncate(d) ? d + 0.0m : d;
    }
    static JsonObject FormValue(string arg) => new() { ["form"] = Plugin(arg) };
    /// <summary>A number, or a global variable given as a plugin argument.</summary>
    static JsonObject NumberOrGlobal(string arg) => IsPlugin(arg) ? FormValue(arg) : Value(Number(arg));
    static JsonObject ActorValue(string arg, string type) => new() { ["actorValue"] = (long)Number(arg), ["actorValueType"] = type };

    // --- function table -------------------------------------------------------------------------

    static JsonObject Build(string fn, List<string> args, bool negated)
    {
        var name = fn.ToLowerInvariant();
        var c = new JsonObject();

        void Head(string condition)
        {
            c["condition"] = condition;
            c["requiredVersion"] = "1.0.0.0";
            if (negated) c["negated"] = true;
        }

        string Arg(int i) => i < args.Count ? args[i] : throw new FormatException($"{fn}: missing argument {i + 1}");

        void Form(string condition, string key) { Head(condition); c[key] = Plugin(Arg(0)); }
        void Keyword(string condition, string key) { Head(condition); c[key] = FormValue(Arg(0)); }

        void Compare(string comparison, string avType)
        {
            Head("CompareValues");
            if (IsPlugin(Arg(0)))
            {
                c["Value A"] = FormValue(Arg(0));
                c["Comparison"] = comparison;
                c["Value B"] = ActorValue(Arg(1), avType);
            }
            else
            {
                c["Value A"] = ActorValue(Arg(0), avType);
                c["Comparison"] = comparison;
                c["Value B"] = NumberOrGlobal(Arg(1));
            }
        }

        void FactionRank(string comparison)
        {
            Head("FactionRank");
            var (faction, rank) = IsPlugin(Arg(0)) ? (Arg(0), Arg(1)) : (Arg(1), Arg(0));
            c["Faction"] = Plugin(faction);
            c["Comparison"] = comparison;
            c["Numeric value"] = NumberOrGlobal(rank);
        }

        void Equipped(bool left) { Head("IsEquipped"); c["Form"] = Plugin(Arg(0)); c["Left hand"] = left; }

        void EquippedType(bool left)
        {
            var t = Math.Floor(Number(Arg(0)));
            if (t is < -1 or > 18) throw new FormatException($"{fn}: weapon type {Arg(0)} out of range");
            Head("IsEquippedType");
            c["Type"] = Value(t);
            c["Left hand"] = left;
        }

        void EquippedKeyword(bool left) { Head("IsEquippedHasKeyword"); c["Keyword"] = FormValue(Arg(0)); c["Left hand"] = left; }

        switch (name)
        {
            case "currentgametimelessthan": Head("CurrentGameTime"); c["Comparison"] = "<"; c["Numeric value"] = Value(Number(Arg(0))); break;
            case "currentweather": Form("CurrentWeather", "Weather"); break;
            case "isclass": Form("IsClass", "Class"); break;
            case "iscombatstyle": Form("IsCombatStyle", "Combat style"); break;
            case "isactorvalueequalto": Compare("==", "Value"); break;
            case "isactorvaluelessthan": Compare("<", "Value"); break;
            case "isactorvaluebaselessthan": Compare("<", "Base"); break;
            case "isactorvaluemaxequalto": Compare("==", "Max"); break;
            case "isactorvaluemaxlessthan": Compare("<", "Max"); break;
            case "isactorvaluepercentageequalto": Compare("==", "Percentage"); break;
            case "isactorvaluepercentagelessthan": Compare("<", "Percentage"); break;
            case "isactorbase": Form("IsActorBase", "Actor base"); break;
            case "isequippedright": Equipped(false); break;
            case "isequippedleft": Equipped(true); break;
            case "isequippedrighttype": EquippedType(false); break;
            case "isequippedlefttype": EquippedType(true); break;
            case "isequippedrighthaskeyword": EquippedKeyword(false); break;
            case "isequippedlefthaskeyword": EquippedKeyword(true); break;
            case "isequippedshout": Form("IsEquippedShout", "Shout"); break;
            case "isinfaction": Form("IsInFaction", "Faction"); break;
            case "isfactionrankequalto": FactionRank("=="); break;
            case "isfactionranklessthan": FactionRank("<"); break;
            case "isinlocation": Form("IsInLocation", "Location"); break;
            case "islevellessthan": Head("Level"); c["Comparison"] = "<"; c["Numeric value"] = Value(Number(Arg(0))); break;
            case "isparentcell": Form("IsParentCell", "Cell"); break;
            case "ismovementdirection":
            {
                var d = Math.Floor(Number(Arg(0)));
                if (d is < 0 or > 4) throw new FormatException($"{fn}: direction {Arg(0)} out of range");
                Head("IsMovementDirection");
                c["Direction"] = Value(d);
                break;
            }
            case "israce": Form("IsRace", "Race"); break;
            case "isvoicetype": Form("IsVoiceType", "Voice type"); break;
            case "isworldspace": Form("IsWorldSpace", "WorldSpace"); break;
            case "isworn": Form("IsWorn", "Form"); break;
            case "iswornhaskeyword": Keyword("IsWornHasKeyword", "Keyword"); break;
            case "haskeyword": Keyword("HasKeyword", "Keyword"); break;
            case "hasperk": Form("HasPerk", "Perk"); break;
            case "hasspell": Form("HasSpell", "Spell"); break;
            case "hasmagiceffect": Form("HasMagicEffect", "Magic effect"); c["Active effects only"] = false; break;
            case "hasmagiceffectwithkeyword": Keyword("HasMagicEffectWithKeyword", "Keyword"); c["Active effects only"] = false; break;
            case "hasreftype": Keyword("HasRefType", "Location ref type"); break;
            case "random":
                // OAR 2.3+ shape (as in shipped configs); DAR Random(x) passes when a 0..1 roll is <= x.
                c["condition"] = "Random";
                c["requiredVersion"] = "2.3.0.0";
                if (negated) c["negated"] = true;
                c["State"] = new JsonObject { ["scope"] = "Local", ["shouldResetOnLoopOrEcho"] = false };
                c["Minimum random value"] = Value(0);
                c["Maximum random value"] = Value(1);
                c["Comparison"] = "<=";
                c["Numeric value"] = Value(Number(Arg(0)));
                break;
            case "valueequalto": Head("CompareValues"); c["Value A"] = NumberOrGlobal(Arg(0)); c["Comparison"] = "=="; c["Value B"] = NumberOrGlobal(Arg(1)); break;
            case "valuelessthan": Head("CompareValues"); c["Value A"] = NumberOrGlobal(Arg(0)); c["Comparison"] = "<"; c["Value B"] = NumberOrGlobal(Arg(1)); break;
            case "isfemale": Head("IsFemale"); break;
            case "ischild": Head("IsChild"); break;
            case "isplayerteammate": Head("IsPlayerTeammate"); break;
            case "isininterior": Head("IsInInterior"); break;
            case "isunique": Head("IsUnique"); break;
            case "isattacking": Head("IsAttacking"); break;
            case "isrunning": Head("IsRunning"); break;
            case "issneaking": Head("IsSneaking"); break;
            case "issprinting": Head("IsSprinting"); break;
            case "isinair": Head("IsInAir"); break;
            case "isincombat": Head("IsInCombat"); break;
            case "isweapondrawn": Head("IsWeaponDrawn"); break;
            default: throw new FormatException($"unknown DAR function {fn}");
        }
        return c;
    }
}
