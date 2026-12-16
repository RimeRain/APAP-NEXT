using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Interop;
using APAPNext.Windows;
using APAPNext.Games.AzurPromilia;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace APAPNext.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Run(new Application(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data"));
    }

    internal static void Run(Application app, string dataRoot)
    {
        app.DispatcherUnhandledException += (_, e) =>
        {
            try
            {
                var logDir = Path.GetDirectoryName(dataRoot) ?? dataRoot;
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "crash.log"),
                    $"[{DateTimeOffset.Now:O}] {e.Exception}\r\n\r\n");
            }
            catch { }
            if (e.Exception is InvalidOperationException or COMException)
            {
                e.Handled = true;
            }
        };
        var controller = new CaptureController();
        var store = new WorkspaceStore(dataRoot);
        var bridge = new HostBridge(controller, store);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        using var view = new WebView2();
        var window = new Window
        {
            Title = "APAP-Next", Content = view, Width = 1024, Height = 740,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var closing = false;
        var drained = false;
        window.Closing += async (_, e) =>
        {
            if (drained) return;
            e.Cancel = true;
            if (closing) return;
            closing = true;
            controller.Disabled = true;
            timer.Stop();
            await controller.StopAsync("退出");
            await Dispatcher.Yield();
            drained = true;
            window.Close();
        };
        window.Loaded += async (_, _) =>
        {
            try
            {
                var root = Path.Combine(AppContext.BaseDirectory, "wwwroot");
                if (!File.Exists(Path.Combine(root, "index.html")))
                    throw new FileNotFoundException("缺少前端文件，请运行 scripts/build.ps1 后重试。");

                var initialMap = controller.MapId;
                var preload = Task.Run(() => WorldMap.Load(initialMap));
                await view.EnsureCoreWebView2Async();
                try { controller.SetMap(await preload); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
                {
                    // Keep configuration and diagnostics available even when local maps are missing.
                    System.Diagnostics.Debug.WriteLine(ex);
                }
                if (closing) return;
                var core = view.CoreWebView2;
                var hwnd = new WindowInteropHelper(window).Handle;
                var source = HwndSource.FromHwnd(hwnd);
                nint Mouse(nint handle, int msg, nint w, nint l, ref bool handled)
                {
                    if (msg == 0x00FF) controller.OnMouse(l);
                    return 0;
                }
                source.AddHook(Mouse);
                controller.MouseAvailable = RelativeMouse.Register(hwnd);
                window.Closed += (_, _) =>
                {
                    source.RemoveHook(Mouse);
                    if (controller.MouseAvailable) RelativeMouse.Register(0);
                };
                core.SetVirtualHostNameToFolderMapping(HostBridge.Host, root, CoreWebView2HostResourceAccessKind.Deny);
                const string atlasUrl = "https://atlas.example/";
                const string imageUrl = "https://snapshots.example/";
                core.AddWebResourceRequestedFilter(atlasUrl + "*", CoreWebView2WebResourceContext.Image);
                core.AddWebResourceRequestedFilter(imageUrl + "*", CoreWebView2WebResourceContext.Image);
                core.WebResourceRequested += async (_, request) =>
                {
                    var url = request.Request.Uri;
                    using var deferral = request.GetDeferral();
                    var jpeg = url.StartsWith(imageUrl, StringComparison.Ordinal);
                    byte[]? bytes = null;
                    try
                    {
                        if (core.Source == HostBridge.Home && request.Request.Method == "GET")
                        {
                            if (url == atlasUrl + controller.MapId + ".jpg") bytes = await Task.Run(() => controller.Atlas);
                            else if (jpeg && url[imageUrl.Length..].Split('/') is ["discovery", var key, "photo" or "patch"] &&
                                long.TryParse(key, out long rowId) && rowId > 0 && key == rowId.ToString())
                                bytes = await Task.Run(() =>
                                {
                                    using var db = store.Open();
                                    return db.EvidenceImage(rowId, url.EndsWith("/patch", StringComparison.Ordinal));
                                });
                            else if (jpeg && long.TryParse(url.AsSpan(imageUrl.Length), out var id) && id > 0 && url == imageUrl + id)
                                bytes = await Task.Run(() => store.ReadImage(id));
                        }
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    if (closing) return;
                    var cache = jpeg || bytes == null ? "no-store" : "private, max-age=300";
                    request.Response = core.Environment.CreateWebResourceResponse(
                        bytes == null ? Stream.Null : new MemoryStream(bytes, writable: false),
                        bytes == null ? 404 : 200, bytes == null ? "Not Found" : "OK",
                        $"Content-Type: image/{(url.EndsWith("/patch", StringComparison.Ordinal) ? "png" : "jpeg")}\r\nCache-Control: {cache}\r\nX-Content-Type-Options: nosniff");
                };
                core.ProcessFailed += (_, e) =>
                {
                    System.Diagnostics.Debug.WriteLine($"WebView2 ProcessFailed: {e.ProcessFailedKind} / {e.Reason}");
                    if (closing) return;
                    if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                    {
                        try { core.Reload(); }
                        catch (Exception ex) when (ex is InvalidOperationException or COMException) { timer.Stop(); }
                    }
                    else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                    {
                        timer.Stop();
                    }
                };
                core.NavigationStarting += (_, e) => e.Cancel = e.Uri != HostBridge.Home;
                core.DocumentTitleChanged += (_, _) => window.Title = core.DocumentTitle;
                core.WebMessageReceived += bridge.Receive;
                timer.Tick += (_, _) =>
                {
                    if (closing) return;
                    var status = controller.Snapshot();
                    try
                    {
                        if (window.IsVisible && window.WindowState != WindowState.Minimized && core.Source == HostBridge.Home)
                            core.PostWebMessageAsJson(JsonSerializer.Serialize(status));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or COMException)
                    {
                        System.Diagnostics.Debug.WriteLine(ex);
                        timer.Stop();
                    }
                };
                timer.Start();
                core.Navigate(HostBridge.Home);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "APAP-Next 启动失败");
                app.Shutdown(1);
            }
        };
        app.Run(window);
    }
}
