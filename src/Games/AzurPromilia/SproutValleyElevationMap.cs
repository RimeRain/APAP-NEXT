using System;
using System.IO;
using System.Text.Json;

namespace ApapNext.Games.AzurPromilia;

public sealed class SproutValleyElevationMap
{
    private readonly float[,] _grid;

    public string MapId { get; }
    public int Cols { get; }
    public int Rows { get; }
    public double MinX { get; }
    public double MinZ { get; }
    public double MaxX { get; }
    public double MaxZ { get; }
    public double UnitsPerMeter { get; }
    public double CeilingZ { get; }
    public double ClimbSpeedMps { get; }
    public double DescentSpeedMps { get; }

    public SproutValleyElevationMap(
        string mapId,
        float[,] grid,
        double minX,
        double minZ,
        double maxX,
        double maxZ,
        double unitsPerMeter,
        double ceilingZ,
        double climbSpeedMps = 7.69,
        double descentSpeedMps = 7.69)
    {
        MapId = mapId;
        _grid = grid;
        Cols = grid.GetLength(1);
        Rows = grid.GetLength(0);
        MinX = minX;
        MinZ = minZ;
        MaxX = maxX;
        MaxZ = maxZ;
        UnitsPerMeter = unitsPerMeter > 0 ? unitsPerMeter : 3.900952;
        CeilingZ = ceilingZ;
        ClimbSpeedMps = climbSpeedMps > 0 ? climbSpeedMps : 7.69;
        DescentSpeedMps = descentSpeedMps > 0 ? descentSpeedMps : 7.69;
    }

    public static SproutValleyElevationMap? TryLoadFromFile(string jsonPath)
    {
        if (!File.Exists(jsonPath))
            return null;
        try
        {
            return LoadFromJson(File.ReadAllText(jsonPath));
        }
        catch
        {
            return null;
        }
    }

    public static SproutValleyElevationMap LoadFromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var mapId = root.TryGetProperty("map_id", out var m) ? m.GetString() ?? "sprout_valley" : "sprout_valley";
        var cols = root.GetProperty("cols").GetInt32();
        var rows = root.GetProperty("rows").GetInt32();
        var bounds = root.GetProperty("bounds");
        var minX = bounds[0].GetDouble();
        var minZ = bounds[1].GetDouble();
        var maxX = bounds[2].GetDouble();
        var maxZ = bounds[3].GetDouble();
        var upm = root.TryGetProperty("units_per_meter", out var u) ? u.GetDouble() : 3.900952;
        var ceil = root.TryGetProperty("ceiling_z", out var c) ? c.GetDouble() : 331.7;
        var climb = root.TryGetProperty("climb_speed_mps", out var cs) ? cs.GetDouble() : 7.6923;
        var desc = root.TryGetProperty("descent_speed_mps", out var ds) ? ds.GetDouble() : 7.6923;

        var grid = new float[rows, cols];
        var gridEl = root.GetProperty("grid");
        for (var r = 0; r < rows && r < gridEl.GetArrayLength(); r++)
        {
            var rowEl = gridEl[r];
            for (var col = 0; col < cols && col < rowEl.GetArrayLength(); col++)
                grid[r, col] = (float)rowEl[col].GetDouble();
        }

        return new SproutValleyElevationMap(mapId, grid, minX, minZ, maxX, maxZ, upm, ceil, climb, desc);
    }

    public bool TrySampleAltitude(double worldX, double worldZ, out double altitude)
    {
        if (Cols < 2 || Rows < 2 || MaxX <= MinX || MaxZ <= MinZ)
        {
            altitude = 0;
            return false;
        }

        var u = Math.Clamp((worldX - MinX) / (MaxX - MinX), 0.0, 1.0) * (Cols - 1);
        var v = Math.Clamp((worldZ - MinZ) / (MaxZ - MinZ), 0.0, 1.0) * (Rows - 1);

        var c0 = (int)Math.Floor(u);
        var r0 = (int)Math.Floor(v);
        var c1 = Math.Min(c0 + 1, Cols - 1);
        var r1 = Math.Min(r0 + 1, Rows - 1);
        var tx = u - c0;
        var ty = v - r0;

        var z00 = _grid[r0, c0];
        var z10 = _grid[r0, c1];
        var z01 = _grid[r1, c0];
        var z11 = _grid[r1, c1];

        var top = z00 + (z10 - z00) * tx;
        var bot = z01 + (z11 - z01) * tx;
        altitude = top + (bot - top) * ty;
        return true;
    }

    public bool HasFlightClearance(double worldX, double worldZ, double targetAlt, double minClearanceMeters = 2.0)
    {
        if (!TrySampleAltitude(worldX, worldZ, out var groundAlt))
            return false;
        var clearanceUnits = minClearanceMeters * UnitsPerMeter;
        return targetAlt >= groundAlt + clearanceUnits && targetAlt <= CeilingZ - clearanceUnits;
    }
}
