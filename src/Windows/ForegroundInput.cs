using System.Diagnostics;
using System.Runtime.InteropServices;
using APAPNext.Core.Engine;
using APAPNext.Core.Vision;

namespace APAPNext.Windows;

// A session is single-use: after a stop no delayed command can re-arm it.
public sealed class ForegroundInput : IInputBackend, IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Mouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)]
    private struct Payload
    {
        [FieldOffset(0)] public Keyboard Keyboard;
        [FieldOffset(0)] public Mouse Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public Payload Payload; }

    [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint count, in Input input, int size);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport("user32")] private static extern bool SetPhysicalCursorPos(int x, int y);
    [DllImport("user32")] private static extern bool GetPhysicalCursorPos(out GameWindow.Point point);
    public static bool IsDown(int key) => GetAsyncKeyState(key) < 0;

    private readonly GameWindow game;
    private readonly FrameSlot frames;
    private readonly object gate = new();
    private readonly Dictionary<ushort, (long Deadline, Keyboard Stroke)> held = [];
    private readonly Thread panic, watchdog;
    private readonly CancellationTokenSource stopped = new();
    private volatile string? reason;
    private bool engaged;
    private CancellationToken taskToken;
    private uint pendingMouseUp;
    private long mouseDeadline;
    public InputAccess Access { get; }
    public string? StopReason => reason;
    public CancellationToken Token => stopped.Token;
    public double ReleaseMs { get; private set; }
    public long StopStartedAt { get; private set; }
    public long? ExpiredDeadline { get; private set; }
    public int HeldCount { get { lock (gate) return held.Count + (pendingMouseUp == 0 ? 0 : 1); } }
    public bool IsHeld(ushort key)
    {
        lock (gate) return reason == null && held.TryGetValue(key, out var lease) &&
            lease.Deadline > Stopwatch.GetTimestamp() && IsDown(key);
    }
    public int? LastSendError { get; private set; }

    public ForegroundInput(GameWindow game, FrameSlot frames, int panicKey = 0x7B)
    {
        this.game = game;
        this.frames = frames;
        Access = InputAccess.Inspect(game);
        panic = StartGuard("Emergency stop", () =>
        {
            if (IsDown(panicKey) || IsDown(0x13)) Stop("急停");
        });
        watchdog = StartGuard("Input watchdog", () =>
        {
            lock (gate)
            {
                if (engaged && !game.Foreground) Stop("失焦保护");
                else if (held.Count != 0 || pendingMouseUp != 0)
                {
                    var deadline = held.Count == 0 ? long.MaxValue : held.Values.Min(value => value.Deadline);
                    if (pendingMouseUp != 0) deadline = Math.Min(deadline, mouseDeadline);
                    if (Stopwatch.GetTimestamp() < deadline) return;
                    ExpiredDeadline = deadline;
                    Stop("持键超时");
                }
            }
        });
    }

    private Thread StartGuard(string name, Action check)
    {
        var thread = new Thread(() =>
        {
            while (reason == null)
            {
                check();
                Thread.Sleep(4);
            }
        }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = name };
        thread.Start();
        return thread;
    }

    private void RequireFocus()
    {
        taskToken.ThrowIfCancellationRequested();
        if (!Access.Allowed) throw new UnauthorizedAccessException(Access.Message);
        if (reason == null && game.Foreground) { engaged = true; return; }
        Stop("失焦保护");
        throw new OperationCanceledException(reason, Token);
    }

    public void BeginTask(CancellationToken token)
    {
        lock (gate)
        {
            taskToken = token;
            RequireFocus();
        }
    }

    public void EndTask()
    {
        lock (gate)
        {
            ReleaseAll();
            if (HeldCount != 0) Stop("释放未确认");
            engaged = false;
            taskToken = default;
        }
    }

    private static bool Send(Input input) => SendInput(1, in input, Marshal.SizeOf<Input>()) == 1;
    private static Keyboard MapKey(ushort key)
    {
        var code = MapVirtualKeyW(key, 4); // MAPVK_VK_TO_VSC_EX
        if (code == 0 || (code >> 8) == 0xE1) return new Keyboard { Key = key };
        return new Keyboard { Scan = (ushort)(code & 255), Flags = (code >> 8) == 0xE0 ? 9u : 8u };
    }

    private static bool SendKey(Keyboard stroke, bool up)
    {
        if (up) stroke.Flags |= 2;
        return Send(new Input { Type = 1, Payload = new Payload { Keyboard = stroke } });
    }

    public void KeyDown(ushort key, int maximumMs = 15000)
        => Hold(key, maximumMs, false);

    // Renew only from a fresh control decision. Never inject repeat key-down events.
    public void Sustain(ushort key) => Hold(key, 500, true);

    private void Hold(ushort key, int maximumMs, bool renew)
    {
        if (key is < 8 or > 254) throw new ArgumentOutOfRangeException(nameof(key));
        if (maximumMs is < 1 or > 15000) throw new ArgumentOutOfRangeException(nameof(maximumMs));
        lock (gate)
        {
            RequireFocus();
            long now = Stopwatch.GetTimestamp();
            var deadline = now + (long)Math.Ceiling(maximumMs * (double)Stopwatch.Frequency / 1000);
            if (held.TryGetValue(key, out var previous))
            {
                if (renew && now >= previous.Deadline)
                {
                    Stop("持键超时");
                    throw new OperationCanceledException(Token);
                }
                if (renew) held[key] = (deadline, previous.Stroke);
                return;
            }
            var stroke = MapKey(key);
            held.Add(key, (deadline, stroke));
            // Keep the release obligation even when injection was not acknowledged.
            if (!SendKey(stroke, false))
            {
                LastSendError = Marshal.GetLastPInvokeError();
                Stop("按键失败");
                throw new OperationCanceledException(Token);
            }
        }
    }

    public void KeyUp(ushort key)
    {
        lock (gate)
        {
            if (!held.TryGetValue(key, out var item)) return;
            if (!TryReleaseKey(key, item.Stroke))
            {
                Stop("松键失败");
                throw new InvalidOperationException($"松键失败，Win32={LastSendError}");
            }
        }
    }

    public async Task KeyTapAsync(ushort key, CancellationToken token, int holdMs = 45)
    {
        token.ThrowIfCancellationRequested();
        if (holdMs is < 1 or > 14900) throw new ArgumentOutOfRangeException(nameof(holdMs));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, Token);
        KeyDown(key, holdMs + 100);
        try { await Task.Delay(holdMs, linked.Token).ConfigureAwait(false); }
        finally { KeyUp(key); }
    }

    private static bool MouseEvent(uint flags, int x = 0, int y = 0) => Send(new Input
    {
        Payload = new Payload { Mouse = new Mouse { Flags = flags, X = x, Y = y } }
    });

    public void MoveMouseRelative(int dx, int dy)
    {
        lock (gate)
        {
            RequireFocus();
            if (!MouseEvent(1, dx, dy)) LastSendError = Marshal.GetLastPInvokeError();
        }
    }

    public async Task MouseTapAsync(bool middle, int holdMs, CancellationToken token)
    {
        if (holdMs is < 1 or > 14900) throw new ArgumentOutOfRangeException(nameof(holdMs));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, Token);
        lock (gate)
        {
            linked.Token.ThrowIfCancellationRequested();
            RequireFocus();
            if (pendingMouseUp != 0 || IsDown(middle ? 4 : 1)) throw new InvalidOperationException("请先松开鼠标按键");
            pendingMouseUp = middle ? 64u : 4u;
            mouseDeadline = Stopwatch.GetTimestamp() + (holdMs + 100L) * Stopwatch.Frequency / 1000;
            if (!MouseEvent(middle ? 32u : 2u)) LastSendError = Marshal.GetLastPInvokeError();
        }
        try { await Task.Delay(holdMs, linked.Token).ConfigureAwait(false); }
        finally { lock (gate) ReleaseMouse(); }
    }

    private void ReleaseMouse()
    {
        if (pendingMouseUp == 0) return;
        if (MouseEvent(pendingMouseUp)) pendingMouseUp = 0;
        else Stop("鼠标释放未确认");
    }

    public (int X, int Y) MoveNormalized(double x, double y)
    {
        var frame = frames.Latest ?? throw new InvalidOperationException("没有可用画面");
        if (Stopwatch.GetElapsedTime(frame.ReceivedAt).TotalMilliseconds > 250)
            throw new InvalidOperationException("采集帧已过期");
        var content = frame.Content;
        var pixel = content.ToPixel(x, y);
        var (origin, area) = game.Geometry();
        if (content.Left < area.Left || content.Top < area.Top || content.Left + content.Width > area.Left + area.Width ||
            content.Top + content.Height > area.Top + area.Height) throw new InvalidOperationException("窗口尺寸已变更");
        lock (gate)
        {
            RequireFocus();
            var target = (X: origin.X + pixel.X, Y: origin.Y + pixel.Y);
            if (!SetPhysicalCursorPos(target.X, target.Y) || !GetPhysicalCursorPos(out var actual) ||
                actual.X != target.X || actual.Y != target.Y)
                throw new InvalidOperationException("光标未到达目标位置");
            return target;
        }
    }

    public async Task DragNormalizedAsync(PointerDrag drag, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, Token);
        var ct = linked.Token;
        ct.ThrowIfCancellationRequested();
        var content = frames.Latest?.Content ?? throw new InvalidOperationException("没有可用画面");
        var end = drag.At(PointerDrag.Steps);
        content.ToPixel(end.X, end.Y);
        var desktop = GameWindow.VirtualDesktop();
        var (origin, area) = game.Geometry();
        lock (gate)
        {
            RequireFocus();
            if (pendingMouseUp != 0 || IsDown(1) || IsDown(2)) throw new InvalidOperationException("请先松开鼠标按键");
            MoveNormalized(drag.X, drag.Y);
        }

        void Press()
        {
            lock (gate)
            {
                ct.ThrowIfCancellationRequested();
                RequireFocus();
                if (pendingMouseUp != 0 || IsDown(1) || IsDown(2)) throw new InvalidOperationException("请先松开鼠标按键");
                MoveNormalized(drag.X, drag.Y);
                if (!MouseEvent(2)) throw new InvalidOperationException($"左键按下失败，系统错误 {Marshal.GetLastPInvokeError()}");
                pendingMouseUp = 4;
                mouseDeadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
            }
        }

        void Slide(int step)
        {
            var latest = frames.Latest;
            if (latest == null || Stopwatch.GetElapsedTime(latest.ReceivedAt).TotalMilliseconds > 250)
                throw new InvalidOperationException($"第 {step} 段采集帧已过期");
            var (now, client) = game.Geometry();
            if (latest.Content.Left != content.Left || latest.Content.Top != content.Top ||
                latest.Content.Width != content.Width || latest.Content.Height != content.Height ||
                now.X != origin.X || now.Y != origin.Y || area.Width != client.Width || area.Height != client.Height ||
                client.Left != area.Left || client.Top != area.Top)
                throw new InvalidOperationException("拖动时窗口位置或尺寸变化");
            var p = drag.At(step);
            var pixel = content.ToPixel(p.X, p.Y);
            int x = PointerDrag.Absolute(origin.X + pixel.X, desktop.Left, desktop.Width);
            int y = PointerDrag.Absolute(origin.Y + pixel.Y, desktop.Top, desktop.Height);
            lock (gate)
            {
                ct.ThrowIfCancellationRequested();
                RequireFocus();
                if (pendingMouseUp != 4 || !IsDown(1))
                    throw new InvalidOperationException($"第 {step} 段未检测到左键持续按住");
                // MOVE | MOVE_NOCOALESCE | VIRTUALDESK | ABSOLUTE. Keep all moves between one down/up pair.
                if (!MouseEvent(0xE001, x, y))
                    throw new InvalidOperationException($"第 {step} 段鼠标移动失败，系统错误 {Marshal.GetLastPInvokeError()}");
            }
        }

        await PointerDrag.RunAsync(Press, Slide, () => { lock (gate) ReleaseMouse(); }, ct);
    }

    public async Task ClickMapAsync(double x, double y, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        MoveNormalized(x, y);
        await Task.Delay(40, token);
        MoveNormalized(x, y);
        await MouseTapAsync(false, 80, token);
    }

    public void ClickNormalized(double x, double y, bool right = false)
    {
        lock (gate)
        {
            if (IsDown(1) || IsDown(2)) throw new InvalidOperationException("请先松开鼠标按键");
            MoveNormalized(x, y);
            RequireFocus();
            if (!MouseEvent(right ? 8u : 2u)) LastSendError = Marshal.GetLastPInvokeError();
            pendingMouseUp = right ? 16u : 4u;
            ReleaseMouse();
        }
    }

    private bool TryReleaseKey(ushort key, Keyboard stroke)
    {
        if (SendKey(stroke, true)) return held.Remove(key);
        LastSendError = Marshal.GetLastPInvokeError();
        return false;
    }

    public void ReleaseAll()
    {
        lock (gate)
        {
            for (var i = 0; i < 3 && HeldCount != 0; i++)
            {
                if (pendingMouseUp != 0 && MouseEvent(pendingMouseUp)) pendingMouseUp = 0;
                foreach (var item in held.ToArray()) TryReleaseKey(item.Key, item.Value.Stroke);
            }
            if (HeldCount != 0 && reason == null)
            {
                reason = "释放未确认";
                _ = stopped.CancelAsync();
            }
        }
    }

    public void Stop(string cause)
    {
        var start = Stopwatch.GetTimestamp();
        lock (gate)
        {
            if (reason != null) return;
            StopStartedAt = start;
            ReleaseAll();
            ReleaseMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            reason = HeldCount == 0 ? cause : $"{cause}：释放未确认";
            _ = stopped.CancelAsync();
        }
    }

    public void Dispose()
    {
        Stop("已停止");
        panic.Join();
        watchdog.Join();
        ReleaseAll();
        stopped.Dispose();
    }
}
