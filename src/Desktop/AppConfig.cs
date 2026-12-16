using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ApapNext.Core;

namespace ApapNext.Desktop;

public sealed record AppConfig(
    string WindowTitle = "AzurPromilia",
    int TargetFps = 30,
    int PanicVirtualKey = 0x7B,
    bool BackgroundInput = false,
    bool DiagnosticsEnabled = false,
    string SelectedPluginId = "azur.patrol.sprout-valley",
    string TemplatesDir = "",
    string ClientLocale = "zh-CN",
    string UiLocale = "zh-CN",
    string ActiveWorkshopPackId = "builtin.sprout-valley",
    double YawPixelsPerDegree = 0.0,
    List<TaskQueueItem>? TaskQueue = null,
    Dictionary<string, Dictionary<string, string>>? PluginSettings = null);

public static class AppConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppConfig Load(string path)
    {
        if (!File.Exists(path)) return WithDefaults(new AppConfig());
        try { return WithDefaults(JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), JsonOpts) ?? new AppConfig()); }
        catch { return WithDefaults(new AppConfig()); }
    }

    public static void Save(string path, AppConfig config)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(WithDefaults(config), JsonOpts));
    }

    private static AppConfig WithDefaults(AppConfig cfg)
    {
        var queue = cfg.TaskQueue is { Count: > 0 }
            ? cfg.TaskQueue
            : new List<TaskQueueItem>
            {
                new("azur.daily.claim", true),
                new("azur.patrol.sprout-valley", true)
            };
        var settings = cfg.PluginSettings ?? new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        return cfg with { TaskQueue = queue, PluginSettings = settings };
    }
}
