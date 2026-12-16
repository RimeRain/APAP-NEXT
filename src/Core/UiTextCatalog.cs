using System;
using System.Collections.Generic;
using System.Text.Json;

namespace ApapNext.Core;

public sealed class UiTextCatalog
{
    public const string DefaultLocale = "zh-CN";

    public static UiTextCatalog Shared { get; } = CreateDefault();

    private readonly Dictionary<string, Dictionary<string, string>> _locales =
        new(StringComparer.OrdinalIgnoreCase);

    public string ActiveLocale { get; set; } = DefaultLocale;

    public void Set(string locale, string key, string value)
    {
        if (string.IsNullOrWhiteSpace(locale) || string.IsNullOrWhiteSpace(key))
            return;
        var normLocale = locale.Trim();
        if (!_locales.TryGetValue(normLocale, out var map))
        {
            map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _locales[normLocale] = map;
        }
        map[key.Trim()] = value;
    }

    public string Get(string key, string? fallback = null, string? locale = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            return fallback ?? string.Empty;

        var target = string.IsNullOrWhiteSpace(locale) ? ActiveLocale : locale.Trim();
        if (_locales.TryGetValue(target, out var map) && map.TryGetValue(key, out var val))
            return val;

        if (!string.Equals(target, DefaultLocale, StringComparison.OrdinalIgnoreCase) &&
            _locales.TryGetValue(DefaultLocale, out var defMap) &&
            defMap.TryGetValue(key, out var defVal))
            return defVal;

        return fallback ?? key;
    }

    public void LoadJson(string locale, string json)
    {
        if (string.IsNullOrWhiteSpace(locale) || string.IsNullOrWhiteSpace(json))
            return;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            return;

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
                Set(locale, prop.Name, prop.Value.GetString() ?? string.Empty);
        }
    }

    private static UiTextCatalog CreateDefault()
    {
        var cat = new UiTextCatalog();
        cat.Set(DefaultLocale, "plugin.patrol.name", "芽芽谷地面巡航");
        cat.Set(DefaultLocale, "plugin.patrol.desc", "基于小地图转向与页面导航的芽芽谷循环巡航");
        cat.Set(DefaultLocale, "plugin.patrol.cfg.arrival_radius", "到达判定半径");
        cat.Set(DefaultLocale, "plugin.patrol.cfg.max_laps", "最大循环圈数 (0=无限)");
        cat.Set(DefaultLocale, "plugin.patrol.cfg.enable_sprint", "启用 Shift 冲刺");
        cat.Set(DefaultLocale, "plugin.daily.name", "日常与邮件领取");
        cat.Set(DefaultLocale, "plugin.daily.desc", "通过页面导航与排他文本匹配领取邮件及每日奖励");
        cat.Set(DefaultLocale, "status.daily.complete", "日常目标已全部领取");
        cat.Set(DefaultLocale, "status.patrol.unknown_screen", "当前页面未识别，等待自愈切换");
        cat.Set(DefaultLocale, "app.startup_exception", "APAP-NEXT 启动异常");
        cat.Set(DefaultLocale, "app.startup_failed", "APAP-NEXT 启动失败");
        cat.Set(DefaultLocale, "app.webview2_init_failed", "WebView2 初始化失败");
        cat.Set(DefaultLocale, "app.fallback_title", "APAP-NEXT 控制台");
        cat.Set(DefaultLocale, "app.fallback_refresh", "刷新");
        cat.Set(DefaultLocale, "app.fallback_stop", "急停 (F12)");
        cat.Set(DefaultLocale, "app.fallback_start", "启动");
        return cat;
    }
}
