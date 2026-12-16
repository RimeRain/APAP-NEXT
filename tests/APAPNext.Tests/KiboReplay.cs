using APAPNext.Games.AzurPromilia.Perception;
using OpenCvSharp;

internal static class KiboReplay
{
    public static void Run(string source, int left, int top)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-Next", "data");
        using var mini = new SpecialKiboClassifier(Path.Combine(dir, "special_kibo.onnx"));
        using var world = new SpecialKiboClassifier(Path.Combine(dir, "models", "world_buoy_cnn.onnx"));
        if (File.Exists(source))
        {
            using var image = Cv2.ImDecode(File.ReadAllBytes(source), ImreadModes.Color);
            using var frame = image.SubMat(new Rect(left, top, 1920, 1080));
            foreach (var model in new[] { mini, world })
                foreach (var p in IconScanner.Candidates(frame, model.IsWorld))
                    Console.WriteLine($"{p} special={model.Predict(frame, p.X, p.Y).SpecialKibo:F4}");
            var observations = IconScanner.Scan(frame, mini, world, 0, 0, 1, "test", "frame", default);
            var tracker = new DiscoveryTracker(1);
            var first = tracker.Update(observations, 0, frame, true);
            Console.WriteLine($"first frame confirmed={first.Length} evidence={first.Count(h => h.Encode != null)}");
            if (first.Length > 0)
            {
                if (first.Length != 1 || first[0].Kind != "special_kibo" || first[0].Source == "world_observer" ||
                    !first[0].Confirmed || first[0].Encode == null || first[0].Encode!().Item1.Length == 0)
                    throw new InvalidDataException("Missing minimap evidence");
                foreach (var hit in observations)
                    if (new DiscoveryTracker(1).Update([hit], 0, frame, true).Length != 0)
                        throw new InvalidDataException("Single view confirmed too early");
                if (new DiscoveryTracker(1).Update(observations, 0, frame, false).Length != 0 ||
                    new DiscoveryTracker(1).Update([.. observations, observations[0]], 0, frame, true).Length != 0 ||
                    tracker.Update(observations, 200, frame, true).Any(d => d.Source != "world_observer"))
                    throw new InvalidDataException("Ambiguous, unreliable or duplicate confirmation");
            }
            foreach (var item in observations)
                Console.WriteLine($"{item.Hit.Kind} {item.Hit.Source} {item.ScreenX} {item.ScreenY}");
            return;
        }
        int total = 0, found = 0;
        using var canvas = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        using var roi = canvas.SubMat(new Rect(34, 13, 220, 220));
        foreach (var file in Directory.EnumerateFiles(source, "*_minimap.jpg", SearchOption.AllDirectories).Order())
        {
            using var crop = Cv2.ImDecode(File.ReadAllBytes(file), ImreadModes.Color);
            if (crop.Size() != roi.Size()) continue;
            crop.CopyTo(roi);
            var icons = IconScanner.Scan(canvas, mini, null, 0, 0, 1, "test", "frame", default);
            if (icons.Any(i => i.Hit.Kind == "special_kibo"))
            {
                if (Environment.GetEnvironmentVariable("APAP_REPLAY_DETAIL") == "1")
                    Console.WriteLine($"match {file}");
                found++;
            }
            total++;
        }
        Console.WriteLine($"special_kibo frames={found}/{total}");
    }
}
