using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Windows;
using APAPNext.Windows.Capture;
using System.Diagnostics;

internal static class WalkProbe
{
    public static async Task<int> Run(WorldMap map, byte[] mask, List<string> log, bool mapOpen)
    {
        const ushort m = 0x4D, w = 0x57;
        var game = GameWindow.Find("AzurPromilia") ?? throw new Exception("Game not found");
        var slot = new FrameSlot();
        using var input = new ForegroundInput(game, slot);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(input.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        var stream = new WgcCapture(game, slot).RunAsync(token);
        long? previous = null;
        FrameSnapshot Fresh()
        {
            token.ThrowIfCancellationRequested();
            var f = slot.Latest;
            if (!game.Foreground || f == null || previous == f.ReceivedAt || Stopwatch.GetElapsedTime(f.ReceivedAt).TotalMilliseconds > 200)
                throw new Exception("失焦或无新鲜画面");
            previous = f.ReceivedAt;
            return f;
        }
        try
        {
            await Task.Delay(1500, token);
            Fresh();
            if (ForegroundInput.IsDown(m) || ForegroundInput.IsDown(w)) throw new Exception("按键占用");
            if (!mapOpen)
            {
                await input.KeyTapAsync(m, token, 50);
                await Task.Delay(2000, token);
            }
            else await Task.Delay(100, token);
            var frame = Fresh();
            var arrow = BigMapArrow.Find(frame, mask);
            for (int retry = 0; retry < 8 && arrow is not { Unique: true }; retry++)
            {
                await Task.Delay(180, token);
                frame = Fresh();
                arrow = BigMapArrow.Find(frame, mask);
            }
            if (arrow is not { Unique: true }) throw new Exception("箭头不唯一");
            var fit = BigMapRegistrar.Register(frame, map);
            var anchor = fit.ToWorld(arrow.X, arrow.Y);
            log.Add($"anchor={anchor.X:F2},{anchor.Y:F2} inliers={fit.Inliers}");
            using var tracker = new MinimapTracker(map, anchor.X, anchor.Y);
            Fresh();
            await input.KeyTapAsync(m, token, 50);
            await Task.Delay(1600, token);
            var clock = new Stopwatch();
            MinimapFix Sample(string stage)
            {
                var fix = tracker.Track(Fresh()) ?? throw new Exception("小地图失锁");
                log.Add($"{stage} {clock.ElapsedMilliseconds} {fix.X:F2} {fix.Y:F2} {fix.Score:F3} {fix.Margin:F3}");
                return fix;
            }
            for (int i = 0; i < 3; i++)
            {
                await Task.Delay(90, token);
                var fix = Sample("before");
                if (Math.Pow(fix.X - anchor.X, 2) + Math.Pow(fix.Y - anchor.Y, 2) > 16 * 16)
                    throw new Exception("大、小地图位置不一致");
            }
            if (ForegroundInput.IsDown(w)) throw new Exception("W 占用");
            clock.Start();
            input.KeyDown(w, 2200);
            try
            {
                while (clock.ElapsedMilliseconds < 2000)
                {
                    await Task.Delay(70, token);
                    if (clock.ElapsedMilliseconds < 2000) Sample("walk");
                }
            }
            finally { input.KeyUp(w); }
            log.Add($"released={clock.ElapsedMilliseconds}ms");
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(90, token);
                Sample("after");
            }
            return 0;
        }
        finally
        {
            input.ReleaseAll();
            log.Add($"held={input.HeldCount} W={ForegroundInput.IsDown(w)} stop={input.StopReason}");
            timeout.Cancel();
            try { await stream; } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }
}
