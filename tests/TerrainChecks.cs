using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void TerrainChecks()
    {
        var atlas = new AtlasInfo(Width: 100, Height: 50, MetersPerPixel: .5);
        var grid = TerrainGrid.Create(atlas, 2, 2, [246, 255, 10, 0, 30, 0, 50, 0])!;
        Check(grid.Elevation(new(0, 0)) == -1 && grid.Elevation(new(50, 25)) == 5, "signed terrain and extent");
        Check(grid.Elevation(new(25, 12.5)) == 2 && grid.Elevation(new(1.25, 0)) == -.9, "bilinear metres");
        Check(grid.Elevation(new(-1, 0)) == null && grid.Elevation(new(0, 26)) == null &&
            grid.Elevation(new(double.NaN, 0)) == null, "no ground outside grid");
        Check(TerrainGrid.Create(atlas, 2, 2, [0]) == null, "reject truncated relief");
        Check(TerrainGrid.Decode(atlas, 2, 2, "?") == null, "malformed optional relief");
        var ridge = TerrainGrid.Create(atlas, 3, 2, [0, 0, 200, 0, 0, 0, 0, 0, 200, 0, 0, 0])!;
        Check(ridge.Peak(new(0, 0), new(50, 0)) == 20 && ridge.Peak(new(30, 0), new(50, 0)) == 16 &&
            ridge.Peak(new(50, 0), new(50, 0)) == 0 && ridge.Peak(new(-1, 0), new(50, 0)) == null,
            "a relaunch samples the ridge from the actual landing, not the previous waypoint");
        var sample = new SpatialFix(atlas.Id, 0, new(0, 0), null, null, false, false,
            null, null, null, null, null, -1);
        Check(sample.HeightAboveGround == null && (sample with { Z = 2 }).HeightAboveGround == 3 &&
            (sample with { Z = 2, GroundZ = null }).HeightAboveGround == null, "unknown is not ground level");

        var terrain = new Lazy<TerrainGrid?>(() => grid);
        var track = new SpatialTrack(terrain) { Requested = SpatialFields.Motion };
        var origin = sample with { GroundZ = null, Flying = true };
        track.Read(1, 1, origin, SpatialFields.Motion);
        var east = origin with { Position = new(2, 0), CapturedMs = 250 };
        var motion = track.Read(1, 2, east, SpatialFields.Motion);
        Check(!terrain.IsValueCreated && motion.HorizontalSpeed == 8 && motion.GroundZ == null,
            "motion does not decode terrain");
        var enriched = track.Read(1, 2, east, SpatialFields.Terrain);
        Check(enriched.GroundZ == -.9 && enriched.CourseDeg == 90 &&
            ReferenceEquals(enriched, track.Read(1, 2, east, SpatialFields.Motion | SpatialFields.Terrain)),
            "additional fields reuse the same displacement and grid sample");
        var panel = east with { PanelSpeed = 1050, PanelCapturedMs = 200 };
        var complete = track.Read(1, 2, panel, SpatialFields.Panel);
        Check(complete == (enriched with { PanelSpeed = 1050, PanelCapturedMs = 200 }) &&
            ReferenceEquals(complete, track.Read(1, 2, east, SpatialFields.Panel)),
            "late panel request retains motion, terrain and the original panel timestamp");
        track.Requested = SpatialFields.None;
        track.Requested = SpatialFields.Motion;
        var after = east with { Position = new(4, 0), CapturedMs = 500 };
        Check(track.Read(1, 3, after, track.Requested).HorizontalSpeed == null,
            "stopping requests breaks motion even without an intervening extended fix");
        track.Requested |= SpatialFields.Panel;
        track.Requested &= ~SpatialFields.Panel;
        var resumed = east with { Position = new(6, 0), CapturedMs = 750 };
        Check(track.Read(1, 4, resumed, track.Requested).HorizontalSpeed == 8,
            "changing unrelated requests preserves continuous motion");
        Check(track.Read(2, 4, resumed with { CapturedMs = 1000, Position = new(8, 0) }, SpatialFields.Motion).CourseDeg == null,
            "different capture cannot inherit a motion baseline");
        Check(Altimetry.SignedSpeed(-3, VerticalDirection.Down) == -3 &&
            Altimetry.SignedSpeed(3, VerticalDirection.Up) == 3, "signed vertical metres per second");
        Check(Altimetry.SignedSpeed(3, VerticalDirection.Down) == null &&
            Altimetry.SignedSpeed(double.PositiveInfinity, VerticalDirection.Up) == null &&
            Altimetry.SignedSpeed(0, VerticalDirection.Up) == null &&
            new Altimetry().VerticalSpeed(30, VerticalDirection.Up) == null, "reject unusable vertical rates");
    }
}
