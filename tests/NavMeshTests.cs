using System.Buffers.Binary;
using System.IO.Compression;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void NavMesh()
    {
        // Build a synthetic 40x40 (cell = 2m) APNV pack covering [0..80m] in world space.
        const int gw = 40;
        const float cell = 2f;
        const float xmin = -40f;
        const float zmin = -40f;
        const double scale = 2.0; // 2 px/m
        var atlas = new AtlasInfo("sprout-valley", "1", 400, 400, 0.5, HasImage: true);

        byte[] tags = new byte[gw * gw]; // default 0 = ground
        ushort[] gq = new ushort[gw * gw];
        ushort[] oq = new ushort[gw * gw];
        Array.Fill(gq, (ushort)100); // flat ground at 10.0m (gMin=0, gStep=0.1)
        Array.Fill(oq, (ushort)65535); // no obstacle

        // Vertical blocked wall across col = 20, rows 0..32 (leaving a gap at rows 33..39).
        for (int r = 0; r <= 32; r++) tags[r * gw + 20] = 255;
        // Road strip along row 36 from col 5..35.
        for (int c = 5; c <= 35; c++) tags[36 * gw + c] = 4;
        // Cliff step at row 10, col 10 (+5m jump: q=150 -> 15.0m).
        gq[10 * gw + 10] = 150;
        oq[10 * gw + 10] = 200; // obstacle top = 20.0m

        // One tree at (row=25, col=10) -> wx = -40 + 10*2 = -20, wz = -40 + 25*2 = 10 -> mx=-40, my=20.
        float[] tree = [-40f, 10f, 20f, 4f, 25f];

        byte[] apnv = BuildSyntheticApnv(100, gw, cell, xmin, zmin, 0f, 0.1f, 0f, 0.1f, tags, gq, oq, [tree]);
        byte[] apgr = BuildSyntheticApgr(100, gw, cell, xmin, zmin,
            roadPts: [(-20f, -20f, 10f), (20f, -20f, 10f)], // row=15, col=15..25 -> mx=-20..20, my=-20
            gatePts: [(-30f, -30f), (-30f, -10f)]);         // air wall along col=12.5 -> col=13

        var mesh = NavMeshPack.Parse("sprout-valley", apnv, scale, 0, 0, apgr);
        Check(mesh.SceneId == 100 && mesh.GridWidth == gw && mesh.TreeCount == 1 && mesh.HasGraphOverlay, "navmesh metadata decoded");

        var start = mesh.CellToWorld(atlas, 20, 10);
        var goal = mesh.CellToWorld(atlas, 20, 30);
        Check(mesh.TryWorldToCell(atlas, start, out int sr, out int sc) && sr == 20 && sc == 10, "world-to-cell round trip");
        Check(mesh.IsWalkable(atlas, start) && mesh.IsWalkable(atlas, goal), "ground cells walkable");
        Check(!mesh.IsWalkable(atlas, mesh.CellToWorld(atlas, 20, 20)), "blocked wall cell rejected");
        Check(!mesh.IsWalkable(atlas, mesh.CellToWorld(atlas, 25, 10)), "off-road tree trunk blocked");
        Check(mesh.IsRoad(atlas, mesh.CellToWorld(atlas, 36, 20)), "APNV road tag detected");
        Check(mesh.IsRoad(atlas, mesh.CellToWorld(atlas, 15, 18)), "APGR road polyline rasterized");
        Check(!mesh.IsWalkable(atlas, mesh.CellToWorld(atlas, 15, 13)), "APGR air-wall blocks ground");
        Check(mesh.StepCostMultiplier(atlas, mesh.CellToWorld(atlas, 36, 20)) < 0.7, "road lowers step cost");

        var cliffBase = mesh.CellToWorld(atlas, 10, 9);
        var cliffTop = mesh.CellToWorld(atlas, 10, 10);
        Check(mesh.TryGroundHeight(atlas, cliffTop, out float gh) && Math.Abs(gh - 15f) < 0.05f, "ground height decoded");
        Check(mesh.TryObstacleHeight(atlas, cliffTop, out float oh) && Math.Abs(oh - 20f) < 0.05f, "obstacle height decoded");
        Check(!mesh.SegmentWalkable(atlas, cliffBase, cliffTop), "cliff height jump blocked");

        // GroundPlanner with NavMesh detours around the vertical mesh wall through the gap at rows 33..39.
        var groundRoute = new Route("g", "ground", atlas.Id, atlas.Version, 1,
            [new(start.X, start.Y), new(goal.X, goal.Y)]);
        var planner = new GroundPlanner(atlas, groundRoute, mesh);
        var path = planner.Plan(groundRoute).Legs.Single().Path;
        Check(path.Length >= 3, "ground planner detours around mesh wall");
        for (int i = 1; i < path.Length; i++)
            Check(mesh.SegmentWalkable(atlas, path[i - 1], path[i]), "every planned ground leg stays walkable");

        // Flight route across the same blocked mesh wall must NOT be blocked by ground NavMesh.
        var flightRoute = new Route("f", "flight", atlas.Id, atlas.Version, 1,
            [new(start.X, start.Y, WaypointKind.Takeoff), new(goal.X, goal.Y, Travel: Travel.Air)], Flight: true);
        var flightPlan = new GroundPlanner(atlas, flightRoute, mesh).Plan(flightRoute);
        Check(flightPlan.Legs.Length == 1 && !flightPlan.Legs[0].Gap && flightPlan.Legs[0].Path.Length == 2,
            "flight legs ignore ground mesh walls");

        var flight = new GroundPlanner(atlas, flightRoute with { Roads = [[cliffBase, cliffTop]] }, mesh);
        var wall = mesh.CellToWorld(atlas, 20, 20);
        Check(flight.Find(start, goal, obstruction: wall).SequenceEqual([start, goal]),
            "live flight rejoin ignores ground obstruction, roads and mesh wall");
        Check(flight.Find(wall, goal).SequenceEqual([wall, goal]) && flight.Find(start, wall).SequenceEqual([start, wall]),
            "airborne endpoints above blocked terrain stay at their exact coordinates");
        WorldPoint[] fence = [new(wall.X - 1, wall.Y - 5), new(wall.X + 1, wall.Y - 5),
            new(wall.X + 1, wall.Y + 5), new(wall.X - 1, wall.Y + 5)];
        var fenced = new GroundPlanner(atlas, flightRoute with { Fences = [fence] }, mesh);
        Check(fenced.Find(start, goal).Length == 0 && fenced.Find(start, wall).Length == 0,
            "flight still respects explicit exclusion zones");
        Check(flight.Find(start, new(-1, -1)).Length == 0, "flight cannot leave the atlas");

        // Corrupt header rejected cleanly.
        bool rejected = false;
        try { NavMeshPack.Parse("sprout-valley", new byte[32]); }
        catch (DataError ex) when (ex.Key == "nav.meshInvalid") { rejected = true; }
        Check(rejected, "corrupt APNV rejected");
        Check(NavMeshPack.TryLoadForMap(Path.Combine(Path.GetTempPath(), "apap-nonexistent-" + Guid.NewGuid().ToString("N")), "felis") == null,
            "missing local mesh returns null");
    }

    private static byte[] BuildSyntheticApnv(
        ushort sceneId, ushort gw, float cell, float xmin, float zmin,
        float gMin, float gStep, float oMin, float oStep,
        byte[] tags, ushort[] gq, ushort[] oq, float[][] trees)
    {
        using var raw = new MemoryStream();
        using (var w = new BinaryWriter(raw, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(gw);
            w.Write((ushort)Math.Round(cell * 1000f));
            w.Write((ushort)0); // fw
            w.Write((ushort)0); // fcell_mm
            w.Write(xmin);
            w.Write(zmin);
            w.Write((ushort)0); // reserved
            w.Write(0f); // fx0
            w.Write(0f); // fz0
            w.Write((ushort)0); // n_vs
            w.Write((ushort)0); // n_ts
            w.Write(gMin);
            w.Write(gStep);
            w.Write(oMin);
            w.Write(oStep);
            w.Write(0f); // fh_min
            w.Write(1f); // fh_step
            w.Write(0u); // n_verts
            w.Write(0u); // n_tris
            w.Write(0u); // n_inst
            w.Write((uint)trees.Length);
            w.Write(0u); // raw_total
            w.Write(0u); // total_tris
            w.Write(tags);
            foreach (ushort v in gq) w.Write(v);
            foreach (ushort v in oq) w.Write(v);
            foreach (var t in trees) foreach (float f in t) w.Write(f);
        }
        byte[] rawBytes = raw.ToArray();
        byte[] comp;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                z.Write(rawBytes);
            comp = ms.ToArray();
        }
        byte[] header = new byte[16];
        header[0] = (byte)'A'; header[1] = (byte)'P'; header[2] = (byte)'N'; header[3] = (byte)'V';
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), sceneId);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), (uint)rawBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), (uint)comp.Length);
        return [.. header, .. comp];
    }

    private static byte[] BuildSyntheticApgr(
        uint sceneId, int gw, float cell, float xmin, float zmin,
        (float Mx, float My, float Y)[] roadPts, (float Mx, float My)[] gatePts)
    {
        using var raw = new MemoryStream();
        using (var w = new BinaryWriter(raw, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(sceneId);
            w.Write(xmin);
            w.Write(zmin);
            w.Write(cell);
            w.Write((float)gw);
            w.Write(1u); // n_roads
            w.Write((byte)0);
            w.Write((ushort)roadPts.Length);
            foreach (var (mx, my, y) in roadPts) { w.Write(mx); w.Write(my); w.Write(y); }
            w.Write(0u); // n_obs
            w.Write(1u); // n_gates
            w.Write((byte)0);
            w.Write((ushort)gatePts.Length);
            foreach (var (mx, my) in gatePts) { w.Write(mx); w.Write(my); }
        }
        byte[] comp;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                z.Write(raw.ToArray());
            comp = ms.ToArray();
        }
        byte[] header = new byte[8];
        header[0] = (byte)'A'; header[1] = (byte)'P'; header[2] = (byte)'G'; header[3] = (byte)'R';
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), 0);
        return [.. header, .. comp];
    }
}
