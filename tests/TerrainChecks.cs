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
        var sample = new SpatialFix(atlas.Id, 0, new(0, 0), null, null, false, false,
            null, null, null, null, null, -1);
        Check(sample.HeightAboveGround == null && (sample with { Z = 2 }).HeightAboveGround == 3 &&
            (sample with { Z = 2, GroundZ = null }).HeightAboveGround == null, "unknown is not ground level");
    }
}
