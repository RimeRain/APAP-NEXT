using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Apap.Windows;

namespace Apap.Desktop;

// Transitions run on the main dispatcher. A shell belongs to one backend for its
// entire lifetime, including outstanding WebView callbacks and the map overlay.
internal sealed class SessionController(string root, string content)
{
    public string Root => root;
    private static string T(string key) => Program.Text(key);
    private readonly Application _app = Application.Current;
    private Shell? _shell;
    private Workbench? _local;
    private IDisposable? _lease;
    private volatile SessionRpc? _remote;
    private volatile ChildHost? _host;
    private Process? _started;
    private CancellationTokenSource? _transition;
    private bool _quitting;
    private bool _lost;
    private readonly SemaphoreSlim _viewGate = new(1, 1);
    private bool _reserved;

    public void Start()
    {
        _lease = SessionRpc.LockData(root);
        _local = new Workbench(root, content, T);
        OpenShell();
    }

    private void OpenShell()
    {
        var shell = _shell = new Shell(this, _local, _remote);
        _app.MainWindow = shell;
        shell.Closing += (_, e) =>
        {
            if (shell != _shell || _remote == null || _lost || _quitting) return;
            e.Cancel = true;
            if (_transition == null) _app.Dispatcher.InvokeAsync(() => RequestSwitch(shell, quit: true));
        };
        shell.Closed += (_, _) =>
        {
            if (shell != _shell) return;
            _quitting = true;
            if (_transition != null) _transition.Cancel();
            else _ = SwitchAsync(false);
        };
        shell.Show();
        shell.StartBackground();
    }

    public void Fault(Exception error)
    {
        Pause();
        _shell?.ShowProblem(T("app.error") + " · " + error.GetType().Name);
    }

    public void Pause()
    {
        _local?.Pause();
        if (_remote != null) _ = PauseAsync(_remote);
    }

    private async Task PauseAsync(SessionRpc remote)
    {
        try { await remote.Ask("pause"); }
        catch (Exception) { Lost(remote); }
    }

    public void Stop()
    {
        _local?.Stop();
        _remote?.Emergency();
    }

    internal async Task WaitForView(CancellationToken token)
    {
        await _viewGate.WaitAsync(token);
        _viewGate.Release();
    }

    public async Task LaunchAsync()
    {
        if (_remote is not { } worker) throw new DataError("session.disconnected");
        string problem = await worker.Ask("launchGame");
        if (problem.Length != 0) throw new DataError(problem);
    }

    public async Task ViewAsync(Shell shell, nint parent, int x, int y, int width, int height, bool interactive)
    {
        await _viewGate.WaitAsync();
        try
        {
            if (shell != _shell || _remote is not { } worker || _host is not { } host)
                throw new DataError("session.disconnected");
            interactive &= width > 0 && height > 0;
            // Reserve before enabling input; release only after the viewer is read-only or gone.
            try
            {
                bool entering = interactive && !_reserved;
                if (entering) await worker.Ask("preview", true);
                await host.ViewAsync(parent, shell.BrowserHandle, x, y, width, height, interactive, CancellationToken.None);
                if (entering)
                {
                    await worker.Ask("previewReady");
                    _reserved = true;
                }
            }
            catch
            {
                await host.ViewAsync(parent, 0, 0, 0, 0, 0, false, CancellationToken.None);
                await worker.Ask("preview", false);
                _reserved = false;
                throw;
            }
            if (!interactive && _reserved)
            {
                await worker.Ask("preview", false);
                _reserved = false;
            }
        }
        finally { _viewGate.Release(); }
    }

    public void RequestSwitch(Shell shell, bool quit = false)
    {
        if (shell == _shell && !_quitting) _ = SwitchAsync(_remote == null, quit);
    }

    public void Lost(object source)
    {
        if (source != _remote && source != _host) return;
        _lost = true;
        _remote?.Emergency();
        if (_transition != null) _transition.Cancel();
        else _ = SwitchAsync(false);
    }

