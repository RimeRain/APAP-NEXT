using APAPNext.Core.Screen;
using APAPNext.Core.Storage;

internal static class M3ScreenStorageTests
{
    public static void Run(Action<bool, string> check)
    {
        Navigation(check);
        Popup(check);
        var root = Directory.CreateTempSubdirectory("apap-m3-");
        try
        {
            Screens(root.FullName, check);
            Database(Path.Combine(root.FullName, "data", "apap.db"), check);
            Config(root.FullName, check);
        }
        finally { root.Delete(true); }
    }

    private static void Navigation(Action<bool, string> check)
    {
        var graph = new PageGraph([
            new("direct", "a", "c", 9, PageAction.Click, "link"),
            new("menu", "a", "b", 4, PageAction.Click, "menu"),
            new("key", "a", "b", 1, PageAction.Shortcut, "K"),
            new("back", "b", "a", 1, PageAction.Escape),
            new("next", "b", "c", 2, PageAction.Click, "tab"),
            new("risk", "c", "d", 1, PageAction.Click, "option", PagePermission.Spend | PagePermission.Purchase),
            new("exit", "c", "e", 1, PageAction.Escape, Requires: PagePermission.Exit)
        ]);
        var goal = graph.NavigateTo("c");
        check(goal.Plan(new("a")) is [{ Id: "key" }, { Id: "next" }], "Dijkstra cheaper parallel edge and indirect route");
        goal.ReportFailure("key");
        check(goal.Plan(new("a")) is [{ Id: "menu" }, { Id: "next" }], "penalty targets a single edge");
        goal.ReportFailure("next");
        check(goal.Plan(new("a")) is [{ Id: "direct" }], "avoid failed downstream edge");
        check(goal.Plan(new("b")) is [{ Id: "back" }, { Id: "direct" }], "replan from actual page");
        check(graph.NavigateTo("c").Plan(new("a"))![0].Id == "key", "goal-local penalties");
        check(goal.Plan(new("c")) is [] && graph.NavigateTo("a").Plan(new("c")) == null, "arrival vs no reverse path");
        check(goal.Plan(new("a", "modal")) == null && goal.Plan(new(null)) == null
            && goal.Plan(new("c", Transition: true)) == null && goal.Plan(new("a", UnknownOverlay: true)) == null,
            "only unobstructed recognized base pages can navigate");
        check(graph.NavigateTo("d", PagePermission.Spend).Plan(new("c")) == null
            && graph.NavigateTo("e").Plan(new("c")) == null, "missing risk permissions");
        check(graph.NavigateTo("d", PagePermission.Spend | PagePermission.Purchase).Plan(new("c")) is [{ Id: "risk" }],
            "all risk permissions granted");
    }

    private static void Popup(Action<bool, string> check)
    {
        var blocked = new ScreenArea(0, 0, .3, .3);
        var close = new ScreenArea(.7, .1, .1, .1);
        var blank = new ScreenArea(.1, .8, .1, .1);
        var policy = new PopupEscapePolicy(["risk"], 8);
        EscapeStep? Next() => policy.Next([blocked, close], [blocked, blank], [new(new(.29, .2, .1, .1), "RISK!")]);
        check(Next() == new EscapeStep(EscapeAction.Close, close), "exclude partial danger overlap before close");
        check(Next() == new EscapeStep(EscapeAction.Blank, blank), "safe blank after close");
        check(Next()?.Action == EscapeAction.Escape && Next() == null, "single final Escape");
        var limited = new PopupEscapePolicy(["risk"], 1);
        check(limited.Next([], [blank], [])?.Action == EscapeAction.Blank && limited.Next([], [], []) == null,
            "skip absent candidates and enforce attempt budget");
        check(new PopupEscapePolicy([]).Next([close], [blank], [])?.Action == EscapeAction.Escape,
            "no blind click without risk vocabulary");
    }

