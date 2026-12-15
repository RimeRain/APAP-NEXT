using ApapNext.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace ApapNext.Desktop;

public partial class MainWindow : Window
{
    private readonly DesktopHost _host = new();

    public MainWindow()
    {
        InitializeComponent();
        ConsoleWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 15, 23, 42);
        Loaded += OnLoaded;
        Closing += (_, _) => _host.Dispose();
    }

    private static void Log(string msg)
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "startup.log"), $"{DateTime.Now:HH:mm:ss.fff} {msg}\r\n");
        }
        catch { }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var wv2Dir = Path.Combine(AppContext.BaseDirectory, "data", "webview2");
            Directory.CreateDirectory(wv2Dir);
            var env = await CoreWebView2Environment.CreateAsync(null, wv2Dir);
            await ConsoleWebView.EnsureCoreWebView2Async(env);
            ConsoleWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

            var localDist = Path.Combine(AppContext.BaseDirectory, "web", "dist");
            var distDir = Directory.Exists(localDist) ? localDist : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "web", "dist"));
            var distIndex = Path.Combine(distDir, "index.html");
            if (File.Exists(distIndex))
            {
                Log($"Mapping virtual host apap.local -> {distDir}");
                ConsoleWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "apap.local",
                    distDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                ConsoleWebView.CoreWebView2.Navigate("https://apap.local/index.html");
            }
            else
            {
                Log("Dist not found; using fallback HTML");
                ConsoleWebView.NavigateToString(BuildFallbackConsoleHtml());
            }
        }
        catch (Exception ex)
        {
            Log($"WebView2 OnLoaded failed: {ex}");
            MessageBox.Show($"{UiTextCatalog.Shared.Get("app.webview2_init_failed")}:\n{ex.Message}", "APAP-NEXT", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var action = doc.RootElement.GetProperty("action").GetString();
            switch (action)
            {
                case "startPlugin":
                    var id = doc.RootElement.GetProperty("pluginId").GetString() ?? _host.Config.SelectedPluginId;
                    _host.StartPlugin(id);
                    break;
                case "startQueue":
                    List<TaskQueueItem>? qItems = null;
                    if (doc.RootElement.TryGetProperty("items", out var itemsEl))
                        qItems = JsonSerializer.Deserialize<List<TaskQueueItem>>(itemsEl.GetRawText());
                    _host.StartQueue(qItems);
                    break;
                case "saveQueue":
                    var savedQueue = JsonSerializer.Deserialize<List<TaskQueueItem>>(doc.RootElement.GetProperty("items").GetRawText());
                    if (savedQueue is not null) _host.SaveQueue(savedQueue);
                    break;
                case "savePluginSettings":
                    var pid = doc.RootElement.GetProperty("pluginId").GetString() ?? "";
                    var pVals = JsonSerializer.Deserialize<Dictionary<string, string>>(doc.RootElement.GetProperty("values").GetRawText());
                    if (pVals is not null) _host.SavePluginSettings(pid, pVals);
                    break;
                case "stop":
                    _host.Stop("UserStopped");
                    break;
                case "toggleDiagnostics":
                    var enabled = doc.RootElement.GetProperty("enabled").GetBoolean();
                    _host.UpdateConfig(_host.Config with { DiagnosticsEnabled = enabled });
                    break;
                case "exportDiagnostics":
                    _host.ExportDiagnostics();
                    break;
                case "validateRoute":
                    var checkWps = JsonSerializer.Deserialize<List<Waypoint>>(doc.RootElement.GetProperty("waypoints").GetRawText());
                    if (checkWps is not null) _host.ValidateWaypoints(checkWps);
                    break;
                case "planRoute":
                    var anchors = JsonSerializer.Deserialize<List<Waypoint>>(doc.RootElement.GetProperty("waypoints").GetRawText());
                    if (anchors is { Count: > 0 }) _host.PlanAndSaveRoute(anchors);
                    break;
                case "saveRoute":
                    var wps = JsonSerializer.Deserialize<List<Waypoint>>(doc.RootElement.GetProperty("waypoints").GetRawText());
                    if (wps is { Count: > 0 }) _host.SaveRoute(wps);
                    break;
                case "importWorkshopZip":
                    var openDlg = new Microsoft.Win32.OpenFileDialog { Filter = "Workshop ZIP (*.zip)|*.zip" };
                    if (openDlg.ShowDialog() == true) _host.Workshop.ImportZip(openDlg.FileName);
                    break;
                case "exportWorkshopPack":
                    var packIdExp = doc.RootElement.GetProperty("packId").GetString() ?? "";
                    var saveDlg = new Microsoft.Win32.SaveFileDialog { Filter = "Workshop ZIP (*.zip)|*.zip", FileName = $"{packIdExp}.zip" };
                    if (saveDlg.ShowDialog() == true) _host.Workshop.ExportZip(packIdExp, saveDlg.FileName);
                    break;
                case "createLocalOverride":
                    _host.Workshop.CreateLocalOverride(doc.RootElement.GetProperty("packId").GetString() ?? "");
                    break;
                case "activateWorkshopPack":
                    _host.ActivateWorkshopPack(doc.RootElement.GetProperty("packId").GetString() ?? "");
                    break;
                case "revertLocalOverride":
                    _host.Workshop.RevertLocalOverride(doc.RootElement.GetProperty("packId").GetString() ?? "");
                    break;
                case "updateConfig":
                    var cfg = JsonSerializer.Deserialize<AppConfig>(doc.RootElement.GetProperty("config").GetRawText());
                    if (cfg is not null) _host.UpdateConfig(cfg);
                    break;
            }
            ConsoleWebView.CoreWebView2.PostWebMessageAsJson(_host.BuildStatusJson());
        }
        catch (Exception ex)
        {
            Log($"WebMessage error: {ex.Message}");
        }
    }

    private static string BuildFallbackConsoleHtml()
    {
        var title = System.Net.WebUtility.HtmlEncode(UiTextCatalog.Shared.Get("app.fallback_title"));
        var refresh = System.Net.WebUtility.HtmlEncode(UiTextCatalog.Shared.Get("app.fallback_refresh"));
        var stop = System.Net.WebUtility.HtmlEncode(UiTextCatalog.Shared.Get("app.fallback_stop"));
        var start = System.Net.WebUtility.HtmlEncode(UiTextCatalog.Shared.Get("app.fallback_start"));
        return $@"<!doctype html>
<html lang=""zh-CN"">
<head><meta charset=""utf-8""><title>{title}</title>
<style>
body{{margin:0;font-family:system-ui,sans-serif;background:#0f172a;color:#e2e8f0;padding:24px}}
.row{{display:flex;gap:12px;align-items:center;margin-bottom:16px}}
.card{{background:#1e293b;border-radius:10px;padding:16px;margin-bottom:12px}}
button{{background:#3b82f6;color:#fff;border:0;border-radius:6px;padding:8px 14px;cursor:pointer}}
button.stop{{background:#ef4444}}
</style></head>
<body>
<h2>{title}</h2>
<div class=""row""><span id=""st"">Idle</span><button onclick=""send({{action:'getStatus'}})"">{refresh}</button><button class=""stop"" onclick=""send({{action:'stop'}})"">{stop}</button></div>
<div id=""plugins""></div>
<script>
const START_LABEL = '{start}';
function send(m){{window.chrome?.webview?.postMessage(JSON.stringify(m));}}
window.chrome?.webview?.addEventListener('message',e=>{{
  const d=typeof e.data==='string'?JSON.parse(e.data):e.data;
  document.getElementById('st').textContent=`${{d.state}} | #${{d.frameSequence}}`;
  const box=document.getElementById('plugins');
  box.textContent='';
  (d.plugins||[]).forEach(p=>{{
    const card=document.createElement('div'); card.className='card';
    const b=document.createElement('b'); b.textContent=p.DisplayName;
    const desc=document.createElement('p'); desc.textContent=p.Description;
    const btn=document.createElement('button'); btn.textContent=START_LABEL;
    btn.onclick=()=>send({{action:'startPlugin',pluginId:p.Id}});
    card.append(b,desc,btn); box.appendChild(card);
  }});
}});
send({{action:'getStatus'}});
</script>
</body></html>";
    }
}
