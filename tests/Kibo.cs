using System.Security.Cryptography;
using System.Text.Json;
using Apap.Core;
using Apap.Desktop;
using Apap.Games.AzurPromilia;
using Microsoft.Data.Sqlite;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void Kibo()
    {
        var home = Directory.CreateTempSubdirectory("apap-kibo-");
        var files = new List<string>();
        var folders = new List<string>();
        string Dir(string parent, string name)
        {
            string folder = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
            folders.Add(folder);
            return folder;
        }
        void Save(string file, byte[] bytes)
        {
            files.Add(file);
            File.WriteAllBytes(file, bytes);
        }
        string records = Dir(home.FullName, "records");
        string db = Path.Combine(records, "runs.sqlite3");
        try
        {
            var service = new KiboResources();
            KiboAssociations(service);
            var atlas = new AtlasInfo("felis", MetersPerPixel: .25);
            Check(service.Catalog(home.FullName, atlas).Sites.Length == 0, "missing catalog still opens map");
            string data = Dir(Dir(home.FullName, "kibo"), "v1");
            string portraits = Dir(data, "portraits");
            byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, 0];
            Save(Path.Combine(portraits, "500123.png"), png);
            var species = new KiboSpecies("500123", "sample", 23, 55, "night", "https://example.invalid");
            var a = new KiboSite("a", "special", "habitat", "sample", 200, 320, 2, false, null,
                [species, species with { Id = "500124" }]);
            var b = a with { Id = "b", X = 280 };
            var egg = a with { Id = "nest", Kind = "egg", Species = [] };
            var boss = a with { Id = "boss", Kind = "boss", Teleportable = true, Altitude = 32 };
            var doc = new { MapId = atlas.Id, Version = "local", SourceWidth = 8192, SourceHeight = 8192,
                Sites = new[] { a, b, egg, boss, a with { Id = "off-map", X = -1 } } };
            Save(Path.Combine(data, "felis.json"), JsonSerializer.SerializeToUtf8Bytes(doc, JsonSerializerOptions.Web));
            var map = service.Catalog(home.FullName, atlas);
            Check(map.Sites.Length == 4 && map.Sites[0] is { X: 50, Y: 80 }, "project raw pixel locations");
            Check(map.Sites[3] is { Kind: "boss", Altitude: 32, Teleportable: true }, "boss attributes");
            Check(map.Sites[0].Species[0] is { Number: 23, Probability: 55, Time: "night" } &&
                map.Sites[0].Species[1].Portrait == null, "species data and missing portrait");
            var uri = new Uri(map.Sites[0].Species[0].Portrait!);
            Check(uri.Host == "atlas.next.invalid" && service.Image(home.FullName, uri.AbsolutePath)!.SequenceEqual(png),
                "portrait served from the local catalog");
            Check(service.Image(home.FullName, "/kibo/portraits/../500123.png") == null &&
                service.Image(home.FullName, "/kibo/portraits/500123.json") == null, "reject arbitrary file paths");
            Check(service.Catalog(home.FullName, atlas with { Width = 4096 }).Sites.Length == 0, "wrong map geometry");
            Check(service.Catalog(home.FullName, atlas with { MetersPerPixel = .5 }).Sites[0].X == 100,
                "changing map scale invalidates projected points");

            var context = SeedKibo(records).GetAwaiter().GetResult();
            var detail = service.Detail(home.FullName, map, context);
            Check(detail.Sites is [{ Id: "a" }] && detail.RouteName == "route" && detail.RunId == 77,
                "closest matching habitat only, with origin route");
            Check(detail.Evidence.Length == 0, "missing archive has no invented evidence");
            var day = Dir(Dir(home.FullName, "minimap-review"), context.Item.Time.ToString("yyyy-MM-dd"));
            var run = Dir(day, "77-" + Guid.NewGuid().ToString("N"));
            Save(Path.Combine(run, "0001-3.png"), png);
            string hash = Convert.ToHexString(SHA256.HashData(png));
            string Row(string track, string mapId, string digest) => JsonSerializer.Serialize(new
            {
                file = "0001-3.png", mapId, run = 77, time = context.Item.Time,
                position = new WorldPoint(45, 83), reason = "review", sha256 = digest,
                hits = new[] { new { track, hit = new { kind = context.Item.Kind, inWorld = true } } }
            });
            Save(Path.Combine(run, "frames.jsonl"), System.Text.Encoding.UTF8.GetBytes(string.Join('\n',
                Row("other", "felis", hash), Row("selected", "sprout-valley", hash),
                Row("selected", "felis", new string('0', 64)), Row("selected", "felis", hash), "{")));
            detail = service.Detail(home.FullName, map, context);
            Check(detail.Evidence is [{ X: 45, Y: 83, World: true }] && detail.Observations == 1,
                "bind only exact map, run and target with intact pixels");
            var preview = new Uri(detail.Evidence[0].Url);
            Check(service.Image(home.FullName, preview.AbsolutePath)!.SequenceEqual(png), "serve bound evidence only");
            Check(service.Detail(home.FullName, map, context with { Track = null }).Evidence.Length == 0,
                "legacy discovery never borrows neighboring proof");
        }
        finally
        {
            using var pool = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = db, DefaultTimeout = 3 }.ToString());
            SqliteConnection.ClearPool(pool);
            foreach (string suffix in new[] { "", "-shm", "-wal", "-journal" }) File.Delete(db + suffix);
            foreach (string file in files) File.Delete(file);
            foreach (string folder in Enumerable.Reverse(folders)) Directory.Delete(folder);
            home.Delete();
        }
    }

    private static void KiboAssociations(KiboResources service)
    {
        const string mapId = "felis";
        DateTimeOffset time = new(DateTime.Today.AddHours(12));
        static KiboSite Site(string id, double x, double y = 100, string kind = "special") =>
            new(id, kind, "", id, x, y, 1, false, null, []);
        DiscoveryMeasurement Observed(long id, double x, int quality = 206, DiscoveryProof? proof = null) =>
            new(new(id, time, "discovery.special", new(x, 100), mapId, $"patrol:{id}", "measured"), quality, proof);
        static DiscoverySnapshot Batch(params DiscoveryMeasurement[] all) =>
            new(all.Select(s => s.Item).ToArray(), all.ToDictionary(s => s.Item.Id));
        KiboMap atlas = new(mapId, "test", [
            Site("a", 100), Site("b", 200), Site("c", 205),
            Site("d", 300), Site("boss", 305, kind: "boss"), Site("e", 400), Site("reward", 400, 120, "boss"),
            Site("f", 500), Site("g", 600), Site("h", 611), Site("i", 700),
            Site("j", 800), Site("k", 812), Site("l", 900), Site("middle", 900, 110, "boss")
        ]);
        var stable = new DiscoveryProof("near", [], 100, 2500, new(506.9, 100), new(507.2, 100));
        var batch = Batch(Observed(1, 104.1), Observed(2, 200.5), Observed(3, 305), Observed(4, 401),
            Observed(5, 507, 204, stable), Observed(6, 604.9), Observed(7, 706.1),
            Observed(8, 801), Observed(9, 811), Observed(10, 901));
        var list = service.MapPage(batch, 1, 100, _ => atlas);
        var markers = list.Items.ToDictionary(d => d.Id);
        Check(list.Total == 10 && markers[1] is { Position.X: 104.1, Habitat: { X: 100 }, Association: "matched" },
            "legacy measured position and independently anchored display point");
        Close(markers[1].Habitat!.Distance, 4.1, "offset from habitat");
        Check(markers[2].Association == "ambiguous" && markers[6].Association == "ambiguous",
            "ambiguous competing sites include the runner-up outside the accepted radius");
        Check(markers[3].Association == "boss" && markers[4].Association == "boss" &&
            markers[10].Association == "matched", "boss and its reward compete without blocking an entire strip");
        Check(markers[5].Habitat?.Id == "f" && markers[7].Association == "far",
            "only a stable direct track may extend the match");
        Check(markers[8].Habitat?.Id == "j" && markers[9].Habitat?.Id == "k",
            "two distinct neighboring markers retain individual sites");
        var l = Observed(11, 98, 206, stable with { Track = "L", Peers = ["R"] });
        var r = Observed(12, 102, 206, stable with { Track = "R", Peers = ["L"] });
        var peerBatch = Batch(l, r);
        Check(service.MapPage(peerBatch, 1, 1, _ => atlas).Items is [{ Habitat: null, Association: "occupied" }] &&
            service.MapPage(peerBatch, 2, 1, _ => atlas).Items is [{ Habitat: null, Association: "occupied" }],
            "a station claimed by two distinct same-day sightings is never assigned twice across pages");
        var differentDay = r with { Item = r.Item with { Time = time.AddDays(-1) } };
        var otherMap = r with { Item = r.Item with { MapId = "sprout-valley", Id = 13 } };
        var split = service.MapPage(Batch(l, differentDay, otherMap), 1, 10, key => atlas with { MapId = key });
        Check(split.Items.All(d => d.Habitat?.Id == "a"), "map and date have independent claims");
        KiboAssociation Single(DiscoveryMeasurement measure) => service.Association(atlas, Batch(measure), measure.Item);
        Check(Single(Observed(14, 102, 0)).Association == "unverified", "missing quality is not a position fix");
        Check(Single(Observed(15, 104.1, 103)).Habitat == null && Single(Observed(16, 103.9, 103)).Habitat != null,
            "bearing intersections require tighter proximity");
        Check(Single(Observed(17, 507, 204, stable with { LastPoint = new(510, 100) })).Habitat == null,
            "drifting evidence cannot expand the match");
        Check(Single(Observed(18, 720, 208)).Association == "far", "no forced match for a distant site");
        Check(service.Association(new(mapId, "", []), Batch(l), l.Item).Association == "unavailable",
            "missing catalog still returns the measurement");
    }

    private static async Task<DiscoveryContext> SeedKibo(string folder)
    {
        var log = new RecentLog();
        await using (var writer = new RunJournal(folder, log))
        {
            writer.Begin(77, "patrol", "route", 2, "r", "felis");
            writer.RecordDiscovery(77, "discovery.special", new(51, 82), "felis", "direct", 206,
                new DiscoveryProof("selected", [], 0, 600, null, null));
            writer.Finish(77, "task.done", 2, 3000);
        }
        await using var reader = new RunJournal(folder, log);
        long id = reader.Discoveries(1, 1).Items[0].Id;
        var snapshot = reader.DiscoverySnapshot();
        Check(ReferenceEquals(snapshot, reader.DiscoverySnapshot()) &&
            snapshot.Measurements[id] is { Quality: 206, Proof.Track: "selected" }, "reuse immutable location evidence");
        reader.Mark("discovery.special", new(52, 82), "felis", "manual", "private");
        reader.Mark("discovery.egg", new(51, 82), "felis", "manual", "egg");
        var after = reader.DiscoverySnapshot();
        Check(!ReferenceEquals(snapshot, after) && after.Rows.Count == 3 && after.Measurements.Count == 1,
            "manual and egg observations invalidate the cache without competing with patrol sightings");
        Check(reader.LookupDiscovery(id, "sprout-valley") == null, "discovery ID cannot cross map boundaries");
        return reader.LookupDiscovery(id, "felis") ?? throw new InvalidOperationException("missing discovery");
    }
}
