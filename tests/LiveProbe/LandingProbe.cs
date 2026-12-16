using System.Diagnostics;
using System.IO;
using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Flight;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Games.AzurPromilia.Perception;
using APAPNext.Windows;
using APAPNext.Windows.Capture;

internal static class LandingProbe
{
    public static async Task<int> Run(string file, bool buttonOnly = false)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data");
        var route = RouteSchema.Parse(File.ReadAllText(file));
        var tp = (Teleport)route.Steps[0];
        using var tracker = new MinimapTracker(WorldMap.Load(route.MapId), tp.LandingPos.X, tp.LandingPos.Y);
        using var vision = new TaskVision();
        var task = new APAPNext.Tasks.PatrolTask(route, FlightSpeedRef.Load(Path.Combine(root, "flight_speed_reference.json")));
        // Evaluate a departure in memory. No input backend is created.
        task.Next(new(0, route.MapId, null, FlightPosture.Unknown));
        var game = GameWindow.Find("AzurPromilia") ?? throw new Exception("Game not found");
        var slot = new FrameSlot();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var stream = new WgcCapture(game, slot).RunAsync(timeout.Token);

        int count = 0, confirmed = 0, holds = 0;
        long previous = 0;
        try
        {
            while (count < (buttonOnly ? 6 : 14) && !timeout.IsCancellationRequested)
            {
                await Task.Delay(50);
                if (stream.IsCompleted) { await stream; break; }
                if (slot.Latest is not { } f || f.ReceivedAt == previous) continue;
                previous = f.ReceivedAt;
                if (count++ == 0) vision.Load(root, f.Content, null, [route], false);
                if (buttonOnly)
                {
                    if (vision.TeleportButton(f, timeout.Token) is { } point)
                    {
                        confirmed++;
                        Console.WriteLine($"button center {point.X * f.Content.Width:F1},{point.Y * f.Content.Height:F1}");
                    }
                    else Console.WriteLine("button missing");
                    continue;
                }
                var fix = tracker.Track(f, awaitingHud: true);
                var sw = Stopwatch.StartNew();
                var hold = route.Steps.ElementAtOrDefault(task.Index) as VerticalHold;
                var hits = vision.Read(f, timeout.Token, out var cruise, hud: true, vertical: hold,
                    needSpeed: hold != null && task.RemainingDurationMs == 0, departure: true);
                bool locked = vision.Locked(f);
                var age = Stopwatch.GetElapsedTime(previous).TotalMilliseconds;
                if (fix == null) { Console.WriteLine("no fix"); continue; }
                double distance = double.Hypot(fix.X - tp.LandingPos.X, fix.Y - tp.LandingPos.Y);
                var posture = hits.Contains("airborne") ? FlightPosture.Airborne :
                    hits.Contains("ground") ? FlightPosture.Ground : FlightPosture.Unknown;
                var cmd = task.Next(new((long)(previous * (1000d / Stopwatch.Frequency)), route.MapId,
                    new(fix.X, fix.Y), posture, Cruise: cruise, Reticle: locked, Interrupted: age > 200,
                    LandedAt: distance <= 16 ? tp.TpId : null));
                if (task.Index > 0) confirmed++;
                if (cmd.Step is VerticalHold && cmd.HoldMs > 0) holds++;
                Console.WriteLine($"delta={distance:F1} hits={string.Join(',', hits)} lock={locked} vision={sw.ElapsedMilliseconds} age={age:F0} step={task.Index} would={cmd.Kind} {cmd.Step?.GetType().Name} {cmd.HoldMs}");
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        finally
        {
            timeout.Cancel();
            try { await stream; } catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
        Console.WriteLine($"frames={count} confirmed={confirmed} holdCommands={holds}");
        return confirmed > 0 ? 0 : 1;
    }
}
