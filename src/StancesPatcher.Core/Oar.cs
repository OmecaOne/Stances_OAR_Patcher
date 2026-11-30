using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StancesPatcher.Core;

/// <summary>JSON helpers for OAR config files.</summary>
public static class Oar
{
    public const string ConfigFile = "config.json";
    public const string UserFile = "user.json";

    static readonly JsonDocumentOptions ReadOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        IndentSize = 4,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static JsonObject ReadObject(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        using var doc = JsonDocument.Parse(text, ReadOptions);
        return ToNode(doc.RootElement) as JsonObject ?? throw new InvalidDataException($"{path}: not a JSON object");
    }

    /// <summary>
    /// JsonElement → JsonNode, keeping the FIRST of duplicate keys (some shipped configs repeat a key; OAR's rapidjson
    /// FindMember also returns the first). JsonNode.Parse would throw on them.
    /// </summary>
    static JsonNode? ToNode(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var o = new JsonObject();
                foreach (var p in e.EnumerateObject())
                    if (!o.ContainsKey(p.Name)) o[p.Name] = ToNode(p.Value);
                return o;
            case JsonValueKind.Array:
                return new JsonArray(e.EnumerateArray().Select(ToNode).ToArray());
            case JsonValueKind.Null:
                return null;
            default:
                return JsonValue.Create(e.Clone());
        }
    }

    public static void Write(string path, JsonNode node)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, node.ToJsonString(WriteOptions) + "\n", new UTF8Encoding(false));
    }

    public static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    public static int? Int(JsonObject o, string key) =>
        Num(o[key]) is { } d ? (int)Math.Clamp(d, int.MinValue, int.MaxValue) : null;

    /// <summary>Any JSON number as double: parsed values and the ones built in code (decimal from the DAR converter, int, long).</summary>
    public static double? Num(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out decimal m)) return (double)m;
        if (v.TryGetValue(out long l)) return l;
        if (v.TryGetValue(out int i)) return i;
        return null;
    }

    public static JsonObject Multi(string kind, IEnumerable<JsonNode> children) => new()
    {
        ["condition"] = kind,
        ["requiredVersion"] = "1.0.0.0",
        ["Conditions"] = new JsonArray(children.ToArray()),
    };

    /// <summary>Local form ID as OAR compares it: no 0x, no leading zeros, no stray nulls, upper case.</summary>
    public static string NormalizeFormId(string id)
    {
        var s = id.Replace("\0", "").Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        s = s.TrimStart('0').ToUpperInvariant();
        return s.Length == 0 ? "0" : s;
    }
}
