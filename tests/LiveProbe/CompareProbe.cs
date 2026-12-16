using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Windows;
using APAPNext.Windows.Capture;

internal static class CompareProbe
{
    public static async Task<int> Run(double x, double y)
    {
        var map = WorldMap.Load();
        using var normal = new MinimapTracker(map, x, y);
        int accepted = 0;
        var game = GameWindow.Find("AzurPromilia") ?? throw new Exception("Game not found");
        var slot = new FrameSlot();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var stream = new WgcCapture(game, slot).RunAsync(cancel.Token);
        int count = 0;
        long previous = 0;
        try
        {
            while (count < 8 && !cancel.IsCancellationRequested)
            {
                await Task.Delay(50);
                if (stream.IsCompleted) { await stream; break; }
                if (slot.Latest is not { } frame || frame.ReceivedAt <= previous) continue;
                previous = frame.ReceivedAt;
                var a = normal.Track(frame, accepted == 0);
                if (a != null) accepted++;
                Console.WriteLine($"{++count} fixed={a?.X:F1},{a?.Y:F1} {normal.Diagnostic}");
            }
        }
        finally
        {
            cancel.Cancel();
            try { await stream; } catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        return accepted >= 6 ? 0 : 1;
    }
}
