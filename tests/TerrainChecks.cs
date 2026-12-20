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
        var sample = new SpatialFix(atlas.Id, 0, new(0, 0), null, null, false, false,
            null, null, null, null, null, -1);
        Check(sample.HeightAboveGround == null && (sample with { Z = 2 }).HeightAboveGround == 3 &&
            (sample with { Z = 2, GroundZ = null }).HeightAboveGround == null, "unknown is not ground level");

        var terrain = new Lazy<TerrainGrid?>(() => grid);
        var track = new SpatialTrack(terrain);
        var origin = sample with { GroundZ = null };
        track.Read(1, 1, origin, SpatialFields.Motion);
        var east = origin with { Position = new(2, 0), CapturedMs = 250 };
        var motion = track.Read(1, 2, east, SpatialFields.Motion);
        Check(!terrain.IsValueCreated && motion.HorizontalSpeed == 8 && motion.GroundZ == null,
            "motion does not decode terrain");
        var enriched = track.Read(1, 2, east, SpatialFields.Terrain);
        Check(enriched.GroundZ == -.9 && enriched.CourseDeg == 90 &&
            ReferenceEquals(enriched, track.Read(1, 2, east, SpatialFields.Motion | SpatialFields.Terrain)),
            "additional fields reuse the same displacement and grid sample");
        var after = east with { Position = new(4, 0), CapturedMs = 500 };
        Check(track.Read(2, 2, after, SpatialFields.Motion).CourseDeg == null,
            "different capture cannot inherit a motion baseline");
        Check(Altimetry.SignedSpeed(-3, VerticalDirection.Down) == -3 &&
            Altimetry.SignedSpeed(3, VerticalDirection.Up) == 3, "signed vertical metres per second");
        Check(Altimetry.SignedSpeed(3, VerticalDirection.Down) == null &&
            Altimetry.SignedSpeed(double.PositiveInfinity, VerticalDirection.Up) == null &&
            Altimetry.SignedSpeed(0, VerticalDirection.Up) == null &&
            new Altimetry().VerticalSpeed(30, VerticalDirection.Up) == null, "reject unusable vertical rates");
    }
}
