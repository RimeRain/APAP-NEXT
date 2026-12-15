using System;
using System.IO;
using System.IO.Compression;
using ApapNext.Core;
using ApapNext.Games.AzurPromilia;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class WorkshopAndElevationTests
{
    [Fact]
    public void ElevationMap_InterpolatesAltitude_AndChecksFlightClearance()
    {
        var grid = new float[,]
        {
            { 100f, 110f },
            { 120f, 130f }
        };
        var map = new SproutValleyElevationMap("sprout_valley", grid, -100, -100, 100, 100, 4.0, ceilingZ: 200.0);

        Assert.True(map.TrySampleAltitude(0, 0, out var centerAlt));
        Assert.InRange(centerAlt, 114.9, 115.1);

        Assert.True(map.HasFlightClearance(0, 0, 140.0, minClearanceMeters: 2.0));
        Assert.False(map.HasFlightClearance(0, 0, 118.0, minClearanceMeters: 2.0));
        Assert.False(map.HasFlightClearance(0, 0, 198.0, minClearanceMeters: 2.0));
    }

    [Fact]
    public void WorkshopCatalog_BlocksExecutablePayloads_AndIsolatesOverrides()
    {
        Assert.False(WorkshopCatalog.IsSafeRelativePath("payload.dll"));
        Assert.False(WorkshopCatalog.IsSafeRelativePath("scripts/run.ps1"));
        Assert.False(WorkshopCatalog.IsSafeRelativePath("../escape.json"));
        Assert.True(WorkshopCatalog.IsSafeRelativePath("routes/sprout_valley.json"));

        var tmp = Path.Combine(AppContext.BaseDirectory, "apap_ws_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var builtin = Path.Combine(tmp, "builtin");
            var dataWs = Path.Combine(tmp, "data_ws");
            var zipPath = Path.Combine(tmp, "pack.zip");
            Directory.CreateDirectory(builtin);

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var m = zip.CreateEntry("manifest.json");
                using (var w = new StreamWriter(m.Open()))
                    w.Write("{\"id\":\"test.pack\",\"name\":\"Test Pack\",\"version\":\"1.0.0\"}");
                var r = zip.CreateEntry("route.json");
                using (var w = new StreamWriter(r.Open()))
                    w.Write("[{\"X\":1,\"Y\":2}]");
            }

            var catalog = new WorkshopCatalog(builtin, dataWs);
            var res = catalog.ImportZip(zipPath);
            Assert.True(res.Ok);

            Assert.True(catalog.CreateLocalOverride("test.pack").Ok);
            var overrideRoute = Path.Combine(dataWs, "overrides", "test.pack", "route.json");
            File.WriteAllText(overrideRoute, "[{\"X\":99,\"Y\":99}]");

            // Re-importing subscribed pack must not overwrite user's local override
            Assert.True(catalog.ImportZip(zipPath).Ok);
            Assert.Contains("99", File.ReadAllText(overrideRoute));
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true);
        }
    }

    [Fact]
    public void WorkshopCatalog_RejectsPathTraversalAndSiblingPrefix()
    {
        Assert.False(WorkshopCatalog.IsSafePackId("../evil"));
        Assert.False(WorkshopCatalog.IsSafePackId("a/b"));
        Assert.False(WorkshopCatalog.IsSafePackId("a\\b"));
        Assert.True(WorkshopCatalog.IsSafePackId("builtin.sprout-valley_v1"));

        var baseDir = Path.Combine(AppContext.BaseDirectory, "ws_base");
        var sibling = Path.Combine(AppContext.BaseDirectory, "ws_base2", "file.json");
        var inside = Path.Combine(baseDir, "sub", "file.json");
        Assert.False(WorkshopCatalog.IsSubPathOf(baseDir, sibling));
        Assert.True(WorkshopCatalog.IsSubPathOf(baseDir, inside));
    }

    [Fact]
    public void WorkshopCatalog_LoadsRouteWithOverridePrecedence()
    {
        var tmp = Path.Combine(AppContext.BaseDirectory, "apap_ws_route_" + Guid.NewGuid().ToString("N"));
        try
        {
            var builtin = Path.Combine(tmp, "builtin", "demo");
            var dataWs = Path.Combine(tmp, "data_ws");
            Directory.CreateDirectory(builtin);
            File.WriteAllText(Path.Combine(builtin, "manifest.json"), "{\"id\":\"demo.pack\",\"name\":\"Demo\",\"version\":\"1.0.0\"}");
            File.WriteAllText(Path.Combine(builtin, "route.json"), "[{\"X\":10,\"Y\":20,\"ActionTag\":\"pass\"}]");

            var catalog = new WorkshopCatalog(Path.Combine(tmp, "builtin"), dataWs);
            Assert.True(catalog.TryLoadPackRoute("demo.pack", out var baseRoute));
            Assert.Equal(10, baseRoute[0].X);

            Assert.True(catalog.CreateLocalOverride("demo.pack").Ok);
            File.WriteAllText(Path.Combine(dataWs, "overrides", "demo.pack", "route.json"), "[{\"X\":77,\"Y\":88,\"ActionTag\":\"collect\"}]");

            Assert.True(catalog.TryLoadPackRoute("demo.pack", out var overrideRoute));
            Assert.Equal(77, overrideRoute[0].X);

            Assert.True(catalog.RevertLocalOverride("demo.pack").Ok);
            Assert.True(catalog.TryLoadPackRoute("demo.pack", out var revertedRoute));
            Assert.Equal(10, revertedRoute[0].X);
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true);
        }
    }
}
