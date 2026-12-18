using System.Buffers.Binary;
using System.IO.Compression;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

/// <summary>
/// Desensitized v92 navigation mesh pack (APNV) with optional road/obstacle/air-wall overlay (APGR).
/// Pure C# reader loaded strictly from the local user data directory; never bundled in source control.
/// </summary>
public sealed class NavMeshPack
{
    private const byte TagGround = 0;
    private const byte TagWater = 1;
    private const byte TagRoad = 4;

    private const byte FlagLandPassable = 1 << 0;
    private const byte FlagPassable = 1 << 1;
    private const byte FlagRoad = 1 << 2;
    private const byte FlagAirWall = 1 << 3;

    private const ushort InvalidQ16 = 65535;
    private const int ApnvHeaderBytes = 16;
    private const int ApnvMetaBytes = 80;
    private const int ApgrHeaderBytes = 8;

    private readonly byte[] _tags;
    private readonly ushort[] _groundQ16;
    private readonly ushort[] _obsQ16;
    private readonly byte[] _flags;
    private readonly byte[] _wallDist;
    private readonly float[] _penalty;

    public string MapId { get; }
    public int SceneId { get; }
    public int GridWidth { get; }
    public float CellMeters { get; }
    public float XMin { get; }
    public float ZMin { get; }
    public double Scale { get; }
    public double OriginX { get; }
    public double OriginZ { get; }
    public float GroundMin { get; }
    public float GroundStep { get; }
    public float ObsMin { get; }
    public float ObsStep { get; }
    public int TreeCount { get; }
    public bool HasGraphOverlay { get; private set; }

    private NavMeshPack(
        string mapId, int sceneId, int gridWidth, float cellMeters, float xMin, float zMin,
        double scale, double originX, double originZ,
        float groundMin, float groundStep, float obsMin, float obsStep,
        byte[] tags, ushort[] groundQ16, ushort[] obsQ16, int treeCount,
        byte[] flags, byte[] wallDist, float[] penalty)
    {
        MapId = mapId;
        SceneId = sceneId;
        GridWidth = gridWidth;
        CellMeters = cellMeters;
        XMin = xMin;
        ZMin = zMin;
        Scale = scale;
        OriginX = originX;
        OriginZ = originZ;
        GroundMin = groundMin;
        GroundStep = groundStep;
        ObsMin = obsMin;
        ObsStep = obsStep;
        _tags = tags;
        _groundQ16 = groundQ16;
        _obsQ16 = obsQ16;
        TreeCount = treeCount;
        _flags = flags;
        _wallDist = wallDist;
        _penalty = penalty;
    }

    public static int? SceneIdFor(string? mapId) => mapId switch
    {
        "sprout-valley" or "sprout_valley" => 100,
        "felis" => 101,
        _ => null
    };

    public static bool TryGetTransform(string mapId, out double scale, out double ox, out double oz)
    {
        switch (mapId)
        {
            case "sprout-valley":
            case "sprout_valley":
                scale = 3.900952;
                ox = 11.0;
                oz = -44.0;
                return true;
            case "felis":
                scale = 3.2768;
                ox = 600.0;
                oz = 600.0;
                return true;
            default:
                scale = 1.0;
                ox = 0.0;
                oz = 0.0;
                return false;
        }
    }

    /// <summary>
    /// Searches the local user data directory for a matching APNV pack (and optional APGR overlay).
    /// Returns null when no local pack is installed.
    /// </summary>
    public static NavMeshPack? TryLoadForMap(string home, string mapId)
    {
        if (string.IsNullOrWhiteSpace(home) || SceneIdFor(mapId) is not { } sid) return null;
        string mapDir = Path.Combine(home, "maps", mapId);
        string packDir = Path.Combine(home, "nav_packs");
        string? apnvPath = FirstExisting(
            Path.Combine(mapDir, "nav.apnav"),
            Path.Combine(mapDir, $"nav_{sid}.apnav"),
            Path.Combine(packDir, $"nav_{sid}.apnav"));
        if (apnvPath == null) return null;

        string? apgrPath = FirstExisting(
            Path.Combine(mapDir, "nav_graph.apgr"),
            Path.Combine(mapDir, $"nav_graph_{sid}.apgr"),
            Path.Combine(packDir, $"nav_graph_{sid}.apgr"));

        return LoadFromFiles(mapId, apnvPath, apgrPath);
    }

