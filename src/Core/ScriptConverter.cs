using System.Text;
using System.Text.Json;

namespace Apap.Core;

// Multi-pass greedy longest-match script/phrase converter (e.g. zh-TW -> zh-CN via OpenCC Apache-2.0 tables).
// Loaded once into memory at startup; zero disk I/O on the hot path.
public sealed class ScriptConverter
{
    private sealed record Pass(Dictionary<string, string> Map, int MaxKeyLength);

    public static ScriptConverter Identity { get; } = new("identity", []);

    private readonly Pass[] _passes;

    public string Name { get; }
    public int PassCount => _passes.Length;
    public int EntryCount => _passes.Sum(static p => p.Map.Count);

    private ScriptConverter(string name, Pass[] passes)
    {
        Name = name;
        _passes = passes;
    }

    public string Convert(string? text)
    {
        if (string.IsNullOrEmpty(text) || _passes.Length == 0) return text ?? "";
        string current = text;
        foreach (var pass in _passes)
        {
            if (pass.Map.Count == 0 || pass.MaxKeyLength <= 0) continue;
            current = ApplyPass(current, pass);
        }
        return current;
    }

    private static string ApplyPass(string input, Pass pass)
    {
        StringBuilder? sb = null;
        int i = 0;
        while (i < input.Length)
        {
            int maxLen = Math.Min(pass.MaxKeyLength, input.Length - i);
            string? replacement = null;
            int matchedLen = 0;
            for (int len = maxLen; len >= 1; len--)
            {
                string slice = input.Substring(i, len);
                if (pass.Map.TryGetValue(slice, out var mapped))
                {
                    replacement = mapped;
                    matchedLen = len;
                    break;
                }
            }

            if (replacement is not null)
            {
                if (sb is null)
                {
                    sb = new StringBuilder(input.Length);
                    if (i > 0) sb.Append(input, 0, i);
                }
                sb.Append(replacement);
                i += matchedLen;
            }
            else
            {
                sb?.Append(input[i]);
                i++;
            }
        }
        return sb is null ? input : sb.ToString();
    }

    public static bool TryLoadFile(string path, out ScriptConverter converter, out string? error)
    {
        converter = Identity;
        error = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = "lang.missingFile";
            return false;
        }
        try
        {
            return TryParseJson(File.ReadAllText(path, Encoding.UTF8), out converter, out error);
        }
        catch (IOException)
        {
            error = "lang.ioError";
            return false;
        }
    }

    public static bool TryParseJson(string json, out ScriptConverter converter, out string? error)
    {
        converter = Identity;
        error = null;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            error = "lang.invalidJson";
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "lang.invalidJson";
                return false;
            }
            if (!root.TryGetProperty("schema", out var schemaProp) ||
                schemaProp.ValueKind != JsonValueKind.Number ||
                !schemaProp.TryGetInt32(out int schema) || schema != 1)
            {
                error = "lang.unsupportedSchema";
                return false;
            }

            string name = root.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                ? (nameProp.GetString() ?? "").Trim() : "custom";

            List<Pass> passes = [];
            if (root.TryGetProperty("game_phrases", out var gamePhrases) && gamePhrases.ValueKind == JsonValueKind.Object)
            {
                var pass = ReadPass(gamePhrases);
                if (pass.Map.Count > 0) passes.Add(pass);
            }

            if (root.TryGetProperty("passes", out var passesElem))
            {
                if (passesElem.ValueKind != JsonValueKind.Array)
                {
                    error = "lang.invalidPasses";
                    return false;
                }
                foreach (var item in passesElem.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object ||
                        !item.TryGetProperty("map", out var mapElem) ||
                        mapElem.ValueKind != JsonValueKind.Object)
                    {
                        error = "lang.invalidPassEntry";
                        return false;
                    }
                    var pass = ReadPass(mapElem);
                    if (pass.Map.Count > 0) passes.Add(pass);
                }
            }

            converter = new ScriptConverter(string.IsNullOrEmpty(name) ? "custom" : name, [.. passes]);
            return true;
        }
    }

    private static Pass ReadPass(JsonElement mapObj)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        int maxLen = 0;
        foreach (var prop in mapObj.EnumerateObject())
        {
            if (string.IsNullOrEmpty(prop.Name) || prop.Value.ValueKind != JsonValueKind.String) continue;
            string value = prop.Value.GetString() ?? "";
            dict[prop.Name] = value;
            if (prop.Name.Length > maxLen) maxLen = prop.Name.Length;
        }
        return new Pass(dict, maxLen);
    }
}
