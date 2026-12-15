using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static int _passed;
    private static void Check(bool correct, string test)
    {
        if (!correct) throw new InvalidOperationException(test);
        _passed++;
    }

    private static void Close(double actual, double expected, string test) =>
        Check(Math.Abs(actual - expected) < 1e-7, test);

    public static void Main()
    {
        TextAndPacks();
        Graph();
        MapMath();
        Routing();
        Console.WriteLine($"{_passed} checks passed");
    }

    private static void Graph()
    {
        var set = new PageSet("p", ["p.a", "p.b", "p.c", "p.d"], [
            new("p.fast","p.a","p.b",1, Binding:"M"),
            new("p.other","p.a","p.b",2, Hit:"icon"),
            new("p.first","p.a","p.c",1, Binding:"Tab"),
            new("p.second","p.c","p.b",3, Hit:"target"),
            new("p.unavailable","p.b","p.missing",2, Binding:"A"),
            new("p.cost","p.b","p.d",1, Hit:"submit", Reversible:false,Permission:"purchase")]);
        var graph = new PageGraph(set, new("p", ["p.b"], []));
        Check(graph.Rejected.Contains("p.unavailable") && graph.Rejected.Contains("p.b"), "invalid local definitions");
        Check(graph.Neighbors("p.a").SequenceEqual(["p.b", "p.c"]), "deduplicate visible neighbor set");
        Check(!graph.Neighbors("p.missing").Any(), "unknown page has no adjacent page");
        Check(graph.Path("p.a", "p.b", _ => true).Single().Id == "p.fast", "shortest parallel edge");
        Dictionary<string, int> failures = new() { ["p.fast"] = 1 };
        Check(graph.Path("p.a", "p.b", _ => true, failures).Single().Id == "p.other", "ineffective edge cost");
        var alternate = graph.Path("p.a", "p.b", e => e.Hit == null, failures);
        Check(alternate.Length == 2 && alternate[1].Id == "p.second", "only first edge needs visible source");
        Check(graph.Path("p.b", "p.d", _ => true).Length == 0, "no implicit consumption");
        Check(graph.Path("p.b", "p.d", _ => true, permission: "purchase").Length == 1, "allowed effect");
        Check(graph.Path("p.a", "p.a", _ => true).Length == 0, "already at destination");
    }

    private static void MapMath()
    {
        // The map transform is a similarity in physical pixels, independent of a visible player marker.
        var view = new PixelRect(70, 90, 1420, 870);
        var map = new MapFix(.31, -.19, 547.5, 650.8, view, null, 1, 10);
        Check(map.Position == null, "no inferred position without a marker");
        foreach (var pixel in new Pixel[] { new(70,90), new(1215, 734), view.Center })
            Check(map.Project(map.Unproject(pixel)) == pixel, "inverse map similarity");
        var zoomed = new MapFix(.2, 0, 33, 51, view, new(75,105), 1, 12);
        Check(zoomed.Position == new WorldPoint(48,72), "marker locates actual position");
        Check(zoomed.Project(new(83,101)) == new Pixel(250,250), "map zoom and pan");
        WorldPoint a = new(7, 8);
        for (int deg = 0; deg < 360; deg++)
        {
            var b = Geometry.Offset(a, deg, 30);
            Close(Geometry.Turn(deg, Geometry.Bearing(a, b)), 0, "bearing");
            Close(Geometry.Project(Geometry.Lerp(a, b, .7), a, b), .7, "project");
        }
        Close(Geometry.Turn(358, 2), 4, "clockwise wrap");
        Close(Geometry.Turn(2, 358), -4, "counterclockwise wrap");
        Close(Geometry.Project(a, a, a), 0, "zero length");
        Check(Geometry.Intersects(new(0, 0), new(3, 0), new(1, 0), new(2, 0)), "collinear overlap");
        Check(!Geometry.Intersects(new(0, 0), new(3, 0), new(4, 0), new(5, 0)), "collinear separation");
        Check(Geometry.Crossed(new(2, 2), new(6, 2), new(4, 2), .5, 7), "pass through point");
        Check(!Geometry.Crossed(new(2, 2), new(90, 2), new(4, 2), .5, 7), "jump is not passage");
        var cursor = new PathCursor([new(0,0), new(30,30), new(0,30), new(30,0)]);
        cursor.Aim(new(15, 15), 30, 1);
        Check(cursor.Segment == 0, "no branch hopping");
        Check(cursor.Aim(new(29, 29), 8, 2) == new WorldPoint(30,30), "stop lookahead at hard turn");
        cursor.Aim(new(29, 30), 7, 3);
        Check(cursor.Segment == 1, "contiguous advance");
    }

    private static void Routing()
    {
        var atlas = new AtlasInfo(Width: 100, Height: 100, MetersPerPixel: 1);
        WorldPoint[] square = [new(35,30),new(65,30),new(65,70),new(35,70)];
        var route = new Route("test","test", atlas.Id,atlas.Version,1,
            [new(5, 50), new(95, 50)], [square], []);
        var straight = route with { Points = [new(5,5),new(15,5,WaypointKind.Pass),new(30,5)] };
        Check(straight.CanContinueMoving(1), "continuous pass segment");
        Check(!straight.CanContinueMoving(0) && !straight.CanContinueMoving(2), "endpoint brakes");
        var bend = straight with { Points = [new(5,5),new(15,5,WaypointKind.Pass),new(15,15)] };
        Check(!bend.CanContinueMoving(1), "reorient before sharp bend");
        var transfer = straight with { Points = [new(5,5),new(15,5,WaypointKind.Pass),new(25,5,Teleport:new(8,8))] };
        Check(!transfer.CanContinueMoving(1), "brake before map transition");
        var mandatory = straight with { Points = [new(5,5),new(15,5,WaypointKind.Interact),new(25,5)] };
        Check(!mandatory.CanContinueMoving(1), "interactions always require confirmation");
        var planner = new GroundPlanner(atlas, route.Checked(atlas));
        Check(!planner.Reaches(new(66,50,Radius:35),new(34,50),null,1), "fence across arrival radius");
        Check(!planner.Reaches(new(66,50,WaypointKind.Pass),new(75,50),new(32,50),50),
            "fence across a measured segment");
        Check(planner.Reaches(new(25,15,WaypointKind.Pass),new(30,15),new(21,15),10),
            "continuous unobstructed crossing");
        var path = planner.Plan(route).Legs.Single().Path;
        Check(path.Length >= 4, "obstacle detour");
        for (int i = 1; i < path.Length; i++) Check(planner.Clear(path[i-1],path[i]), "no wall clipping");
        Check(planner.Find(new(50, 50), new(0, 0)).Length == 0, "blocked start");
        Check(planner.Find(new(50, 90), new(35, 30)).Length == 0, "fence corner");
        Check(planner.Find(new(5, 5), new(15, 5)).Length == 2, "straight");
        Check(planner.Find(new(5,5), new(15,5), obstruction: new(10,5)).Length > 2, "transient obstacle");
        Check(planner.Connect(new(5,5),new(15,5, Layer:1)).Length == 0, "no floor jump");
        Check(planner.Connect(new(5,5),new(15,5, Travel:Travel.Air)).Length == 0, "no guessed altitude");
        Check(!Route.GroundLeg(new(2,3,Layer:1),new(5,3,Layer:1),0), "skipped layer is not a landing");
        Check(!Route.GroundLeg(new(2,3,WaypointKind.Takeoff),new(5,3),0), "no ground continuation after takeoff");
        var layered = route with { Points = [new(5,5),new(30,5,Layer:1),new(40,5,Layer:1)] };
        Check(new GroundPlanner(atlas, layered).Plan(layered).Legs.All(l => l.Gap), "same-layer legs on unreachable floor");
        var split = route with { Fences = [[new(49,0),new(51,0),new(51,99.99),new(49,99.99)]] };
        Check(new GroundPlanner(atlas, split).Plan(split).Legs[0].Gap, "explicit gap");
        var road = route with { Fences = [], Roads = [[new(5,45),new(95,45)]] };
        var pathOnRoad = new GroundPlanner(atlas, road).Plan(road).Legs.Single().Path;
        Check(pathOnRoad.Any(p => p.Y < 47), "prefer road");
        Check(new GroundPlanner(atlas, route).Plan(route with { Loop = true }).Legs.Length == 2, "loop");
        try
        {
            (route with { Points = [new(-1,0)] }).Checked(atlas);
            Check(false, "bounds");
        }
        catch (DataError error) { Check(error.Key == "route.bounds", "bounds reason"); }
        var rows = Enumerable.Range(0, 12).Select(i => new WorldPoint[]
            { new(6 + i * 7, 15), new(9 + i * 7, 15), new(9 + i * 7, 39), new(6 + i * 7, 39) }).ToArray();
        var indexed = new GroundPlanner(atlas, route with { Fences = rows });
        var rng = new Random(33);
        for (int i = 0; i < 240; i++)
        {
            WorldPoint a = new(rng.NextDouble() * 99, rng.NextDouble() * 99);
            WorldPoint b = new(rng.NextDouble() * 99, rng.NextDouble() * 99);
            bool collision = rows.Any(poly => Geometry.Inside(a, poly) ||
                Enumerable.Range(0,poly.Length).Any(k => Geometry.Intersects(a,b,poly[k],poly[(k+1) % poly.Length])));
            Check(indexed.Clear(a,b) == !collision, "spatial index agrees with direct geometry");
        }
        for (int i = 0; i < 120; i++)
        {
            WorldPoint a = new(rng.NextDouble()*30, rng.NextDouble()*99);
            WorldPoint b = new(70+rng.NextDouble()*29, rng.NextDouble()*99);
            var line = planner.Find(a, b);
            Check(line.Length >= 2 && line[0] == a && line[^1] == b, "endpoint conservation");
            for (int j = 1; j < line.Length; j++)
                Check(planner.Clear(line[j-1],line[j]), "random segment preserves exclusion");
        }
    }
}