    private static string? FirstExisting(params string[] candidates)
    {
        foreach (string path in candidates)
            if (File.Exists(path)) return path;
        return null;
    }

    public static NavMeshPack LoadFromFiles(string mapId, string apnvPath, string? apgrPath = null)
    {
        byte[] apnv = File.ReadAllBytes(apnvPath);
        byte[]? apgr = apgrPath != null && File.Exists(apgrPath) ? File.ReadAllBytes(apgrPath) : null;
        return Parse(mapId, apnv, apgr);
    }

    public static NavMeshPack Parse(string mapId, ReadOnlySpan<byte> apnvBlob, ReadOnlySpan<byte> apgrBlob = default)
    {
        if (!TryGetTransform(mapId, out double scale, out double ox, out double oz))
            throw new DataError("nav.meshUnsupportedMap");
        return Parse(mapId, apnvBlob, scale, ox, oz, apgrBlob);
    }

    public static NavMeshPack Parse(
        string mapId, ReadOnlySpan<byte> apnvBlob,
        double scale, double originX, double originZ,
        ReadOnlySpan<byte> apgrBlob = default)
    {
        if (apnvBlob.Length < ApnvHeaderBytes) throw new DataError("nav.meshInvalid");
        if (apnvBlob[0] != (byte)'A' || apnvBlob[1] != (byte)'P' || apnvBlob[2] != (byte)'N' || apnvBlob[3] != (byte)'V')
            throw new DataError("nav.meshInvalid");
        ushort ver = BinaryPrimitives.ReadUInt16LittleEndian(apnvBlob[4..6]);
        ushort sceneId = BinaryPrimitives.ReadUInt16LittleEndian(apnvBlob[6..8]);
        uint rawLen = BinaryPrimitives.ReadUInt32LittleEndian(apnvBlob[8..12]);
        uint compLen = BinaryPrimitives.ReadUInt32LittleEndian(apnvBlob[12..16]);
        if (ver != 1 || rawLen < ApnvMetaBytes || compLen == 0 || (long)ApnvHeaderBytes + compLen > apnvBlob.Length)
            throw new DataError("nav.meshInvalid");

        byte[] payload = DecompressZlib(apnvBlob.Slice(ApnvHeaderBytes, (int)compLen), (int)rawLen);
        if (payload.Length < rawLen) throw new DataError("nav.meshInvalid");
        var span = payload.AsSpan();

        int o = 0;
        ushort gw = ReadU16(span, ref o);
        ushort cellMm = ReadU16(span, ref o);
        ushort fw = ReadU16(span, ref o);
        _ = ReadU16(span, ref o); // fcellMm
        float xmin = ReadF32(span, ref o);
        float zmin = ReadF32(span, ref o);
        _ = ReadU16(span, ref o); // reserved
        _ = ReadF32(span, ref o); // fx0
        _ = ReadF32(span, ref o); // fz0
        ushort nVs = ReadU16(span, ref o);
        ushort nTs = ReadU16(span, ref o);
        float gMin = ReadF32(span, ref o);
        float gStep = ReadF32(span, ref o);
        float oMin = ReadF32(span, ref o);
        float oStep = ReadF32(span, ref o);
        _ = ReadF32(span, ref o); // fhMin
        _ = ReadF32(span, ref o); // fhStep
        uint nVerts = ReadU32(span, ref o);
        uint nTris = ReadU32(span, ref o);
        uint nInst = ReadU32(span, ref o);
        uint nTrees = ReadU32(span, ref o);
        _ = ReadU32(span, ref o); // rawTotal
        _ = ReadU32(span, ref o); // totalTris

        if (gw == 0 || gw > 4096 || cellMm == 0) throw new DataError("nav.meshInvalid");
        float cell = cellMm / 1000f;
        int cells = gw * gw;
        int fineCells = fw * fw;

        long required = (long)o
            + cells
            + (long)cells * 2
            + (long)cells * 2
            + (long)fineCells * 2
            + (long)nVs * 4
            + (long)nTs * 4
            + (long)nVerts * 12
            + (long)nTris * 4
            + (long)nInst * 17 * 4
            + (long)nTrees * 5 * 4;
        if (required > payload.Length) throw new DataError("nav.meshInvalid");

        byte[] tags = span.Slice(o, cells).ToArray();
        o += cells;

        ushort[] groundQ16 = ReadU16Array(span, ref o, cells);
        ushort[] obsQ16 = ReadU16Array(span, ref o, cells);

        o += checked((int)((long)fineCells * 2 + (long)nVs * 4 + (long)nTs * 4 + (long)nVerts * 12
            + (long)nTris * 4 + (long)nInst * 17 * 4));

        var flags = new byte[cells];
        var penalty = new float[cells];
        var hardBlock = new bool[cells];

        for (int i = 0; i < cells; i++)
        {
            byte t = tags[i];
            byte f = 0;
            if (t is TagGround or TagRoad) f |= FlagLandPassable | FlagPassable;
            else if (t == TagWater) f |= FlagPassable;
            if (t == TagRoad) f |= FlagRoad;
            flags[i] = f;
        }

        bool hasGraph = false;
        if (!apgrBlob.IsEmpty)
        {
            ApplyGraphOverlay(apgrBlob, gw, xmin, zmin, cell, scale, originX, originZ, flags, hardBlock, penalty);
            hasGraph = true;
        }

        double safeScale = Math.Max(1e-6, scale);
        for (uint t = 0; t < nTrees; t++)
        {
            float mx = ReadF32(span, ref o);
            _ = ReadF32(span, ref o);
            float my = ReadF32(span, ref o);
            float rMap = ReadF32(span, ref o);
            _ = ReadF32(span, ref o);

            if (!TryMapPixelToCell(mx, my, gw, xmin, zmin, cell, safeScale, originX, originZ, out int rr, out int cc))
                continue;
            double rMeters = rMap / safeScale;
            bool onRoad = (flags[rr * gw + cc] & FlagRoad) != 0;
            if (!onRoad)
            {
                int coreC = Math.Max(0, (int)Math.Round(Math.Min(2.8, rMeters * 0.45) / cell));
                MarkBox(hardBlock, gw, rr, cc, coreC, true);
            }
            int padC = Math.Max(1, (int)Math.Round(Math.Min(4.0, rMeters * 0.8 + 1.2) / cell));
            MaxBox(penalty, gw, rr, cc, padC, 2.5f);
        }

        for (int i = 0; i < cells; i++)
        {
            if (hardBlock[i] || (flags[i] & FlagAirWall) != 0)
                flags[i] &= unchecked((byte)~(FlagLandPassable | FlagPassable));
        }

        byte[] wallDist = ComputeWallDistance(flags, gw);

        return new NavMeshPack(
            mapId, sceneId, gw, cell, xmin, zmin, safeScale, originX, originZ,
            gMin, gStep, oMin, oStep, tags, groundQ16, obsQ16, (int)nTrees,
            flags, wallDist, penalty)
        {
            HasGraphOverlay = hasGraph
        };
    }

