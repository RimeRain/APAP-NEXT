using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

/// <summary>One rotation per patrol, independent of waypoint changes and movement key leases.</summary>
internal sealed class PatrolRotation(bool enabled, double interval, string partyKeys)
{
    private readonly int _intervalMs = (int)Math.Round(NormalizeSeconds(interval) * 1000);
    private readonly string[] _keys = NormalizeKeys(partyKeys).Split(',');
    private int _next;
    private long? _lastSwitch;
    private long? _lastFrame;

    internal static double NormalizeSeconds(double value) => double.IsFinite(value) ? Math.Clamp(value, 1.8, 12) : 3;

    internal static string NormalizeKeys(string? value)
    {
        var keys = (value ?? "").Replace(',', ' ').Replace('，', ' ')
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(key => key is "1" or "2" or "3" or "4").Distinct().ToArray();
        return keys.Length >= 2 ? string.Join(',', keys) : "1,2,3";
    }

    private bool Within(long now, int duration) =>
        _lastSwitch is long last && now >= last && now - last <= duration;

    // Camera HUD, minimap and icon effects have different lifetimes. Keep observing valid fixes.
    public bool MapGrace(long now) => Within(now, 750);
    public bool LightEffect(long capturedMs) => Within(capturedMs, 750);
    public bool FlightGrace(long capturedMs) => Within(capturedMs, 1200);
    public bool Settling(long now) => Within(now, 850);

    public void Tick(RunContext run, Scene scene, Waypoint target, double remaining, double speed,
        bool cruising, bool verticalActive)
    {
        if (Plan(run.NowMs, scene, target, remaining, speed, cruising, verticalActive) is not { } tap) return;
        run.Send(tap);
        run.Log.Add("nav.switchParty", tap.Key);
    }

    internal InputAction? Plan(long now, Scene scene, Waypoint target, double remaining, double speed,
        bool cruising, bool verticalActive)
    {
        _ = cruising;
        if (!enabled || verticalActive || scene.Page != "ap.world" || scene.Overlay != null
            || !scene.Flying || scene.InCombat || scene.FrameId == _lastFrame
            || target.Travel != Travel.Air || target.Kind is not (WaypointKind.Stop or WaypointKind.Pass)
            || !double.IsFinite(remaining) || !double.IsFinite(speed) || remaining <= target.Radius)
            return null;

        // Leave room for the next Space/Ctrl press even on approach at full speed.
        if (Math.Abs(target.AltitudeSeconds) >= .25 && remaining <= target.Radius + 1.2 * Math.Max(1, speed))
            return null;

        // Only a real switch starts the timer. After a long climb, send just one overdue tap.
        if (_lastSwitch is long last && now - last < _intervalMs) return null;
        string key = _keys[_next];
        _next = (_next + 1) % _keys.Length;
        _lastSwitch = now;
        _lastFrame = scene.FrameId;
        return new(InputKind.Tap, key, 35);
    }
}
