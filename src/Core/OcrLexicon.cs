using System;
using System.Collections.Generic;
using System.Text.Json;

namespace ApapNext.Core;

public sealed class OcrLexicon
{
    public const string DefaultLocale = "zh-CN";

    private readonly Dictionary<string, Dictionary<string, string[]>> _locales =
        new(StringComparer.OrdinalIgnoreCase);

    public string ActiveLocale { get; set; } = DefaultLocale;

    public void Register(string locale, string key, params string[] terms)
    {
        if (string.IsNullOrWhiteSpace(locale) || string.IsNullOrWhiteSpace(key))
            return;

        var normLocale = locale.Trim();
        if (!_locales.TryGetValue(normLocale, out var map))
        {
            map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            _locales[normLocale] = map;
        }
        map[key.Trim()] = terms ?? Array.Empty<string>();
    }

    public string[] GetTerms(string key, string? locale = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            return Array.Empty<string>();

        var target = string.IsNullOrWhiteSpace(locale) ? ActiveLocale : locale.Trim();
        if (_locales.TryGetValue(target, out var map) && map.TryGetValue(key, out var terms))
            return terms;

        if (!string.Equals(target, DefaultLocale, StringComparison.OrdinalIgnoreCase) &&
            _locales.TryGetValue(DefaultLocale, out var defMap) &&
            defMap.TryGetValue(key, out var defTerms))
            return defTerms;

        return Array.Empty<string>();
    }

    public void LoadJson(string json, string? fallbackLocale = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            return;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return;

        if (root.TryGetProperty("locale", out var locEl) &&
            root.TryGetProperty("terms", out var termsEl) &&
            termsEl.ValueKind == JsonValueKind.Object)
        {
            var loc = locEl.GetString() ?? fallbackLocale ?? DefaultLocale;
            ReadTermsObject(loc, termsEl);
            return;
        }

        if (!string.IsNullOrWhiteSpace(fallbackLocale))
        {
            ReadTermsObject(fallbackLocale, root);
        }
    }

    private void ReadTermsObject(string locale, JsonElement obj)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Array)
                continue;
            var list = new List<string>();
            foreach (var item in prop.Value.EnumerateArray())
            {
                var s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                    list.Add(s);
            }
            Register(locale, prop.Name, list.ToArray());
        }
    }
}