    public bool TryWorldToCell(AtlasInfo atlas, WorldPoint p, out int row, out int col)
    {
        if (atlas.MetersPerPixel <= 0 || atlas.Width <= 0 || atlas.Height <= 0)
        {
            row = col = 0;
            return false;
        }
        double mx = p.X / atlas.MetersPerPixel - atlas.Width / 2d;
        double my = atlas.Height / 2d - p.Y / atlas.MetersPerPixel;
        return TryMapPixelToCell(mx, my, GridWidth, XMin, ZMin, CellMeters, Scale, OriginX, OriginZ, out row, out col);
    }

    public WorldPoint CellToWorld(AtlasInfo atlas, int row, int col)
    {
        double wx = XMin + col * (double)CellMeters;
        double wz = ZMin + row * (double)CellMeters;
        double mx = (wx - OriginX) * Scale;
        double my = (wz - OriginZ) * Scale;
        return new(
            (atlas.Width / 2d + mx) * atlas.MetersPerPixel,
            (atlas.Height / 2d - my) * atlas.MetersPerPixel);
    }

    public bool IsWalkable(AtlasInfo atlas, WorldPoint p) =>
        TryWorldToCell(atlas, p, out int r, out int c) && IsCellWalkable(r, c);

    public bool IsRoad(AtlasInfo atlas, WorldPoint p) =>
        TryWorldToCell(atlas, p, out int r, out int c) && (_flags[r * GridWidth + c] & FlagRoad) != 0;

