namespace Apap.Core;

/// <summary>One accepted map measurement. Monotonic milliseconds, metres, m/s and clockwise
/// degrees from north. PanelSpeed stays in HUD units and has its own capture time.</summary>
public sealed record SpatialFix(string MapId, long CapturedMs, WorldPoint Position,
    double? HeadingDeg, double? CameraDeg, bool Mounted, bool Flying,
    double? HorizontalSpeed = null, double? CourseDeg = null, bool? IsMoving = null,
    int? PanelSpeed = null, long? PanelCapturedMs = null, double? GroundZ = null,
    double? Z = null, double? VerticalSpeed = null, double? DeltaZ = null, string? AltitudeMode = null)
{
    public double? HeightAboveGround => Z - GroundZ;
}
