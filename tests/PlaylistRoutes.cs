using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PlaylistRoundTrip()
    {
        var a = new Route("a", "A", "felis", "1", 1, [], Flight: true, Purpose: RoutePurpose.FarmShiny);
        var b = a with { Id = "b", Name = "B" };
        var c = a with { Id = "c", Name = "C", Flight = false, Purpose = RoutePurpose.Patrol };
        var batch = new Job("farm_shiny", Rounds: 3, IntervalSec: 12, Lines: ["b", "a"]);
        Job[] queue = [batch, new("patrol", "c"), new("farm", "c"), new("rewards")];
        Dictionary<string, Route> source = new() { ["a"] = a, ["b"] = b, ["c"] = c };
        Check(PlaylistRoutes.Map([batch], id => source[id]) == "felis", "S-only playlist carries its map");
        var mix = MixedRoute.FromFarm(c with { Points = [new Waypoint(1, 2, Station: new(10, 0, 0))] });
        source["mix"] = mix;
        Check(PlaylistRoutes.Map([batch with { Lines = ["b", "mix", "a"] }], id => source[id]) == "felis",
            "one S batch can reference a mixed station between two original S lines");
        var packed = queue.Select(job => PlaylistRoutes.Bind(job, id => $"routes/{id}.json")).ToArray();
        var read = JsonSerializer.Deserialize<Job[]>(JsonSerializer.Serialize(packed, JsonFile.Options), JsonFile.Options)!;
        Check(read[0].Lines is ["routes/b.json", "routes/a.json"] && read[1].RouteId == "routes/c.json",
            "playlist embeds single and multiple references in order");
        var opened = read.Select(job => PlaylistRoutes.Open(job, "abc")).ToArray();
        string Key(string file) => PlaylistRoutes.PackageKey("workshop-abc", file + ".json");
        Check(opened[0].Lines!.SequenceEqual([Key("b"), Key("a")]) && opened[0] is { Rounds: 3, IntervalSec: 12 }
            && opened[1].RouteId == Key("c") && opened[2].RouteId == Key("c") && opened[3] == queue[3],
            "batch references match the library keys and keep job parameters");
        Check(PlaylistRoutes.Open(batch, "abc").Lines!.SequenceEqual(batch.Lines!) &&
            PlaylistRoutes.Open(read[0], "other").Lines![0] != Key("b"), "external ids stay local, different packs stay distinct");
        bool Bad(Job job, string key)
        {
            try { PlaylistRoutes.Map([job], id => source.GetValueOrDefault(id) ?? throw new DataError("route.missing")); }
            catch (DataError e) { return e.Key == key; }
            return false;
        }
        Check(Bad(batch with { Lines = ["a", "c"] }, "route.purpose") &&
            Bad(batch with { Lines = ["a", "missing"] }, "route.missing"), "check every entry, including the second one");
        source["b"] = b with { MapId = "sprout-valley" };
        Check(Bad(batch, "error.job") &&
            PlaylistRoutes.Map([batch with { Lines = ["b"] }, queue[1]], id => source[id]) == "",
            "one map per batch, many maps per playlist");
    }
}
