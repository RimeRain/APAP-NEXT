using System.Diagnostics;
using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using Apap.Windows;

// Standalone real-machine probe for capture latency, flight keycap posture, and panic hotkey readiness.
string mode = args.FirstOrDefault() ?? "--status";
if (mode is not ("--status" or "--flight" or "--latency"))
{
    Console.Error.WriteLine("Usage: LiveProbe [--status | --flight | --latency]");
    return 2;
}

string processName = args.Length > 1 ? args[1] : "AzurPromilia";
var options = new DeviceOptions(ProcessName: processName);
bool needAdmin = GameDevice.RequiresElevation(options);
using var device = new GameDevice(() => Console.WriteLine("[PANIC] Emergency hotkey triggered"));
device.Configure(options);

var sw = Stopwatch.StartNew();
Frame? sample = null;
while (sw.ElapsedMilliseconds < 4000)
{
    sample = device.Acquire();
    if (sample != null) break;
    await Task.Delay(50);
}

var status = device.Status;
Console.WriteLine($"Process={processName} State={status.State} Capture={status.Capture} Foreground={status.Foreground}");
Console.WriteLine($"Fps={status.Fps:F1} HotkeyReady={status.HotkeyReady} HeldCount={status.HeldCount} NeedsElevation={needAdmin}");

if (sample == null)
{
    Console.Error.WriteLine("No live frame captured within 4000ms.");
    return 1;
}

using (sample)
{
    long ageMs = Math.Max(0, Environment.TickCount64 - sample.CapturedMs);
    Console.WriteLine($"Frame={sample.Width}x{sample.Height} Content={sample.Content.Width}x{sample.Content.Height} AgeMs={ageMs}");
    if (mode == "--flight")
    {
        var detectSw = Stopwatch.StartNew();
        bool airborne = FlightKeycapDetector.IsAirborne(sample);
        detectSw.Stop();
        Console.WriteLine($"FlightPosture={(airborne ? "Airborne" : "Ground")} DetectUs={detectSw.Elapsed.TotalMicroseconds:F1}");
        return 0;
    }
}

if (mode == "--latency")
{
    int frames = 0;
    long lastSeq = -1;
    var probeSw = Stopwatch.StartNew();
    var gaps = new List<double>(120);
    long lastTick = 0;
    while (probeSw.ElapsedMilliseconds < 2500)
    {
        using var f = device.Acquire();
        if (f != null && f.Sequence != lastSeq)
        {
            long now = Stopwatch.GetTimestamp();
            if (lastTick != 0) gaps.Add((now - lastTick) * 1000.0 / Stopwatch.Frequency);
            lastTick = now;
            lastSeq = f.Sequence;
            frames++;
        }
        await Task.Delay(5);
    }
    gaps.Sort();
    double p50 = gaps.Count > 0 ? gaps[gaps.Count / 2] : 0;
    double p95 = gaps.Count > 0 ? gaps[(int)(gaps.Count * 0.95)] : 0;
    Console.WriteLine($"Samples={frames} DurationMs={probeSw.ElapsedMilliseconds} P50GapMs={p50:F1} P95GapMs={p95:F1}");
}

return 0;
