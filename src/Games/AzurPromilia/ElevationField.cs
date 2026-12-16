using System.Text.Json;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

// Read-only elevation field for 3D route preview and altitude reference only.
// Per C1, reference elevation must never override live screen observation.
public sealed class ElevationReference
{
    private readonly float[] _grid;

    public string MapId { get; }
    public int SchemaVersion { get; }
    public double UnitsPerMeter { get; }
    public double ClimbSpeedMps { get; }
    public double DescentSpeedMps { get; }
    public double FastDropSpeedMps { get; }
    public double MinX { get; }
    public double MinY { get; }
    public double MaxX { get; }
    public double MaxY { get; }
    public int Cols { get; }
    public int Rows { get; }
    public double AltMin { get; }
    public double AltMax { get; }

    private ElevationReference(
        string mapId, int schemaVersion, double unitsPerMeter,
        double climbSpeedMps, double descentSpeedMps, double fastDropSpeedMps,
        double minX, double minY, double maxX, double maxY,
        int cols, int rows, double altMin, double altMax, float[] grid)
    {
        MapId = mapId;
        SchemaVersion = schemaVersion;
        UnitsPerMeter = unitsPerMeter;
        ClimbSpeedMps = climbSpeedMps;
        DescentSpeedMps = descentSpeedMps;
        FastDropSpeedMps = fastDropSpeedMps;
        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
        Cols = cols;
        Rows = rows;
        AltMin = altMin;
        AltMax = altMax;
        _grid = grid;
    }

    public double? SampleAtCenteredPixel(CenteredMapPixel pixel)
    {
        if (!double.IsFinite(pixel.X) || !double.IsFinite(pixel.Y)) return null;
        double fx = Math.Clamp(((pixel.X - MinX) / (MaxX - MinX)) * (Cols - 1), 0.0, Cols - 1.0);
        double fy = Math.Clamp(((MaxY - pixel.Y) / (MaxY - MinY)) * (Rows - 1), 0.0, Rows - 1.0);
        int c0 = (int)fx;
        int r0 = (int)fy;
        int c1 = Math.Min(Cols - 1, c0 + 1);
        int r1 = Math.Min(Rows - 1, r0 + 1);
        double tx = fx - c0;
        double ty = fy - r0;
        double top = _grid[r0 * Cols + c0] * (1.0 - tx) + _grid[r0 * Cols + c1] * tx;
        double bot = _grid[r1 * Cols + c0] * (1.0 - tx) + _grid[r1 * Cols + c1] * tx;
        double value = top * (1.0 - ty) + bot * ty;
        return double.IsFinite(value) ? value : null;
    }

    public double? SampleAt(WorldPoint position, AtlasInfo atlas)
    {
        if (atlas == null || MapIdCatalog.Normalize(atlas.Id) != MapId) return null;
        double px = position.X / atlas.MetersPerPixel;
        double py = position.Y / atlas.MetersPerPixel;
        return SampleAtCenteredPixel(new CenteredMapPixel(px - atlas.Width * 0.5, atlas.Height * 0.5 - py));
    }

