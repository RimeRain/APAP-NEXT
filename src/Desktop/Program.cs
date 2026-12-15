using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Apap.Desktop;

internal static class Program
{
    private static Dictionary<string, string> _words = [];
    private static readonly string Content = Path.Combine(AppContext.BaseDirectory, "content");
    public static string Text(string key) => _words.GetValueOrDefault(key, key);

    [STAThread]
    public static int Main(string[] args)
    {
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-NEXT");
        int index = Array.IndexOf(args, "--data");
        if (index >= 0 && index + 1 < args.Length) data = Path.GetFullPath(args[index + 1]);
        using var single = new Mutex(true, @"Local\ApapNext.Workbench", out bool first);
        try
        {
            _words = JsonFile.Read<Dictionary<string, string>>(Path.Combine(Content, "ui", "engine-zh.json"));
            foreach (var entry in JsonFile.Read<Dictionary<string, string>>(Path.Combine(Content, "ui", "zh-CN.json")))
                _words.TryAdd(entry.Key, entry.Value);
            if (!first)
            {
                MessageBox.Show(Text("app.duplicate"), Text("app.title"));
                return 0;
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var workspace = new Workbench(data, Content, Text);
            try
            {
                var shell = new Shell(workspace);
                app.DispatcherUnhandledException += (_, error) =>
                {
                    workspace.Pause();
                    error.Handled = true;
                    shell.ShowProblem(Text("app.error") + " · " + error.Exception.GetType().Name);
                };
                return app.Run(shell);
            }
            finally
            {
                workspace.Stop();
                workspace.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(Text("app.startup") + " · " + error.GetType().Name, Text("app.title"));
            return 1;
        }
    }
}

internal sealed partial class Shell : Window
{
    private readonly Workbench _workspace;
    private readonly CancellationTokenSource _closing = new();
    private static string T(string key) => Program.Text(key);

    public Shell(Workbench workspace)
    {
        _workspace = workspace;
        Title = T("app.title");
        Background = new SolidColorBrush(Color.FromRgb(244, 246, 245));
        MinWidth = Math.Min(1000, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(650, SystemParameters.WorkArea.Height);
        Width = Math.Min(1440, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(900, SystemParameters.WorkArea.Height * .93);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = new TextBlock
        {
            Text = Title, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.SeaGreen,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        Loaded += async (_, _) => await OpenWeb();
        Closed += (_, _) =>
        {
            _workspace.Stop();
            _closing.Cancel();
            _web?.Dispose();
        };
    }

    public void ShowProblem(string reason)
    {
        if (_closing.IsCancellationRequested) return;
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = reason, FontSize = 16, Margin = new Thickness(0,0,0,14) });
        void Control(string key, Action action)
        {
            var b = new Button { Content = T(key), Padding = new Thickness(10), Margin = new Thickness(0, 4, 0, 0) };
            b.Click += (_, _) => action();
            panel.Children.Add(b);
        }
        Control("app.pause", _workspace.Pause);
        Control("app.stop", _workspace.Stop);
        Control("app.reload", () => _ = OpenWeb());
        Content = panel;
    }
}