    public bool TryGroundHeight(AtlasInfo atlas, WorldPoint p, out float height)
    {
        if (TryWorldToCell(atlas, p, out int r, out int c)) return TryCellGroundHeight(r, c, out height);
        height = 0;
        return false;
    }

    public bool TryObstacleHeight(AtlasInfo atlas, WorldPoint p, out float height)
    {
        if (TryWorldToCell(atlas, p, out int r, out int c))
        {
            ushort q = _obsQ16[r * GridWidth + c];
            if (q != InvalidQ16)
            {
                height = ObsMin + q * ObsStep;
                return true;
            }
        }
        height = 0;
        return false;
    }

    public double StepCostMultiplier(AtlasInfo atlas, WorldPoint p)
    {
        if (!TryWorldToCell(atlas, p, out int r, out int c)) return 4.0;
        int idx = r * GridWidth + c;
        byte f = _flags[idx];
        double mult = (f & FlagRoad) != 0 ? 0.58 : 1.0;
        if ((f & FlagLandPassable) == 0) mult *= 2.4;
        byte wd = _wallDist[idx];
        if (wd <= 1) mult += 0.9;
        else if (wd == 2) mult += 0.35;
        float pen = _penalty[idx];
        if (pen > 0f) mult += pen * 0.35;
        return mult;
    }

    public bool SegmentWalkable(AtlasInfo atlas, WorldPoint a, WorldPoint b, float maxStepHeight = 2.0f)
    {
        if (!TryWorldToCell(atlas, a, out int r0, out int c0) ||
            !TryWorldToCell(atlas, b, out int r1, out int c1))
            return false;
        if (!IsCellPassable(r0, c0) || !IsCellPassable(r1, c1)) return false;

        int steps = Math.Max(1, Math.Max(Math.Abs(r1 - r0), Math.Abs(c1 - c0)));
        bool hasPrev = TryCellGroundHeight(r0, c0, out float prevH);
        for (int k = 1; k <= steps; k++)
        {
            int rr = (int)Math.Round(r0 + (r1 - r0) * (double)k / steps);
            int cc = (int)Math.Round(c0 + (c1 - c0) * (double)k / steps);
            if (!IsCellPassable(rr, cc)) return false;
            if (TryCellGroundHeight(rr, cc, out float h))
            {
                if (hasPrev && Math.Abs(h - prevH) > maxStepHeight) return false;
                prevH = h;
                hasPrev = true;
            }
        }
        return true;
    }

    public bool SegmentLineOfSight(AtlasInfo atlas, WorldPoint a, WorldPoint b)
    {
        if (!TryWorldToCell(atlas, a, out int r0, out int c0) ||
            !TryWorldToCell(atlas, b, out int r1, out int c1))
            return false;
        int steps = Math.Max(Math.Abs(r1 - r0), Math.Abs(c1 - c0));
        if (steps == 0) return IsCellWalkable(r0, c0);
        bool hasPrev = TryCellGroundHeight(r0, c0, out float prevH);
        for (int k = 1; k <= steps; k++)
        {
            int rr = (int)Math.Round(r0 + (r1 - r0) * (double)k / steps);
            int cc = (int)Math.Round(c0 + (c1 - c0) * (double)k / steps);
            int idx = rr * GridWidth + cc;
            if ((_flags[idx] & FlagLandPassable) == 0) return false;
            if (k < steps && (_wallDist[idx] < 2 || _penalty[idx] >= 1.5f)) return false;
            if (TryCellGroundHeight(rr, cc, out float h))
            {
                if (hasPrev && Math.Abs(h - prevH) > 1.15f) return false;
                prevH = h;
                hasPrev = true;
            }
        }
        return true;
    }

