using System.Security.Cryptography;
using System.Text.Json;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public enum NavCellKind : byte
{
    Unwalkable = 0,
    Water = 1,
    ClimbLedge = 2,
    Ground = 3,
    Road = 4
}

public sealed record NavMaskMeta(
    string MapId,
    int Width,
    int Height,
    double CellMeters,
    double XMin,
    double ZMin,
    double Scale,
    double OffsetX,
    double OffsetZ,
    string? ExpectedSha256 = null);

// Pre-baked 2D ground navigation mask (0=unwalkable, 1=water, 2=climb_ledge, 3=ground, 4=road).
// Ground-only layer: flight legs must never be gated by ground walkability.
public sealed class NavMask
{
    private readonly byte[] _cells;

    public NavMaskMeta Meta { get; }
    public string Sha256 { get; }

    private NavMask(NavMaskMeta meta, byte[] cells, string sha256)
    {
        Meta = meta;
        _cells = cells;
        Sha256 = sha256;
    }

    public static string ComputeSha256(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static bool VerifySha256(ReadOnlySpan<byte> bytes, string expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex)) return false;
        return string.Equals(ComputeSha256(bytes), expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryCreate(
        NavMaskMeta meta,
        byte[] cells,
        out NavMask? mask,
        out string? error,
        ReadOnlySpan<byte> sourcePayloadForHash = default)
    {
        mask = null;
        error = null;
        if (meta == null)
        {
            error = "nav.missingMeta";
            return false;
        }
        var canonical = MapIdCatalog.Normalize(meta.MapId);
        if (canonical is null)
        {
            error = "nav.unsupportedMap";
            return false;
        }
        if (meta.Width is <= 0 or > 16384 || meta.Height is <= 0 or > 16384)
        {
            error = "nav.invalidDimensions";
            return false;
        }
        if (!double.IsFinite(meta.CellMeters) || meta.CellMeters <= 0 ||
            !double.IsFinite(meta.Scale) || meta.Scale <= 0 ||
            !double.IsFinite(meta.XMin) || !double.IsFinite(meta.ZMin) ||
            !double.IsFinite(meta.OffsetX) || !double.IsFinite(meta.OffsetZ))
        {
            error = "nav.invalidTransform";
            return false;
        }
        long expectedLength = (long)meta.Width * meta.Height;
        if (cells == null || cells.LongLength != expectedLength)
        {
            error = "nav.sizeMismatch";
            return false;
        }

        var hashInput = sourcePayloadForHash.IsEmpty ? cells : sourcePayloadForHash;
        string actualHash = ComputeSha256(hashInput);
        if (!string.IsNullOrWhiteSpace(meta.ExpectedSha256) &&
            !string.Equals(actualHash, meta.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            error = "nav.sha256Mismatch";
            return false;
        }

        mask = new NavMask(meta with { MapId = canonical }, (byte[])cells.Clone(), actualHash);
        return true;
    }

    public static bool TryParseMetaJson(string json, string expectedMapId, out NavMaskMeta? meta, out string? error)
    {
        meta = null;
        error = null;
        var expectedCanonical = MapIdCatalog.Normalize(expectedMapId);
        if (expectedCanonical is null)
        {
            error = "nav.unsupportedMap";
            return false;
        }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            error = "nav.invalidJson";
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "nav.invalidJson";
                return false;
            }
            string? rawId = root.TryGetProperty("map_id", out var idProp) && idProp.ValueKind == JsonValueKind.String
                ? idProp.GetString() : null;
            var actualCanonical = MapIdCatalog.Normalize(rawId);
            if (actualCanonical != expectedCanonical)
            {
                error = "nav.mapMismatch";
                return false;
            }

            if (!TryReadInt(root, "gw", out int gw) || !TryReadInt(root, "gh", out int gh) ||
                !TryReadDouble(root, "cell_m", out double cellM) ||
                !TryReadDouble(root, "xmin", out double xmin) ||
                !TryReadDouble(root, "zmin", out double zmin) ||
                !TryReadDouble(root, "scale", out double scale) ||
                !TryReadDouble(root, "ox", out double ox) ||
                !TryReadDouble(root, "oz", out double oz))
            {
                error = "nav.missingField";
                return false;
            }

            string? sha256 = root.TryGetProperty("sha256", out var shaProp) && shaProp.ValueKind == JsonValueKind.String
                ? shaProp.GetString() : null;

            meta = new NavMaskMeta(actualCanonical, gw, gh, cellM, xmin, zmin, scale, ox, oz, sha256);
            return true;
        }
    }

    public bool MatchesAtlas(AtlasInfo atlas, double scaleTolerance = 1e-3)
    {
        if (atlas == null) return false;
        if (MapIdCatalog.Normalize(atlas.Id) != Meta.MapId) return false;
        return Math.Abs(1.0 / Meta.Scale - atlas.MetersPerPixel) <= scaleTolerance;
    }

    public (int Row, int Col) WorldToCell(WorldPoint position, AtlasInfo atlas)
    {
        double px = position.X / atlas.MetersPerPixel;
        double py = position.Y / atlas.MetersPerPixel;
        double mx = px - atlas.Width * 0.5;
        double my = atlas.Height * 0.5 - py;
        double wx = mx / Meta.Scale + Meta.OffsetX;
        double wz = my / Meta.Scale + Meta.OffsetZ;
        int col = (int)Math.Round((wx - Meta.XMin) / Meta.CellMeters);
        int row = (int)Math.Round((wz - Meta.ZMin) / Meta.CellMeters);
        return (row, col);
    }

    public NavCellKind SampleCell(int row, int col)
    {
        if (row < 0 || row >= Meta.Height || col < 0 || col >= Meta.Width) return NavCellKind.Unwalkable;
        byte value = _cells[row * Meta.Width + col];
        return value <= (byte)NavCellKind.Road ? (NavCellKind)value : NavCellKind.Unwalkable;
    }

    public NavCellKind SampleAt(WorldPoint position, AtlasInfo atlas)
    {
        var (r, c) = WorldToCell(position, atlas);
        return SampleCell(r, c);
    }

    public bool IsWalkable(WorldPoint position, AtlasInfo atlas, bool allowLedge = true)
    {
        var kind = SampleAt(position, atlas);
        return allowLedge ? kind >= NavCellKind.ClimbLedge : kind >= NavCellKind.Ground;
    }

    public bool IsRoad(WorldPoint position, AtlasInfo atlas) =>
        SampleAt(position, atlas) == NavCellKind.Road;

    public bool SegmentWalkable(WorldPoint a, WorldPoint b, AtlasInfo atlas, bool allowLedge = true)
    {
        double distance = a.DistanceTo(b);
        double step = Math.Max(0.25, Meta.CellMeters * 0.5);
        int samples = Math.Max(1, (int)Math.Ceiling(distance / step));
        for (int i = 0; i <= samples; i++)
        {
            double t = (double)i / samples;
            if (!IsWalkable(Geometry.Lerp(a, b, t), atlas, allowLedge)) return false;
        }
        return true;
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
}
