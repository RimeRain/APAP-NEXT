using Apap.Core;
using Microsoft.Data.Sqlite;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void Journal()
    {
        var folder = Directory.CreateTempSubdirectory("apap-journal-");
        string path = Path.Combine(folder.FullName, "runs.sqlite3");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, DefaultTimeout = 3
        }.ToString());
        try
        {
            db.Open();
            using (var legacy = db.CreateCommand())
            {
                legacy.CommandText = """
                    CREATE TABLE runs (
                        id INTEGER PRIMARY KEY, started INTEGER NOT NULL, plugin TEXT NOT NULL,
                        label TEXT NOT NULL, status TEXT NOT NULL, goal INTEGER NOT NULL DEFAULT 0,
                        total INTEGER NOT NULL, duration INTEGER NOT NULL DEFAULT 0);
                    INSERT INTO runs VALUES (1,$time,'patrol','original','task.completed',4,4,321);
                    INSERT INTO runs VALUES (2,$time,'patrol','interrupted','task.running',1,4,70);
                    CREATE TABLE samples (
                        id INTEGER PRIMARY KEY, run INTEGER NOT NULL, x REAL NOT NULL, y REAL NOT NULL);
                    INSERT INTO samples VALUES (1,1,70,55);
                    CREATE TABLE discoveries (
                        id INTEGER PRIMARY KEY, time INTEGER NOT NULL, kind TEXT NOT NULL,
                        x REAL NOT NULL, y REAL NOT NULL, map TEXT NOT NULL, origin TEXT NOT NULL, note TEXT NOT NULL);
                    INSERT INTO discoveries VALUES (1,$time,'discovery.egg',100,200,'felis','patrol:1','yesterday');
                    """;
                legacy.Parameters.AddWithValue("$time", new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds() - 1);
                legacy.ExecuteNonQuery();
            }
            db.Close();
            CheckJournal(folder.FullName).GetAwaiter().GetResult();
            CheckDiscoveryGroups(folder.FullName).GetAwaiter().GetResult();
            db.Open();
            using var columns = db.CreateCommand();
            columns.CommandText = """
                SELECT count(*) FROM pragma_table_info('runs')
                WHERE name IN ('route_id','map_id') AND type='TEXT' AND "notnull"=1
                """;
            Check((long)columns.ExecuteScalar()! == 2, "journal identity columns migrated once");
            columns.CommandText = "SELECT count(*) FROM discoveries WHERE map='test'";
            Check((long)columns.ExecuteScalar()! == 10, "display grouping preserves raw records");
        }
        finally
        {
            db.Close();
            SqliteConnection.ClearPool(db);
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" }) File.Delete(path + suffix);
            folder.Delete();
        }
    }


    private static async Task CheckDiscoveryGroups(string folder)
    {
        const string special = "discovery.special";
        var log = new RecentLog();
        static DiscoveryProof Contact(string id, string? peer = null) =>
            new(id, peer == null ? [] : [peer], 1000, 3000, null, null);
        await using (var writer = new RunJournal(folder, log))
        {
            // A pair initially separated by 8 m later converges to 3.6 m. Preserve both
            // source tracks even when the stronger observation becomes the displayed one.
            writer.RecordDiscovery(9, special, new(500, 100), "test", "early", 201, Contact("first"));
            writer.RecordDiscovery(9, special, new(508, 100), "test", "early", 201, Contact("second"));
            writer.RecordDiscovery(9, special, new(501.2, 100), "test", "strong", 207, Contact("first"));
            writer.RecordDiscovery(9, special, new(504.8, 100), "test", "weak", 206, Contact("second"));
            writer.RecordDiscovery(9, special, new(751.2, 100), "test", "bad relocation", 208, Contact("first"));
            writer.RecordDiscovery(9, special, new(601, 100), "test", "left", 207, Contact("l", "r"));
            writer.RecordDiscovery(9, special, new(604, 100), "test", "right", 206, Contact("r", "l"));
            // Movement over 4 m requires positive continuity evidence.
            writer.RecordDiscovery(9, special, new(701, 100), "test", "moving", 207,
                Contact("before") with { LastPoint = new(703, 100) });
            writer.RecordDiscovery(9, special, new(706, 100), "test", "continued", 205,
                Contact("after") with { FirstMs = 3200, LastMs = 5100, FirstPoint = new(704, 100) });
            writer.RecordDiscovery(9, special, new(801, 100), "test", "unique", 207, Contact("one"));
            writer.RecordDiscovery(9, special, new(806, 100), "test", "neighbour", 207, Contact("two"));
            writer.RecordDiscovery(9, special, new(901, 100), "test", "verified image", 207,
                Contact("image1") with { Image = "same-pixels", Origin = new(905, 96) });
            writer.RecordDiscovery(9, special, new(1151, 100), "test", "stale image", 205,
                Contact("image2") with { Image = "same-pixels", Origin = new(1155, 96) });
        }
        await using var reader = new RunJournal(folder, log);
        var all = reader.Discoveries(1, 100);
        var rows = all.Items.Where(x => x.MapId == "test").ToList();
        Check(rows.Count == 7, "only distinct supported patrol discoveries appear");
        Check(rows.Any(x => x.Detail == "strong") && !rows.Any(x => x.Detail is "weak" or "bad relocation"),
            "converged tracks show the stronger location");
        Check(rows.Count(x => x.Detail is "left" or "right") == 2, "co-visible special icons never merge");
        Check(rows.Count(x => x.Detail is "moving" or "continued") == 1, "evidence connects a moving target");
        Check(rows.Count(x => x.Detail is "unique" or "neighbour") == 2, "no radius inflation for a second icon");
        Check(rows.Any(x => x.Detail == "verified image") && !rows.Any(x => x.Detail == "stale image"),
            "reused image does not create a marker 250 metres away");
        var paged = Enumerable.Range(1, (int)((all.Total + 1) / 2))
            .SelectMany(page => reader.Discoveries(page, 2).Items);
        Check(paged.SequenceEqual(all.Items), "group before counting and paginating");
        Check(!log.Lines().Any(l => l.Key.StartsWith("storage.")), "grouping does not interrupt the writer");
    }

    private static async Task CheckJournal(string folder)
    {
        const string egg = "discovery.egg", special = "discovery.special";
        var log = new RecentLog();
        var p = new WorldPoint(100, 200);
        await using (var journal = new RunJournal(folder, log))
        {
            var history = journal.History(1, 10);
            Check(history.Total == 2 && history.Items.Single(x => x.Id == 1) is
                { RouteName: "original", RouteId: "", MapId: "", Status: "task.completed",
                  GoalIndex: 4, GoalCount: 4, DurationMs: 321 }, "migration keeps completed legacy run");
            Check(history.Items.Single(x => x.Id == 2).Status == "task.interrupted", "recover unfinished run");
            Check(journal.Track(1, null).Points is [{ X: 70, Y: 55 }], "migration keeps legacy track");
            journal.Begin(3, "patrol", "new", 6, "route-a", "felis");
            journal.Finish(3, "task.completed", 6, 456);
            journal.Begin(17, "patrol", "obstacle", 5, "route-b", "felis");
            journal.Finish(17, "task.unavailable", 2, 3120, "nav.flightLost");
            journal.Begin(18, "rewards", "daily", 1);
            journal.Finish(18, "task.done", 1, 123);
            journal.Mark(egg, p, "felis", "manual", "personal");
            journal.RecordDiscovery(3, egg, new(96, 200), "felis", "bearing", 103);
            journal.RecordDiscovery(4, egg, p, "felis", "near", 202);
        }

        // Closing the journal drains its writer. Reopen before submitting weaker evidence to
        // verify that the ranking survives a process restart.
        await using (var journal = new RunJournal(folder, log))
        {
            Check(journal.LastPatrol() is { Id: 17, Reason: "nav.flightLost", GoalIndex: 2, GoalCount: 5 },
                "last patrol survives restart and excludes later rewards");
            Check(journal.History(1, 10).Items.Single(x => x.Id == 1).Reason == "",
                "do not invent causes for old records");
            Check(journal.History(1, 10).Items.Single(x => x.Id == 3) is
                { RouteId: "route-a", MapId: "felis", DurationMs: 456 }, "new run preserves map and route");
            journal.RecordDiscovery(5, egg, new(102, 201), "felis", "weaker", 105);
            journal.RecordDiscovery(5, egg, new(103, 200), "felis", "equal", 202);
            journal.RecordDiscovery(5, special, p, "felis", "special", 201);
            journal.RecordDiscovery(5, egg, p, "sprout-valley", "other map", 201);
            journal.RecordDiscovery(5, egg, new(105, 200), "felis", "neighbour", 201);
        }
        await using (var journal = new RunJournal(folder, log))
        {
            var page = journal.Discoveries(1, 20);
            Check(page.Total == 6, "same-day patrol records merge within four metres");
            var entries = page.Items;
            Check(entries.Single(d => d.Id == 1) is { Source: "patrol:1", Detail: "yesterday" },
                "preserve discovery immediately before local midnight");
            Check(entries.Single(d => d.Source == "manual").Detail == "personal", "manual record independent");
            Check(entries.Single(d => d.Source == "patrol:4") is
                { Detail: "near", Position: { X: 100, Y: 200 } }, "stronger fix wins across routes and restarts");
            Check(entries.Single(d => d.Kind == special).Detail == "special", "separate kind at same position");
            Check(entries.Single(d => d.MapId == "sprout-valley").Detail == "other map", "separate map");
            Check(entries.Single(d => d.Detail == "neighbour").Position.X == 105, "keep nearby distinct icon");
            Check(!log.Lines().Any(l => l.Key.StartsWith("storage.")), "no journal writer errors");
        }
    }
}