    public WorldPoint? SnapWalkable(AtlasInfo atlas, WorldPoint p, int maxRadiusCells = 12)
    {
        if (!TryWorldToCell(atlas, p, out int r0, out int c0)) return null;
        if (IsCellWalkable(r0, c0)) return p;
        int bestR = -1, bestC = -1;
        int bestD2 = int.MaxValue;
        for (int rad = 1; rad <= maxRadiusCells; rad++)
        {
            int rMin = Math.Max(0, r0 - rad), rMax = Math.Min(GridWidth - 1, r0 + rad);
            int cMin = Math.Max(0, c0 - rad), cMax = Math.Min(GridWidth - 1, c0 + rad);
            for (int r = rMin; r <= rMax; r++)
            {
                for (int c = cMin; c <= cMax; c++)
                {
                    if (r != rMin && r != rMax && c != cMin && c != cMax) continue;
                    if (!IsCellWalkable(r, c)) continue;
                    int dr = r - r0, dc = c - c0;
                    int d2 = dr * dr + dc * dc;
                    if (d2 < bestD2)
                    {
                        bestD2 = d2;
                        bestR = r;
                        bestC = c;
                    }
                }
            }
            if (bestR >= 0) return CellToWorld(atlas, bestR, bestC);
        }
        return null;
    }

    private bool IsCellWalkable(int r, int c)
    {
        int idx = r * GridWidth + c;
        return (_flags[idx] & FlagLandPassable) != 0 && _groundQ16[idx] != InvalidQ16;
    }

    private bool IsCellPassable(int r, int c)
    {
        int idx = r * GridWidth + c;
        return (_flags[idx] & FlagPassable) != 0 && _groundQ16[idx] != InvalidQ16;
    }

    private bool TryCellGroundHeight(int r, int c, out float height)
    {
        ushort q = _groundQ16[r * GridWidth + c];
        if (q == InvalidQ16)
        {
            height = 0;
            return false;
        }
        height = GroundMin + q * GroundStep;
        return true;
    }

    private static bool TryMapPixelToCell(
        double mx, double my, int gw, float xmin, float zmin, float cell,
        double scale, double ox, double oz, out int row, out int col)
    {
        double wx = mx / scale + ox;
        double wz = my / scale + oz;
        int c = (int)Math.Round((wx - xmin) / cell);
        int r = (int)Math.Round((wz - zmin) / cell);
        if (r < 0 || r >= gw || c < 0 || c >= gw)
        {
            row = col = 0;
            return false;
        }
        row = r;
        col = c;
        return true;
    }