    public static bool TryParseV91Json(string json, string expectedMapId, out ElevationReference? field, out string? error)
    {
        field = null;
        error = null;
        var expectedCanonical = MapIdCatalog.Normalize(expectedMapId);
        if (expectedCanonical is null)
        {
            error = "elevation.unsupportedMap";
            return false;
        }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            error = "elevation.invalidJson";
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "elevation.invalidJson";
                return false;
            }
            if (!TryReadInt(root, "schema", out int schema) || schema != 2)
            {
                error = "elevation.unsupportedSchema";
                return false;
            }
            string? rawId = root.TryGetProperty("map_id", out var idProp) && idProp.ValueKind == JsonValueKind.String
                ? idProp.GetString() : null;
            if (MapIdCatalog.Normalize(rawId) != expectedCanonical)
            {
                error = "elevation.mapMismatch";
                return false;
            }
            if (!TryReadInt(root, "cols", out int cols) || !TryReadInt(root, "rows", out int rows) ||
                cols < 2 || rows < 2 || cols > 4096 || rows > 4096)
            {
                error = "elevation.invalidDimensions";
                return false;
            }
            if (!root.TryGetProperty("bounds", out var bounds) || bounds.ValueKind != JsonValueKind.Array ||
                bounds.GetArrayLength() != 4 ||
                !TryReadArrayDouble(bounds, 0, out double minX) ||
                !TryReadArrayDouble(bounds, 1, out double minY) ||
                !TryReadArrayDouble(bounds, 2, out double maxX) ||
                !TryReadArrayDouble(bounds, 3, out double maxY) ||
                maxX <= minX || maxY <= minY)
            {
                error = "elevation.invalidBounds";
                return false;
            }
            if (!TryReadDouble(root, "units_per_meter", out double upm) || upm <= 0)
            {
                error = "elevation.invalidScale";
                return false;
            }
            if (!root.TryGetProperty("grid", out var gridProp) || gridProp.ValueKind != JsonValueKind.Array ||
                gridProp.GetArrayLength() != rows)
            {
                error = "elevation.invalidGrid";
                return false;
            }

            var grid = new float[rows * cols];
            int rowIndex = 0;
            foreach (var rowElem in gridProp.EnumerateArray())
            {
                if (rowElem.ValueKind != JsonValueKind.Array || rowElem.GetArrayLength() != cols)
                {
                    error = "elevation.invalidGridRow";
                    return false;
                }
                int colIndex = 0;
                foreach (var cellElem in rowElem.EnumerateArray())
                {
                    if (cellElem.ValueKind != JsonValueKind.Number || !cellElem.TryGetDouble(out double v) ||
                        !double.IsFinite(v))
                    {
                        error = "elevation.invalidGridCell";
                        return false;
                    }
                    grid[rowIndex * cols + colIndex] = (float)v;
                    colIndex++;
                }
                rowIndex++;
            }

            double climb = TryReadDouble(root, "climb_speed_mps", out double c) && c > 0 ? c : 0;
            double descent = TryReadDouble(root, "descent_speed_mps", out double d) && d > 0 ? d : 0;
            double fastDrop = TryReadDouble(root, "fast_drop_speed_mps", out double f) && f > 0 ? f : 0;
            double altMin = TryReadDouble(root, "alt_min", out double amin) ? amin : grid.Min();
            double altMax = TryReadDouble(root, "alt_max", out double amax) ? amax : grid.Max();

            field = new ElevationReference(
                expectedCanonical, schema, upm, climb, descent, fastDrop,
                minX, minY, maxX, maxY, cols, rows, altMin, altMax, grid);
            return true;
        }
    }

    private static bool TryReadInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number &&
               prop.TryGetInt32(out value);
    }

    private static bool TryReadDouble(JsonElement obj, string name, out double value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number &&
               prop.TryGetDouble(out value) && double.IsFinite(value);
    }

    private static bool TryReadArrayDouble(JsonElement arr, int index, out double value)
    {
        value = 0;
        var item = arr[index];
        return item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out value) && double.IsFinite(value);
    }
}

public sealed record ZCalPin(CenteredMapPixel CenteredPixel, WorldPoint Position, double AltitudeMeters);

// Read-only Z-calibration pin reference table for altitude reference only (never replaces live vision).
public sealed class ZCalPinTable
{
    public string MapId { get; }
    public string SchemaVersion { get; }
    public double UnitsPerMeter { get; }
    public double SpacingMeters { get; }
    public double MaxLocalSpanMeters { get; }
    public ZCalPin[] Pins { get; }

    private ZCalPinTable(
        string mapId, string schemaVersion, double unitsPerMeter,
        double spacingMeters, double maxLocalSpanMeters, ZCalPin[] pins)
    {
        MapId = mapId;
        SchemaVersion = schemaVersion;
        UnitsPerMeter = unitsPerMeter;
        SpacingMeters = spacingMeters;
        MaxLocalSpanMeters = maxLocalSpanMeters;
        Pins = pins;
    }