    private static void Screens(string root, Action<bool, string> check)
    {
        var common = Directory.CreateDirectory(Path.Combine(root, "common")).FullName;
        var local = Directory.CreateDirectory(Path.Combine(root, "zh-CN")).FullName;
        File.WriteAllText(Path.Combine(common, "screens.json"), """
            {
              "features": {
                "anchor": {"area":{"width":1,"height":1},"template":"icon.bin"},
                "title": {"area":{"width":1,"height":1},"include":["default"]},
                "mask": {"area":{"width":1,"height":1}},
                "loading": {"area":{"width":1,"height":1}}
              },
              "pages": {
                "home":{"layer":"BasePage","required":["anchor"],"excluded":["title"]},
                "list":{"layer":"BasePage","required":["anchor","title"]},
                "dialog":{"layer":"Overlay","required":["mask"]},
                "wait":{"layer":"Transition","required":["loading"]}
              },
              "dangerWords":["risk"]
            }
            """);
        File.WriteAllText(Path.Combine(common, "icon.bin"), "fixture");
        File.WriteAllText(Path.Combine(local, "screens.json"), """
            {
              "features":{"title":{"area":{"width":1,"height":1},"include":["local"],"exclude":["inactive"],"requireHighlight":true}},
              "pages":{"other":{"layer":"BasePage","required":["title"],"interactions":{"button":{"width":0.1,"height":0.1}}}},
              "dangerWords":["extra"]
            }
            """);
        var model = ScreenModel.Load(root, "zh-CN");
        var title = model.Features["title"];
        check(title.MatchesText("local", true) && !title.MatchesText("inactive local", true)
            && !title.MatchesText("local", false), "localized OCR include, exclude and highlight");
        check(model.Features["anchor"].Template == Path.Combine(common, "icon.bin") && model.DangerWords.Length == 2,
            "common template fallback and combined danger vocabulary");
        check(ScreenModel.Load(root, "zh-TW").Features["title"].MatchesText("default", false), "missing locale falls back to common");
        check(model.Recognize(new HashSet<string> { "anchor", "mask" }) == new ScreenState("home", "dialog"), "overlay and base coexist");
        check(model.Recognize(new HashSet<string> { "title" }).BasePage == "other"
            && model.Pages["other"].Interactions!["button"].Valid, "identity independent of interactions");
        check(model.Recognize(new HashSet<string> { "anchor", "title" }).Top == ScreenLayer.Unknown, "ambiguous base withheld");
        check(model.Recognize(new HashSet<string> { "anchor", "loading" }).Transition, "transition overrides page");
        check(model.Recognize(new HashSet<string> { "anchor" }, true).UnknownOverlay, "unknown overlay blocks base");
    }

    private static void Database(string path, Action<bool, string> check)
    {
        var run = new TaskRun(42, "test's run", DateTimeOffset.UnixEpoch, "active");
        var item = new Discovery("egg", "m", 1.25, -3.5, "scan", "42:3");
        var shot = new ChestSnapshot(new(2026, 1, 2), "r", "p", "tp", "captures/p.jpg", 1, 2);
        long runId, discoveryId, shotId;
        using (var writer = new AppDb(path))
        {
            runId = writer.AddRun(run);
            discoveryId = writer.AddDiscovery(item);
            shotId = writer.AddSnapshot(shot);
        }
        using var db = new AppDb(path);
        check(db.GetRun(runId) == run && db.GetDiscovery(discoveryId) == item
            && db.Snapshots(shot.Date).Single() == (shotId, shot), "three tables persist across reopen");
        var end = run.Started.AddSeconds(10);
        check(db.FinishRun(runId, "done", end) && db.GetRun(runId) == run with { Ended = end, Status = "done" }, "finish task");
        check(db.ConfirmDiscovery(discoveryId, true) && db.GetDiscovery(discoveryId) == item with { Confirmed = true }, "confirm discovery");
        foreach (var status in new[] { ReviewStatus.Found, ReviewStatus.Empty })
            check(db.Review(shotId, status, "note's") && db.Snapshots(shot.Date).Single().Item == shot with { Status = status, Note = "note's" }, $"review {status}");
        check(db.Snapshots(shot.Date.AddDays(1)).Count == 0, "daily review isolation");
        check(db.DeleteRun(runId) && db.GetRun(runId) == null && db.DeleteDiscovery(discoveryId)
            && db.GetDiscovery(discoveryId) == null && db.DeleteSnapshot(shotId) && db.Snapshots(shot.Date).Count == 0,
            "delete from all three tables");
    }

    private static void Config(string root, Action<bool, string> check)
    {
        var store = new JsonConfigStore(root, Path.Combine(root, "routes"));
        const string name = "route.json";
        File.WriteAllText(Path.Combine(root, name), "1");
        store.Save(name, 2);
        store.Save(name, 3);
        var source = Path.Combine(root, "data", name);
        File.WriteAllText(source, "4");
        var first = store.Import(source);
        File.WriteAllText(source, "5");
        var second = store.Import(source);
        check(first != second && store.Load<int>(ConfigOrigin.Imported, first) == 4
            && store.Load<int>(ConfigOrigin.Imported, second) == 5, "import never overwrites");
        check(store.Load<int>(ConfigOrigin.BuiltIn, name) == 1 && store.Load<int>(ConfigOrigin.User, name) == 3,
            "isolated built-in and user updates");
        try { store.Save(name, double.NaN); }
        catch (ArgumentException) { check(store.Load<int>(ConfigOrigin.User, name) == 3, "failed save preserves previous JSON"); return; }
        throw new InvalidOperationException("Invalid JSON number saved");
    }
}