    private static void ApplyGraphOverlay(
        ReadOnlySpan<byte> blob, int gw, float xmin, float zmin, float cell,
        double scale, double ox, double oz, byte[] flags, bool[] hardBlock, float[] penalty)
    {
        if (blob.Length < ApgrHeaderBytes) throw new DataError("nav.meshInvalid");
        if (blob[0] != (byte)'A' || blob[1] != (byte)'P' || blob[2] != (byte)'G' || blob[3] != (byte)'R')
            throw new DataError("nav.meshInvalid");
        ushort ver = BinaryPrimitives.ReadUInt16LittleEndian(blob[4..6]);
        if (ver != 1) throw new DataError("nav.meshInvalid");

        byte[] payload = DecompressZlib(blob[ApgrHeaderBytes..], expectedSize: 0);
        var span = payload.AsSpan();
        int o = 0;
        if (span.Length < 24) throw new DataError("nav.meshInvalid");
        _ = ReadU32(span, ref o);
        _ = ReadF32(span, ref o);
        _ = ReadF32(span, ref o);
        _ = ReadF32(span, ref o);
        _ = ReadF32(span, ref o);

        double safeScale = Math.Max(1e-6, scale);

        uint nRoads = ReadU32(span, ref o);
        for (uint i = 0; i < nRoads; i++)
        {
            if (o + 3 > span.Length) throw new DataError("nav.meshInvalid");
            byte kind = span[o++];
            ushort nPts = ReadU16(span, ref o);
            if (o + nPts * 12 > span.Length) throw new DataError("nav.meshInvalid");
            int thickness = kind == 2 ? 1 : 0;
            int prevR = -1, prevC = -1;
            for (int p = 0; p < nPts; p++)
            {
                float mx = ReadF32(span, ref o);
                float my = ReadF32(span, ref o);
                _ = ReadF32(span, ref o);
                if (TryMapPixelToCell(mx, my, gw, xmin, zmin, cell, safeScale, ox, oz, out int r, out int c))
                {
                    if (prevR >= 0) RasterizeLine(flags, gw, prevR, prevC, r, c, FlagRoad, thickness);
                    else MarkFlagBox(flags, gw, r, c, thickness, FlagRoad);
                    prevR = r;
                    prevC = c;
                }
                else prevR = prevC = -1;
            }
        }

        if (o + 4 > span.Length) return;
        uint nObs = ReadU32(span, ref o);
        if (o + (long)nObs * 20 > span.Length) throw new DataError("nav.meshInvalid");
        for (uint i = 0; i < nObs; i++)
        {
            float mx = ReadF32(span, ref o);
            float my = ReadF32(span, ref o);
            _ = ReadF32(span, ref o);
            float rMap = ReadF32(span, ref o);
            int kind = (int)Math.Round(ReadF32(span, ref o));
            if (!TryMapPixelToCell(mx, my, gw, xmin, zmin, cell, safeScale, ox, oz, out int rr, out int cc))
                continue;
            double rMeters = rMap / safeScale;
            if (kind is 0 or 1 or 3)
            {
                if (rMeters < 0.40) continue;
                bool onRoad = (flags[rr * gw + cc] & FlagRoad) != 0;
                if (rMeters >= 1.15 && !onRoad)
                {
                    int radC = Math.Max(1, (int)Math.Round(Math.Min(3.0, rMeters * 0.65) / cell));
                    MarkBox(hardBlock, gw, rr, cc, radC, true);
                }
                int padC = Math.Max(1, (int)Math.Round((rMeters + 1.6) / cell));
                MaxBox(penalty, gw, rr, cc, padC, 2.2f);
                penalty[rr * gw + cc] = Math.Max(penalty[rr * gw + cc], 5.5f);
            }
            else if (kind is 2 or 4)
            {
                penalty[rr * gw + cc] = Math.Max(penalty[rr * gw + cc], 0.8f);
            }
        }

        if (o + 4 > span.Length) return;
        uint nGates = ReadU32(span, ref o);
        for (uint i = 0; i < nGates; i++)
        {
            if (o + 3 > span.Length) throw new DataError("nav.meshInvalid");
            byte gkind = span[o++];
            ushort nPts = ReadU16(span, ref o);
            if (o + nPts * 8 > span.Length) throw new DataError("nav.meshInvalid");
            int firstR = -1, firstC = -1, prevR = -1, prevC = -1;
            for (int p = 0; p < nPts; p++)
            {
                float mx = ReadF32(span, ref o);
                float my = ReadF32(span, ref o);
                if (TryMapPixelToCell(mx, my, gw, xmin, zmin, cell, safeScale, ox, oz, out int r, out int c))
                {
                    if (firstR < 0) { firstR = r; firstC = c; }
                    if (prevR >= 0) RasterizeLine(flags, gw, prevR, prevC, r, c, FlagAirWall, 1);
                    else MarkFlagBox(flags, gw, r, c, 1, FlagAirWall);
                    prevR = r;
                    prevC = c;
                }
                else prevR = prevC = -1;
            }
            if ((gkind & 1) != 0 && firstR >= 0 && prevR >= 0)
                RasterizeLine(flags, gw, prevR, prevC, firstR, firstC, FlagAirWall, 1);
        }
    }

    private static void RasterizeLine(byte[] flags, int gw, int r0, int c0, int r1, int c1, byte flag, int radius)
    {
        int steps = Math.Max(1, Math.Max(Math.Abs(r1 - r0), Math.Abs(c1 - c0)));
        for (int k = 0; k <= steps; k++)
        {
            int r = (int)Math.Round(r0 + (r1 - r0) * (double)k / steps);
            int c = (int)Math.Round(c0 + (c1 - c0) * (double)k / steps);
            MarkFlagBox(flags, gw, r, c, radius, flag);
        }
    }

