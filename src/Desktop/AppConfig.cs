using System;
using System.IO;
using System.Text.Json;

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
    string ActiveWorkshopPackId = "builtin.sprout-valley");

public static class AppConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppConfig Load(string path)
    {
        if (!File.Exists(path)) return new AppConfig();
        try { return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), JsonOpts) ?? new AppConfig(); }
        catch { return new AppConfig(); }
    }

    public static void Save(string path, AppConfig config)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(config, JsonOpts));
    }
}