    public (ZCalPin Pin, double DistanceMeters)? FindNearest(WorldPoint position, double maxDistanceMeters = double.PositiveInfinity)
    {
        ZCalPin? best = null;
        double bestDist = maxDistanceMeters;
        foreach (var pin in Pins)
        {
            double d = position.DistanceTo(pin.Position);
            if (d <= bestDist)
            {
                bestDist = d;
                best = pin;
            }
        }
        return best is null ? null : (best, bestDist);
    }

    public static bool TryParseV91Json(
        string json,
        string expectedMapId,
        AtlasInfo atlas,
        out ZCalPinTable? table,
        out string? error)
    {
        table = null;
        error = null;
        var expectedCanonical = MapIdCatalog.Normalize(expectedMapId);
        if (expectedCanonical is null || atlas == null || MapIdCatalog.Normalize(atlas.Id) != expectedCanonical)
        {
            error = "zcal.mapMismatch";
            return false;
        }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            error = "zcal.invalidJson";
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "zcal.invalidJson";
                return false;
            }
            string schema = root.TryGetProperty("schema", out var sp) && sp.ValueKind == JsonValueKind.String
                ? (sp.GetString() ?? "").Trim() : "";
            if (schema != "z_cal_pins_v1")
            {
                error = "zcal.unsupportedSchema";
                return false;
            }
            string? rawId = root.TryGetProperty("map_id", out var idProp) && idProp.ValueKind == JsonValueKind.String
                ? idProp.GetString() : null;
            if (MapIdCatalog.Normalize(rawId) != expectedCanonical)
            {
                error = "zcal.mapMismatch";
                return false;
            }
            if (!root.TryGetProperty("units_per_meter", out var upmProp) || upmProp.ValueKind != JsonValueKind.Number ||
                !upmProp.TryGetDouble(out double upm) || !double.IsFinite(upm) || upm <= 0)
            {
                error = "zcal.invalidScale";
                return false;
            }
            if (!root.TryGetProperty("points", out var pts) || pts.ValueKind != JsonValueKind.Array)
            {
                error = "zcal.invalidPoints";
                return false;
            }

            List<ZCalPin> pins = [];
            foreach (var p in pts.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Array || p.GetArrayLength() < 3)
                {
                    error = "zcal.invalidPointEntry";
                    return false;
                }
                if (p[0].ValueKind != JsonValueKind.Number || p[1].ValueKind != JsonValueKind.Number ||
                    p[2].ValueKind != JsonValueKind.Number ||
                    !p[0].TryGetDouble(out double mx) || !p[1].TryGetDouble(out double my) ||
                    !p[2].TryGetDouble(out double alt) ||
                    !double.IsFinite(mx) || !double.IsFinite(my) || !double.IsFinite(alt))
                {
                    error = "zcal.invalidPointCoord";
                    return false;
                }
                double px = mx + atlas.Width * 0.5;
                double py = atlas.Height * 0.5 - my;
                var world = new WorldPoint(px * atlas.MetersPerPixel, py * atlas.MetersPerPixel);
                if (!atlas.Contains(world))
                {
                    error = "zcal.pointOutOfBounds";
                    return false;
                }
                pins.Add(new ZCalPin(new CenteredMapPixel(mx, my), world, alt));
            }

            double spacing = root.TryGetProperty("spacing_m", out var spm) && spm.ValueKind == JsonValueKind.Number &&
                             spm.TryGetDouble(out double sv) && double.IsFinite(sv) ? sv : 0;
            double maxSpan = root.TryGetProperty("max_local_span_m", out var mls) && mls.ValueKind == JsonValueKind.Number &&
                             mls.TryGetDouble(out double mv) && double.IsFinite(mv) ? mv : 0;

            table = new ZCalPinTable(expectedCanonical, schema, upm, spacing, maxSpan, [.. pins]);
            return true;
        }
    }
}
