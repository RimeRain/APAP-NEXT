using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Farm;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void FarmSpatial()
    {
        var pass = new Waypoint(20, 10, WaypointKind.Pass, Radius: 2, Travel: Travel.Air,
            Vertical: new(1, AboveGround: 12));
        var point = new FarmWaypoint(pass.Position, false, ToleranceM: pass.Radius, Spatial: pass);
        var next = new FarmWaypoint(new(50, 10), true);
        var legacy = point with { Spatial = null };
        Check(!FarmPath.ShouldAdvanceTransit(new(23, 10), point, next, true) &&
            FarmPath.ShouldAdvanceTransit(new(22, 10), point, next, true) &&
            FarmPath.ShouldAdvanceTransit(new(23, 10), legacy, next, true),
            "XYZ descent waits for the measured pass radius even beyond the projection; legacy may pass");
        Close(FarmPath.ArrivalRadius(point with { Combat = true }, true, false, new()), 2,
            "XYZ combat arrival does not widen the descent circle to the legacy landing standoff");
        Check(FarmPath.AdvancePassed([point, next], 0, next.Position, new HashSet<int>()) == 0 &&
            FarmPath.AdvancePassed([legacy, next], 0, next.Position, new HashSet<int>()) == 1,
            "returning from a fight cannot bypass an intervening XYZ target");
    }
}