    private static void MarkFlagBox(byte[] flags, int gw, int r, int c, int rad, byte flag)
    {
        int r0 = Math.Max(0, r - rad), r1 = Math.Min(gw - 1, r + rad);
        int c0 = Math.Max(0, c - rad), c1 = Math.Min(gw - 1, c + rad);
        for (int rr = r0; rr <= r1; rr++)
        {
            int rowBase = rr * gw;
            for (int cc = c0; cc <= c1; cc++) flags[rowBase + cc] |= flag;
        }
    }

    private static void MarkBox(bool[] grid, int gw, int r, int c, int rad, bool value)
    {
        int r0 = Math.Max(0, r - rad), r1 = Math.Min(gw - 1, r + rad);
        int c0 = Math.Max(0, c - rad), c1 = Math.Min(gw - 1, c + rad);
        for (int rr = r0; rr <= r1; rr++)
        {
            int rowBase = rr * gw;
            for (int cc = c0; cc <= c1; cc++) grid[rowBase + cc] = value;
        }
    }

    private static void MaxBox(float[] grid, int gw, int r, int c, int rad, float value)
    {
        int r0 = Math.Max(0, r - rad), r1 = Math.Min(gw - 1, r + rad);
        int c0 = Math.Max(0, c - rad), c1 = Math.Min(gw - 1, c + rad);
        for (int rr = r0; rr <= r1; rr++)
        {
            int rowBase = rr * gw;
            for (int cc = c0; cc <= c1; cc++)
                if (grid[rowBase + cc] < value) grid[rowBase + cc] = value;
        }
    }

    private static byte[] ComputeWallDistance(byte[] flags, int gw)
    {
        int cells = gw * gw;
        var dist = new byte[cells];
        for (int i = 0; i < cells; i++)
            dist[i] = (flags[i] & FlagLandPassable) != 0 ? (byte)255 : (byte)0;

        for (int r = 0; r < gw; r++)
        {
            int rowBase = r * gw;
            for (int c = 0; c < gw; c++)
            {
                int idx = rowBase + c;
                int d = dist[idx];
                if (d == 0) continue;
                if (r > 0) d = Math.Min(d, dist[idx - gw] + 1);
                if (c > 0) d = Math.Min(d, dist[idx - 1] + 1);
                if (r > 0 && c > 0) d = Math.Min(d, dist[idx - gw - 1] + 1);
                if (r > 0 && c + 1 < gw) d = Math.Min(d, dist[idx - gw + 1] + 1);
                dist[idx] = (byte)Math.Min(255, d);
            }
        }
        for (int r = gw - 1; r >= 0; r--)
        {
            int rowBase = r * gw;
            for (int c = gw - 1; c >= 0; c--)
            {
                int idx = rowBase + c;
                int d = dist[idx];
                if (d == 0) continue;
                if (r + 1 < gw) d = Math.Min(d, dist[idx + gw] + 1);
                if (c + 1 < gw) d = Math.Min(d, dist[idx + 1] + 1);
                if (r + 1 < gw && c + 1 < gw) d = Math.Min(d, dist[idx + gw + 1] + 1);
                if (r + 1 < gw && c > 0) d = Math.Min(d, dist[idx + gw - 1] + 1);
                dist[idx] = (byte)Math.Min(255, d);
            }
        }
        return dist;
    }

    private static byte[] DecompressZlib(ReadOnlySpan<byte> compressed, int expectedSize)
    {
        try
        {
            using var input = new MemoryStream(compressed.ToArray(), writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = expectedSize > 0 ? new MemoryStream(expectedSize) : new MemoryStream();
            zlib.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new DataError("nav.meshInvalid", ex);
        }
    }

    private static ushort ReadU16(ReadOnlySpan<byte> s, ref int o)
    {
        ushort v = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(o, 2));
        o += 2;
        return v;
    }

    private static uint ReadU32(ReadOnlySpan<byte> s, ref int o)
    {
        uint v = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o, 4));
        o += 4;
        return v;
    }

    private static float ReadF32(ReadOnlySpan<byte> s, ref int o)
    {
        float v = BinaryPrimitives.ReadSingleLittleEndian(s.Slice(o, 4));
        o += 4;
        return v;
    }

    private static ushort[] ReadU16Array(ReadOnlySpan<byte> s, ref int o, int count)
    {
        var arr = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            arr[i] = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(o, 2));
            o += 2;
        }
        return arr;
    }
}
