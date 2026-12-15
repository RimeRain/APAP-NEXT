using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using ApapNext.Core;
using ApapNext.Windows;

namespace ApapNext.Desktop;

public partial class App : Application
{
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

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, ex) =>
        {
            Log($"DispatcherUnhandledException: {ex.Exception}");
            MessageBox.Show(ex.Exception.ToString(), UiTextCatalog.Shared.Get("app.startup_exception"));
        };

        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        base.OnStartup(e);
        if (e.Args.Contains("--smoke", StringComparer.OrdinalIgnoreCase))
        {
            var slot = new FrameSlot();
            var win = new WindowTarget("AzurPromilia");
            var attached = win.TryAttach();
            using var cap = new WindowCapturer(win, slot);
            var captured = cap.CaptureOnce();
            var pkt = slot.Latest;
            var ocr = new LocalOcrReader("zh-Hans-CN");
            var input = new InputSender(win);
            using var wd = new PanicAndKeyWatchdog(input, win, () => { }, 0x7B, true);
            wd.Start();
            Thread.Sleep(50);
            wd.Stop();

            var msg = $"SMOKE attached={attached} captured={captured} backend={cap.ActiveBackend} w={pkt?.Width ?? 0} h={pkt?.Height ?? 0} seq={slot.Sequence} ocrReady={ocr.IsReady}";
            Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data"));
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "data", "smoke.txt"), msg);
            Shutdown(0);
            return;
        }

        try
        {
            Log("Creating MainWindow...");
            var main = new MainWindow();
            MainWindow = main;
            main.WindowState = WindowState.Normal;
            main.Show();
            main.Activate();
            Log($"MainWindow shown. Handle={new System.Windows.Interop.WindowInteropHelper(main).Handle}");
        }
        catch (Exception ex)
        {
            Log($"OnStartup exception: {ex}");
            MessageBox.Show(ex.ToString(), UiTextCatalog.Shared.Get("app.startup_failed"));
            Shutdown(1);
        }
    }
}

