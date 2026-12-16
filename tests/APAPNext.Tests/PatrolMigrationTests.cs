using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Perception;
using APAPNext.Games.AzurPromilia.Navigation;
using APAPNext.Games.AzurPromilia.Flight;
using OpenCvSharp;

internal static class PatrolMigrationTests
{
    public static void AltitudeReplay()
    {
        var flat = new PatrolMap("test", 1, 0, 0, -300, -300, 600, 2, 2, 100, 1, [0, 0, 0, 0], []);
        while (Console.ReadLine() is { } line)
        {
            var p = System.Text.Json.JsonSerializer.Deserialize<double[]>(line)!;
            var projected = flat.Project(new(0, 0, p[0], (int)p[1], p[2]), false)!.Value;
            var guard = new TerrainGuard();
            var goal = new FlyWaypoint(0, 250, 10, "cruise");
            int frames = 0;
            for (int ms = 0; ms < 6500; ms += 100)
            {
                if (guard.Climb(flat, ms, new(0, 0), goal, 0, p[3], 8, p[4])) frames++;
                else if (frames > 0) break;
            }
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new[] { projected.X, projected.Y, frames / 10d }));
        }
    }

    public static void Replay(string id)
    {
        var map = WorldMap.Load(id);
        var world = map.Patrol ?? throw new InvalidDataException("Missing catalog");
        using var baseImage = Cv2.ImDecode(map.Png, ImreadModes.Grayscale);
        using var atlas = new Mat();
        int side = (int)Math.Round(map.Side * 92.8 / MinimapTracker.SpanUnits);
        Cv2.Resize(baseImage, atlas, new Size(side, side), 0, 0, InterpolationFlags.Area);
        using var locator = new CorridorLocator();
        using var mask = new Mat(167, 167, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(mask, new Point(83, 83), 82, Scalar.All(255), -1);
        Cv2.Circle(mask, new Point(83, 83), 30, Scalar.All(0), -1);
        using var tracker = new MinimapTracker(map, 0, 0);
        while (Console.ReadLine() is { } line)
        {
            var p = System.Text.Json.JsonSerializer.Deserialize<double[]>(line)!;
            var a = new FlyWaypoint(0, 0, 25, "cruise");
            var b = new FlyWaypoint(0, 200, 25, "cruise");
            var c = new FlyWaypoint(p[2], p[3], 25, "cruise");
            var bearing = FlightCorridor.Pursuit(new(p[0], p[1]), a, b, c, p[4], map.UnitsPerMeter);
            bool coast = FlightCorridor.CanCoast(a, b, c, p[4] * map.UnitsPerMeter);
            var z = world.Terrain(p[5], p[6]);
            double? error = null, tracked = null;
            if (p[7] > 0)
            {
                int x = (int)p[7], y = (int)p[8];
                using var query = new Mat(atlas, new Rect(x - 83, y - 83, 167, 167));
                var fix = locator.Locate(atlas, query, mask, x + 6, y - 4, 32);
                double density = side / (double)map.Side;
                tracker.Reanchor((x + 6.5 - side / 2d) / density, (side / 2d - y + 3.5) / density);
                var bytes = new byte[1080 * 1920 * 4];
                using var frame = Mat.FromPixelData(1080, 1920, MatType.CV_8UC4, bytes);
                using var crop = new Mat(frame, new Rect(62, 40, 167, 167));
                Cv2.CvtColor(query, crop, ColorConversionCodes.GRAY2BGRA);
                if (tracker.Track(new(bytes, 1920 * 4, new(0, 0, 1920, 1080))) is { } result)
                    tracked = double.Hypot(result.X * density + side / 2d - .5 - x, side / 2d - .5 - result.Y * density - y);
                if (fix.HasValue) error = double.Hypot(fix.Value.X - x, fix.Value.Y - y);
            }
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { bearing, coast, z, error, tracked }));
        }
    }

    public static void Run(Action<bool, string> check)
    {
        check(Math.Abs(MinimapTracker.RadiusMeters(3.2768) - 60) < .01 &&
            MinimapTracker.RadiusMeters(3.900952) is > 50.39 and < 50.41, "true minimap radius follows AA reference grid");
        var votes = Enumerable.Range(0, 8).Select(i => new CorridorLocator.Vote(32, 44, i * 9, i * 3)).ToArray();
        check(CorridorLocator.Consensus(votes) is { Count: 8, X: 32 }, "native position by translation consensus");
        check(CorridorLocator.Consensus(votes.Select(v => v with { U = 1, V = 1 }).ToArray()) == null,
            "one icon cannot create a lock");
        check(CorridorLocator.Consensus([.. votes, .. votes.Take(4).Select(v => v with { X = 100 })]) == null,
            "competing native peaks rejected");
        using var image = new Mat(540, 540, MatType.CV_8UC1);
        var pixels = new byte[540 * 540];
        new Random(42).NextBytes(pixels);
        image.SetArray(pixels);
        using var mask = new Mat(167, 167, MatType.CV_8UC1, Scalar.All(255));
        using var one = new Mat(image, new Rect(187, 187, 167, 167));
        using var two = new Mat(image, new Rect(193, 184, 167, 167));
        using var locator = new CorridorLocator();
        var fix = locator.Locate(image, two, mask, 270, 270, 30);
        check(fix is { } native && Math.Abs(native.X - 276) < .5 && Math.Abs(native.Y - 267) < .5,
            "moving reference SIFT resolves east and north");
        using var motion = new TerrainMotion();
        motion.Observe(one, 1);
        motion.Observe(two, 1.5);
        check(motion.Latest is { East: > 6 and < 9, North: > 2 and < 5 }, "phase correlation world velocity axes");
        using var blank = new Mat(167, 167, MatType.CV_8UC1, Scalar.All(50));
        motion.Observe(blank, 2);
        check(motion.Latest == null, "featureless water does not imply stall");
        motion.Observe(one, 2.5);
        motion.Observe(two, 3);
        check(motion.Latest != null, "odometry resumes with texture");
        var map = new PatrolMap("test", 1, 0, 0, 0, 0, 100, 2, 2, 100, 1, [0, 10, 20, 30],
            [new("habitat", "habitat", 0, 80, 108), new("boss", "boss_minor", 20, 80, 108)]);
        check(map.Terrain(50, 50) == 115 && map.Terrain(-1, 0) == null, "column-major terrain interpolation and bounds");
        check(FlightCorridor.Clear(map, new(0, 0), 90, 25, 140) &&
            !FlightCorridor.Clear(map, new(0, 0), 90, 25, 112), "low terrain clearance prevents early turn");
        var straight = new FlyWaypoint(0, 100, 10, "cruise");
        var exit = new FlyWaypoint(0, 200, 10, "cruise");
        var speed = new TerrainMotion.Velocity(1, 0, 8, .95);
        bool Bridge(double age, double y, FlyWaypoint next, TerrainMotion.Velocity? v) =>
            FlightCorridor.CanBridge(new(0, y), straight, next, 1, 1200, age, 0, 0, v);
        check(Bridge(.2, 0, exit, speed) && !Bridge(.65, 0, exit, speed) && !Bridge(.2, 90, exit, speed),
            "straight gap requires fresh evidence and stopping room");
        check(!Bridge(.2, 0, exit with { X = 75 }, speed) && !Bridge(.2, 0, exit, null) &&
            !Bridge(.2, 0, exit, speed with { North = -8 }), "turns, water and reverse motion cannot bridge");
        var path = new FlightCorridor();
        var from = new FlyWaypoint(0, 0, 10, "cruise");
        var goal = new FlyWaypoint(0, 100, 10, "cruise");
        check(!path.Ordered(100, new(0, 95), 1, from, goal, 1, 8) &&
            path.Ordered(200, new(0, 96), 1, from, goal, 1, 8) &&
            !path.Ordered(300, new(0, 95), 1, from, goal, 1, 8), "in-circle passage requires ordered movement");
        check(!path.Ordered(1000, new(0, 98), 1, from, goal, 1, 8), "stale samples cannot confirm transit");
        var sightings = new Sighting[] { new(0, 0, 0, 80, 108), new(10, 0, Math.Atan2(-10, 80), 81, 108) };
        check(map.Bind("special_kibo", sightings, null)?.Site == "habitat", "unique same-frame distance and bearing association");
        check(map.Bind("special_kibo", [new(20, 0, 0, 80, 108), new(10, 0, Math.Atan2(10, 80), 81, 108)], null) == null,
            "boss competition cannot create a spawn");
        check(map.Bind("special_kibo", sightings.Select(s => s with { Distance = 15 }).ToArray(), null) == null,
            "conflicting range suppresses catalogue binding");
        check(map.NearHabitat(2, 80)?.Site == "habitat" && map.NearHabitat(20, 80) == null &&
            map.NearHabitat(9, 80) == null, "habitat requires proximity and rejects bosses");
        check(map.Bind("special_kibo", sightings.Select(s => s with { Distance = 15 }).ToArray(),
            new(0, 80, null, 4, 3)) == null, "slant distance vetoes contradictory geometric fix");
        var flat = map with { Data = [0, 0, 0, 0], Sites = [] };
        var north = new Sighting(0, 0, 0, 100, 160);
        check(flat.Project(north, false) is { Y: 80 }, "100m slant and 60m altitude yield 80m horizontal");
        check(flat.Project(north with { Z = null }, false) == null &&
            flat.Project(north with { Angle = Math.PI }, false) == null, "missing altitude or terrain cannot project");
        check(flat.Bind("egg", [north, north with { X = 4, Angle = Math.Atan2(-4, 80) }], null)
            is { Y: > 79 and <= 80, Site: null }, "independent ranges locate without a catalog");
        check(flat.Bind("egg", [north, north], null) == null &&
            flat.Bind("egg", [north, north with { X = 40 }], null) == null, "duplicate pose and divergent targets rejected");
        var nests = flat with { Sites = [new("nest", "egg", 0, 80, 100)] };
        var partial = new DiscoveryTracker(1, [], nests);
        IconObservation Edge(double x) => new(new("egg", "test", x, 0, "rim_observer", $"12:{x}:rim"), 145 - x, 55)
            { Bearing = Math.Atan2(-x, 80) };
        partial.Update([Edge(0)], 100, reliable: true);
        var firstPair = partial.Update([Edge(4)], 350, reliable: true).Single();
        partial.Update([Edge(12)], 4800, reliable: true);
        var laterPair = partial.Update([Edge(16)], 5100, reliable: true).Single();
        check(firstPair.Estimate == null && laterPair.Estimate?.Site == "nest",
            "compatible unresolved egg bearings bridge a scan gap and locate one nest");
        var narrow = new[] { north with { Distance = null, Z = null },
            new Sighting(5, 0, Math.Atan2(-5, 80), null, null), new Sighting(10, 0, Math.Atan2(-10, 80), null, null) };
        var competing = nests with { Sites = [.. nests.Sites, new("neighbor", "egg", 3, 80, 100)] };
        check(nests.Bind("egg", narrow, null)?.Site == "nest" && competing.Bind("egg", narrow, null) == null &&
            nests.Bind("egg", [narrow[0], narrow[0], narrow[0]], null) == null,
            "catalog-only binding requires parallax and rejects competing nests");
        check(nests.Bind("egg", [narrow[0], narrow[0], narrow[2]], null) == null,
            "two viewpoints with repeated evidence cannot bind a nest");
        var retry = new DiscoveryTracker(1, [], nests);
        var buoy = new IconObservation(new("egg", "test", 0, 0, "world_observer", "12:0:world"), 400, 400);
        int attempts = 0;
        Task<int?>? Range(IconObservation _) { attempts++; return Task.FromResult<int?>(100); }
        retry.Update([Edge(0)], 100, reliable: true, range: Range);
        retry.Update([Edge(0), buoy], 450, reliable: true, range: Range);
        retry.Update([Edge(0), buoy], 900, reliable: true, range: Range);
        check(attempts == 1, "late buoy retries OCR once without duplicating a viewpoint");
        var calibrated = new DiscoveryTracker(1, [], nests);
        double? measured = null;
        for (int i = 0; i <= 5; i++)
        {
            int x = i * 18;
            var rim = new IconObservation(new("egg", "test", x, 0, "rim_observer", $"12:{i}:rim"), 145 - x, 55)
                { Bearing = Math.Atan2(-x, 80) };
            var world = new IconObservation(new("egg", "test", x, 0, "world_observer", $"12:{i}:world"), 420, 500);
            calibrated.Update([rim, world], 100 + 350 * i, reliable: true,
                range: _ => Task.FromResult<int?>((int)Math.Round(double.Hypot(100, x))));
            measured ??= calibrated.TakeHeightReading()?.Z;
        }
        check(measured is > 158 and < 162, "independent egg geometry plus three slant ranges recover altitude");
        var altitude = new FlightProfile(flat, 900);
        altitude.Update(1, new(0, 0), new Takeoff(), FlightPosture.Airborne, 0, null);
        check(!altitude.CorrectHeight(2000, 100, 1200, 170, 4) &&
            altitude.CorrectHeight(2000, 100, 1200, 114.03, 4) &&
            Math.Abs(altitude.Height(2000)!.Value - 106.03) < .001 &&
            !altitude.CorrectHeight(2100, 100, 1200, 114.03, 4), "absolute Z rejects jumps and duplicate range feedback");
        for (int i = 0; i < 5; i++) altitude.CreditClimb(2300 + i * 200, .2, true);
        check(Math.Abs(altitude.Height(3100)!.Value - 106.03 - 6.21 * .72) < 1e-6 &&
            !altitude.CorrectHeight(3500, 2100, 3400, 110, 3), "moving boost uses smooth deadband and blocks overlapping feedback");
        altitude.Update(3600, new(0, 0), goal, FlightPosture.Ground, 0, null);
        altitude.Update(3800, new(0, 0), goal, FlightPosture.Ground, 0, null);
        altitude.Update(4200, new(0, 0), goal, FlightPosture.Airborne, 0, null);
        check(altitude.Height(4200) == 104.03, "takeoff after confirmed landing resets accumulated altitude");
        var guard = new TerrainGuard();
        bool Boost(int ms, double z = 110, double y = 0) => guard.Climb(flat, ms, new(0, y), goal, 0, z, 8, 1);
        check(!Enumerable.Range(0, 8).Any(i => Boost(i * 100)) && Boost(800), "low terrain needs sustained aligned flight");
        check(!Boost(900, y: 87) && !Boost(1000), "braking boundary interrupts boost and enforces cooldown");
        check(!Enumerable.Range(0, 11).Any(i => Boost(9000 + i * 100, 120)), "sufficient clearance never climbs");
        check(!guard.TryEscape(0, false) && guard.TryEscape(0, true) && !guard.TryEscape(44000, true) &&
            guard.TryEscape(45000, true) && !guard.TryEscape(100000, true), "escape requires stall, respects cooldown and route budget");
        var range = new OcrLine("83 m", .99, new Rect());
        check(TaskVision.UniqueRange([range]) == 83 && TaskVision.UniqueRange([range, range]) == null &&
            TaskVision.UniqueRange([range with { Text = "83" }]) == null, "distance units and unique OCR required");
        var landing = new APAPNext.Tasks.PatrolFixRecovery();
        check(!landing.LandingReady(100, 4000, true) && !landing.LandingReady(2100, 6000, true),
            "two isolated HUD frames cannot confirm landing");
        check(!landing.LandingReady(2600, 6500, true) && !landing.LandingReady(3100, 7000, true) &&
            !landing.LandingReady(3600, 7500, true) && landing.LandingReady(4100, 8000, true) &&
            !landing.LandingReady(4200, 8100, false), "continuous HUD confirms landing and overlay resets it");
        var profile = new FlightProfile(map, 900);
        profile.Update(1, new(0, 0), new Takeoff(), FlightPosture.Airborne, 0, null);
        profile.Update(1001, new(0, 0), new VerticalHold(VerticalDirection.Up, 1000), FlightPosture.Airborne, 1000, 900);
        check(Math.Abs(profile.Height(1001)!.Value - 109.7984) < .001 && profile.Height(62000) == null, "height uses confirmed hold minus dead time and expires");
        var yellow = new byte[480 * 270 * 4];
        for (int i = 0; i < yellow.Length; i += 4) { yellow[i] = 167; yellow[i+1] = 235; yellow[i+2] = 255; }
        var hud = new FrameSnapshot(yellow, 1920, new(0, 0, 480, 270));
        check(FlightProfile.ReadSatiety(hud, true) == .8 && FlightProfile.ReadSatiety(hud, false) == null, "airborne-only satiety consensus");
        profile.Observe(10, .8); profile.Observe(20, .8);
        check(profile.Ratio == 1, "single strip sequence cannot alter speed early");
        profile.Observe(30, .8);
        check(profile.Ratio == .8, "repeated hunger lowers effective speed");
        profile.Observe(3031, null);
        check(profile.Ratio == 1, "stale satiety cannot extend a flight");
    }
}
