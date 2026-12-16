using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Windows;
using APAPNext.Windows.Capture;
using System.Diagnostics;
using System.IO;

internal static class TurnProbe
{
    public static async Task<int> Run(MinimapTracker tracker, ArrowHeading model)
    {
        var prior = Sensitivity.Load();
        var course = new CameraCourse(tracker.UnitsPerMeter, prior.Ppd);
        int counts = (int)Math.Round(55 * prior.Ppd);
        var game = GameWindow.Find("AzurPromilia") ?? throw new Exception("Game not found");
        var slot = new FrameSlot();
        using var input = new ForegroundInput(game, slot);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(input.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        var stream = new WgcCapture(game, slot).RunAsync(token);
        var log = new List<string> { $"prior={prior.Ppd:F3} counts={counts}" };
        long previous = 0;
        void Guard()
        {
            token.ThrowIfCancellationRequested();
            if (!game.Foreground || stream.IsCompleted || new[] { 0x41, 0x53, 0x44, 1, 2 }.Any(ForegroundInput.IsDown))
                throw new InvalidOperationException("失焦、采集结束或输入打断");
        }
        async Task Sample(bool walking)
        {
            await Task.Delay(65, token);
            Guard();
            var frame = slot.Latest;
            if (frame == null || frame.ReceivedAt <= previous || Stopwatch.GetElapsedTime(frame.ReceivedAt).TotalMilliseconds > 200)
                throw new InvalidOperationException("画面不新鲜");
            previous = frame.ReceivedAt;
            var fix = tracker.Track(frame);
            if (fix == null || fix.Score < 0.65) throw new InvalidOperationException("定位不稳");
            var arrow = model.Read(frame, fix) ?? throw new InvalidOperationException("箭头不可用");
            course.Observe(previous / (double)Stopwatch.Frequency, fix, arrow, walking);
        }
        async Task<(double Arrow, double Motion)> Stable()
        {
            var start = Stopwatch.StartNew();
            while (start.ElapsedMilliseconds < 2300)
            {
                await Sample(true);
                if (start.ElapsedMilliseconds < 1400 || course.StableHeading is not double angle || course.Motion is not double motion) continue;
                log.Add($"arrow={angle:F2} course={motion:F2} camera={course.Camera:F2}");
                return (angle, motion);
            }
            throw new InvalidOperationException("未取得稳定直行证据");
        }
        async Task Turn(int total)
        {
            for (int i = 1; i <= 12; i++)
            {
                Guard();
                int step = total * i / 12 - total * (i - 1) / 12;
                input.MoveMouseRelative(step, 0);
                course.Mouse(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, step, Math.Abs(step));
                await Task.Delay(20, token);
            }
        }

        Sensitivity candidate;
        try
        {
            await Task.Delay(1500, token);
            for (int i = 0; i < 3; i++) await Sample(false);
            if (ForegroundInput.IsDown(0x57)) throw new InvalidOperationException("请先松开 W");
            input.KeyDown(0x57, 8000);
            var before = await Stable();
            await Turn(counts);
            var right = await Stable();
            double shift = CameraCourse.Delta(right.Arrow, before.Arrow);
            if (shift is < 40 or > 100 || Math.Abs(shift - CameraCourse.Delta(right.Motion, before.Motion)) > 15)
                throw new InvalidOperationException("首段转角不一致");
            await Turn(-counts);
            var back = await Stable();
            input.KeyUp(0x57);
            Guard();
            if (Math.Abs(CameraCourse.Delta(back.Motion, before.Motion)) > 12 ||
                Math.Abs(CameraCourse.Delta(back.Arrow, right.Arrow) - CameraCourse.Delta(back.Motion, right.Motion)) > 15)
                throw new InvalidOperationException("反向复核失败");
            candidate = prior.LearnPair(counts, before.Arrow, right.Arrow, back.Arrow, token.IsCancellationRequested)
                ?? throw new InvalidOperationException("PPD 超出学习门限");
            log.Add($"candidate={candidate.Ppd:F3}");
        }
        catch (Exception ex) { log.Add(input.StopReason ?? ex.Message); return 1; }
        finally
        {
            input.ReleaseAll();
            input.Stop("测量结束");
            log.Add($"held={input.HeldCount} W={ForegroundInput.IsDown(0x57)} stop={input.StopReason}");
            timeout.Cancel();
            try { await stream; } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            var dir = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data"));
            File.WriteAllLines(Path.Combine(dir.FullName, $"turn-{Guid.NewGuid():N}.txt"), log);
            foreach (var line in log) Console.WriteLine(line);
        }
        Console.WriteLine("已释放输入。确认全程无战斗、碰撞或打断，输入 SAVE 保存；其他输入丢弃。");
        if (input.StopReason != "测量结束" || Console.IsInputRedirected || Console.ReadLine() != "SAVE") return 1;
        candidate.Save();
        return 0;
    }
}
