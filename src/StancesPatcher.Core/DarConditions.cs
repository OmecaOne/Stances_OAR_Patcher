using System.Text;
using System.Text.Json.Nodes;

namespace StancesPatcher.Core;

public sealed class DarConversion
{
    public JsonArray Conditions { get; } = [];
    public List<string> Errors { get; } = [];
}

/// <summary>DAR _conditions.txt: stance prefix (kept as DAR) and conversion to OAR conditions.</summary>
public static partial class DarConditions
{
    /// <summary>
    /// Puts the stance check in front of the original text. Several stances become one OR group
    /// ("A OR / B AND"): in DAR an OR group runs to the next line that doesn't end in OR.
    /// </summary>
    public static string Prepend(string original, IReadOnlyCollection<Stance> stances)
    {
        var perks = stances.Distinct().OrderBy(s => s).Select(StanceForms.DarPerk).ToList();
        var body = original.Trim();
        var sb = new StringBuilder();
        for (var i = 0; i < perks.Count; i++)
        {
            var last = i == perks.Count - 1;
            sb.Append(perks[i]);
            if (!last) sb.Append(" OR");
            else if (body.Length > 0) sb.Append(" AND");
            sb.Append('\n');
        }
        if (body.Length > 0) sb.Append(body).Append('\n');
        return sb.ToString();
    }
}
