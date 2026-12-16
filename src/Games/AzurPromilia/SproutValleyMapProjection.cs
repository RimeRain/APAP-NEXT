namespace ApapNext.Games.AzurPromilia;

public readonly record struct WorldPoint2D(double X, double Z);

public static class SproutValleyMapProjection
{
    public const int GridWidth = 2200;
    public const int GridHeight = 2200;
    public const double CellMeters = 1.0;
    public const double XMin = -1100.0;
    public const double ZMin = -1100.0;
    public const double BigMapPxPerMeter = 3.900952;
    public const double BigMapWorldOffsetX = 0.0;
    public const double BigMapWorldOffsetZ = 0.0;
    public const double BigMapSizePx = 8192.0;

    public static bool IsInGridBounds(double worldX, double worldZ) =>
        worldX >= XMin && worldX < XMin + GridWidth * CellMeters &&
        worldZ >= ZMin && worldZ < ZMin + GridHeight * CellMeters;

    public static GridCell WorldToGrid(double worldX, double worldZ)
    {
        var gx = (int)System.Math.Round((worldX - XMin) / CellMeters);
        var gy = (int)System.Math.Round((worldZ - ZMin) / CellMeters);
        return new GridCell(
            System.Math.Clamp(gx, 0, GridWidth - 1),
            System.Math.Clamp(gy, 0, GridHeight - 1));
    }

    public static WorldPoint2D GridToWorld(int gridX, int gridY) =>
        new(XMin + gridX * CellMeters, ZMin + gridY * CellMeters);

    public static (double PxX, double PxY) WorldToBigMapPx(double worldX, double worldZ)
    {
        var pxX = BigMapSizePx * 0.5 + (worldX - BigMapWorldOffsetX) * BigMapPxPerMeter;
        var pxY = BigMapSizePx * 0.5 - (worldZ - BigMapWorldOffsetZ) * BigMapPxPerMeter;
        return (pxX, pxY);
    }

    public static WorldPoint2D BigMapPxToWorld(double pxX, double pxY)
    {
        var worldX = BigMapWorldOffsetX + (pxX - BigMapSizePx * 0.5) / BigMapPxPerMeter;
        var worldZ = BigMapWorldOffsetZ - (pxY - BigMapSizePx * 0.5) / BigMapPxPerMeter;
        return new WorldPoint2D(worldX, worldZ);
    }
}
