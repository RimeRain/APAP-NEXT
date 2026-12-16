using APAPNext.Core.Vision;
using APAPNext.Games.AzurPromilia;
using APAPNext.Games.AzurPromilia.Perception;
using Microsoft.Data.Sqlite;
using OpenCvSharp;
using System.Diagnostics;

internal static class SavedMinimaps
{
    // Each JPEG is a resized evidence crop. The stored observer is a consistency reference, not truth.
    public static void Replay()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(dir, "apap.db"), Mode = SqliteOpenMode.ReadOnly }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT d.id, x, y, photo, info FROM discoveries d JOIN discovery_evidence USING(id)
            WHERE d.map_id='felis' AND source='rim_observer' ORDER BY d.id
            """;
        using var reader = cmd.ExecuteReader();
        var atlas = WorldMap.Load("felis");
        var init = Stopwatch.StartNew();
        using var tracker = new MinimapTracker(atlas, 0, 0);
        Console.WriteLine($"atlas initialization {init.Elapsed.TotalMilliseconds:F1} ms");
        List<double> times = [];
        using var classifier = new SpecialKiboClassifier(Path.Combine(dir, "special_kibo.onnx"));
        int hit = 0, far = 0, matched = 0;
        List<double> scans = [];
        while (reader.Read())
        {
            double x = reader.GetDouble(1), y = reader.GetDouble(2);
            using var jpeg = Cv2.ImDecode((byte[])reader[3], ImreadModes.Color);
            using var restored = new Mat();
            Cv2.Resize(jpeg, restored, new Size(220, 220));
            var buffer = new byte[1920 * 1080 * 4];
            using var full = Mat.FromPixelData(1080, 1920, MatType.CV_8UC4, buffer);
            using var mini = full.SubMat(new Rect(34, 13, 220, 220));
            Cv2.CvtColor(restored, mini, ColorConversionCodes.BGR2BGRA);
            tracker.Reanchor(x + 12, y - 8);
            if (tracker.Velocity != null || tracker.NeedsAnchor) throw new InvalidOperationException("Stale anchor state");
            var timer = Stopwatch.StartNew();
            var fix = tracker.Track(new FrameSnapshot(buffer, 1920 * 4, new(0, 0, 1920, 1080)));
            times.Add(timer.Elapsed.TotalMilliseconds);
            timer.Restart();
            var icons = IconScanner.Scan(full, classifier, null, x, y, 1, "felis", "replay", default);
            scans.Add(timer.Elapsed.TotalMilliseconds);
            var info = System.Text.Json.JsonSerializer.Deserialize<APAPNext.Core.Storage.EvidenceInfo>(reader.GetString(4))!;
            double ix = 34 + info.CenterX * 220, iy = 13 + info.CenterY * 220;
            if (icons.Any(i => i.Hit.Kind == "egg" && i.Hit.Source == "rim_observer" &&
                double.Hypot(i.ScreenX - ix, i.ScreenY - iy) < 9)) matched++;
            else Console.WriteLine($"miss {reader.GetInt64(0)} ({ix:F0},{iy:F0}) score={classifier.Predict(full, ix, iy).Egg:F2} " +
                $"seeds={string.Join(",", IconScanner.Candidates(full, false).Where(p => double.Hypot(p.X - ix, p.Y - iy) < 10))}");
            double? error = fix == null ? null : double.Hypot(x - fix.X, y - fix.Y) / atlas.UnitsPerMeter;
            if (error <= 5) hit++;
            else if (error > 5) far++;
            Console.WriteLine($"{reader.GetInt64(0)} {error:F1}m {times[^1]:F1}ms {tracker.Diagnostic}");
        }
        times.Sort();
        scans.Sort();
        if (times.Count == 0) throw new InvalidDataException("No saved rim crops");
        Console.WriteLine($"rim re-detections={matched} scan median={scans[scans.Count / 2]:F1}ms");
        Console.WriteLine($"samples={times.Count} within5m={hit} far={far} median={times[times.Count / 2]:F1}ms");
    }
}
