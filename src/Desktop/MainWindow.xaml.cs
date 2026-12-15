using System;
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
                ConsoleWebView.NavigateToString(FallbackConsoleHtml);
            }
        }
        catch (Exception ex)
        {
            Log($"WebView2 OnLoaded failed: {ex}");
            MessageBox.Show($"WebView2 初始化失败:\n{ex.Message}", "APAP-NEXT", MessageBoxButton.OK, MessageBoxImage.Warning);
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
                case "saveRoute":
                    var wps = JsonSerializer.Deserialize<System.Collections.Generic.List<ApapNext.Core.Waypoint>>(
                        doc.RootElement.GetProperty("waypoints").GetRawText());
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

    private const string FallbackConsoleHtml = """
<!doctype html>
<html lang="zh-CN">
<head><meta charset="utf-8"><title>APAP-NEXT</title>
<style>
body{margin:0;font-family:system-ui,sans-serif;background:#0f172a;color:#e2e8f0;padding:24px}
.row{display:flex;gap:12px;align-items:center;margin-bottom:16px}
.card{background:#1e293b;border-radius:10px;padding:16px;margin-bottom:12px}
button{background:#3b82f6;color:#fff;border:0;border-radius:6px;padding:8px 14px;cursor:pointer}
button.stop{background:#ef4444}
</style></head>
<body>
<h2>APAP-NEXT 控制台</h2>
<div class="row"><span id="st">状态: Idle</span><button onclick="send({action:'getStatus'})">刷新</button><button class="stop" onclick="send({action:'stop'})">急停 (F12)</button></div>
<div id="plugins"></div>
<script>
function send(m){window.chrome?.webview?.postMessage(JSON.stringify(m));}
window.chrome?.webview?.addEventListener('message',e=>{
  const d=typeof e.data==='string'?JSON.parse(e.data):e.data;
  document.getElementById('st').textContent=`状态: ${d.state} | 帧序号: ${d.frameSequence}`;
  document.getElementById('plugins').innerHTML=(d.plugins||[]).map(p=>`<div class="card"><b>${p.DisplayName}</b><p>${p.Description}</p><button onclick="send({action:'startPlugin',pluginId:'${p.Id}'})">启动</button></div>`).join('');
});
send({action:'getStatus'});
</script>
</body></html>
""";
}

