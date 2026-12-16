using System.Diagnostics;
using System.IO;
using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia.Perception;
using APAPNext.Windows;
using APAPNext.Windows.Capture;

internal static class IconProbe
{
    public static async Task<int> Run()
    {
        var game = GameWindow.Find("AzurPromilia") ?? throw new Exception("Game not found");
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data");
        using var mini = new SpecialKiboClassifier(Path.Combine(root, "special_kibo.onnx"));
        using var world = new SpecialKiboClassifier(Path.Combine(root, "models", "world_buoy_cnn.onnx"));
        var slot = new FrameSlot();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var stream = new WgcCapture(game, slot).RunAsync(timeout.Token);
        List<double> timings = [];
        var tracker = new DiscoveryTracker();
        int repeated = 0;
        long previous = 0;
        int count = 0, miniCount = 0, worldCount = 0, matches = 0, stale = 0;
        try
        {
            while (count < 24 && !timeout.IsCancellationRequested)
            {
                await Task.Delay(333);
                if (stream.IsCompleted) { await stream; break; }
                if (slot.Latest is not { } f || f.ReceivedAt == previous) continue;
                previous = f.ReceivedAt;
                var timer = Stopwatch.StartNew();
                using var image = TaskVision.ContentImage(f);
                // No map fix or storage. Discard coordinates, report classification only.
                var hits = IconScanner.Scan(image, mini, world, 0, 0, 1, "probe", "probe", timeout.Token);
                timer.Stop();
                if (Stopwatch.GetElapsedTime(previous).TotalMilliseconds > 200) stale++;
                if (count++ == 0) Console.WriteLine($"{image.Width}x{image.Height} first={timer.Elapsed.TotalMilliseconds:F1}ms");
                else timings.Add(timer.Elapsed.TotalMilliseconds);
                miniCount += IconScanner.Candidates(image, false).Length;
                worldCount += IconScanner.Candidates(image, true).Length;
                matches += hits.Length;
                repeated += tracker.Update(hits, (long)(previous * (1000d / Stopwatch.Frequency))).Length;
                foreach (var hit in hits)
                    Console.WriteLine($"frame={count} {hit.Hit.Source} {hit.Hit.Kind} screen={hit.ScreenX:F0},{hit.ScreenY:F0}");
            }
        }
        finally
        {
            timeout.Cancel();
            try { await stream; } catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
        Console.WriteLine($"frames={count} mini={miniCount} world={worldCount} hits={matches} repeated={repeated} stale={stale}");
        timings.Sort();
        if (timings.Count == 0) return 1;
        Console.WriteLine($"scan mean={timings.Average():F2}ms p95={timings[(int)Math.Ceiling(timings.Count * .95) - 1]:F2}ms");
        return count == 24 ? 0 : 1;
    }
}
