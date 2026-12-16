using OpenCvSharp;
using System.Text.Json;

internal static class Calibration
{
    private sealed record Sample(string File, int X, int Y);

    // A pixel-wise median keeps the stable HUD foreground across different terrain and lighting.
    public static int Create(string manifest, string root)
    {
        var groups = JsonSerializer.Deserialize<Dictionary<string, Sample[]>>(File.ReadAllText(manifest),
            JsonSerializerOptions.Web) ?? throw new InvalidDataException("Empty manifest");
        string folder = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        using var result = new MemoryStream();
        result.Write("APAPVIS1"u8);
        foreach (var (name, w, h) in new[] { ("egg", 19, 23), ("special", 21, 23), ("worldEgg", 24, 30), ("worldSpecial", 29, 31) })
        {
            if (!groups.TryGetValue(name, out var list) || list is not { Length: >= 3 and <= 256 })
                throw new InvalidDataException($"Provide 3 to 256 aligned samples for {name}");
            var samples = new List<byte[]>();
            foreach (var sample in list)
            {
                if (sample == null || string.IsNullOrWhiteSpace(sample.File)) throw new InvalidDataException(name);
                using var frame = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(folder, sample.File)), ImreadModes.Color);
                var rect = new Rect(sample.X - w / 2, sample.Y - h / 2, w, h);
                if (frame.Empty() || rect.Intersect(new Rect(0, 0, frame.Width, frame.Height)) != rect)
                    throw new InvalidDataException($"Invalid sample region in {name}");
                using var tile = new Mat(frame, rect);
                using var copy = tile.Clone();
                var bytes = new byte[w * h * 3];
                System.Runtime.InteropServices.Marshal.Copy(copy.Data, bytes, 0, bytes.Length);
                samples.Add(bytes);
            }
            var column = new byte[list.Length];
            for (int i = 0; i < w * h * 3; i++)
            {
                for (int j = 0; j < samples.Count; j++) column[j] = samples[j][i];
                Array.Sort(column);
                result.WriteByte((byte)((column[(column.Length - 1) / 2] + column[column.Length / 2]) / 2));
            }
        }
        string dest = Path.Combine(root, "discovery");
        Directory.CreateDirectory(dest);
        using var sink = new FileStream(Path.Combine(dest, "profile-v1.bin"), FileMode.CreateNew, FileAccess.Write);
        result.Position = 0;
        result.CopyTo(sink);
        return (int)result.Length;
    }
}