    private async Task ConnectWorker(CancellationToken token)
    {
        var host = _host = new ChildHost();
        host.Lost += _ =>
        {
            var link = _remote;
            if (host == _host) link?.Emergency();
            _app.Dispatcher.InvokeAsync(() => Lost(host));
        };
        int sid = await host.ConnectAsync(token);
        var link = _remote = await SessionRpc.ConnectAsync(sid, root, async (args, cancel) =>
        {
            int pid = await host.LaunchAsync(sid, Environment.ProcessPath!, args, true, cancel);
            _started = Process.GetProcessById(pid);
            _ = _started.SafeHandle;
            return pid;
        }, token);
        link.Lost += _ => _app.Dispatcher.InvokeAsync(() => Lost(link));
        await link.Ask("ping");
        token.ThrowIfCancellationRequested();
    }

    private async Task CloseWorker()
    {
        var worker = _remote;
        _remote = null;
        if (worker != null)
        {
            try { await worker.DisposeAsync(); }
            catch (Exception error) { Trace.TraceError("Worker exit: {0}", error); }
        }
        // Also cover a failed handshake and a worker still flushing logs. Keep the
        // original process handle until positive confirmation, never just a PID.
        while (_started != null && !_started.HasExited)
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await _started.WaitForExitAsync(wait.Token); }
            catch (OperationCanceledException) when (wait.IsCancellationRequested)
            {
                if (MessageBox.Show(T("session.retry"), T("app.title"), MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning) != MessageBoxResult.OK) { _quitting = true; break; }
            }
        }
        _started?.Dispose();
        _started = null;
        var host = _host;
        _host = null;
        if (host != null) await host.DisposeAsync();
    }

    private async Task SwitchAsync(bool connect, bool quit = false)
    {
        if (_transition != null || _shell == null) return;
        using var change = _transition = new CancellationTokenSource();
        var old = _shell;
        var progress = new Window
        {
            Title = T("app.title"), SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new TextBlock { Text = T(connect ? "session.opening" : "session.closing"), Margin = new Thickness(32) }
        };
        progress.Closing += (_, e) =>
        {
            if (_transition == change) { change.Cancel(); e.Cancel = true; }
        };
        try
        {
            if (!_lost && !_quitting)
            {
                if (!connect && MessageBox.Show(old, T(quit ? "session.quit" : "session.end"), T("app.title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                old.IsEnabled = false;
                if (connect)
                {
                    await old.WaitForIdle(0, change.Token);
                    if (!_local!.HasSessionClient) throw new DataError("settings.exe");
                }
                else
                {
                    _quitting |= quit;
                    _remote!.Emergency();
                }
            }
            _shell = null;
            if (!_quitting) progress.Show();
            if (_host is { } host)
            {
                await _viewGate.WaitAsync();
                try { await host.ViewAsync(0, 0, 0, 0, 0, 0, false, CancellationToken.None); }
                catch (Exception ex)
                {
                    // Never destroy a parent HWND with the live RDP control still attached.
                    Trace.TraceError("Detach viewer: {0}", ex);
                    await CloseWorker();
                }
                finally { _reserved = false; _viewGate.Release(); }
            }
            if (old.IsVisible) old.Close();
            await old.DrainAsync();
            if (_local != null)
            {
                await _local.DisposeAsync();
                _local = null;
                _lease!.Dispose();
                _lease = null;
            }
            if (connect && !_quitting)
            {
                try
                {
                    await ConnectWorker(change.Token);
                    try { await LaunchAsync(); }
                    catch (DataError error) { Report(error); }
                    change.Token.ThrowIfCancellationRequested();
                    OpenShell();
                    return;
                }
                catch (Exception error) when (error is not OperationCanceledException || !change.IsCancellationRequested)
                {
                    try { await CloseWorker(); }
                    finally { Report(error); }
                }
                catch (OperationCanceledException) { }
            }
            await CloseWorker();
            if (_lost && !_quitting) MessageBox.Show(T("session.lost"), T("app.title"));
            _lost = false;
            if (!_quitting) Start();
        }
        catch (Exception error)
        {
            if (_shell == null) _quitting = true;
            if (!_lost || _quitting) Report(error);
        }
        finally
        {
            _transition = null;
            progress.Close();
            if (_shell == old)
            {
                if (_quitting || _lost) _ = SwitchAsync(false);
                else old.IsEnabled = true;
            }
            else if (_quitting) _app.Shutdown();
        }
    }

    internal static void Report(Exception error)
    {
        string key = error is DataError problem ? problem.Key : error.Message.Split('\n')[0].Trim();
        MessageBox.Show(T(key) == key ? T("session.failed") + " · " + error.GetType().Name : T(key), T("app.title"));
    }
}
