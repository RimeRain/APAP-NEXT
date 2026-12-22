using System.Security.Cryptography;
using System.Text;

namespace Apap.Games.AzurPromilia.Vision;

// One offline radial100 result per cell. Never build the atlas on the navigation thread.
internal sealed class CameraQuality
{
    public const int Step = 16, Directions = 36;
    private readonly int columns;
    private readonly byte[] cells;
    private CameraQuality(int width, byte[] values) => (columns, cells) = (Columns(width), values);
    private static int Columns(int size) => (size + Step - 1) / Step;
    private static string Key(string digest, int w, int h) => $"camera-radial100-v1-{digest}-{w}x{h}.bin";

    // A wrong accepted direction vetoes the cell. Refusals alone are not wrong directions.
    internal static byte Score(int good, int bad) => bad == 0 && good is >= 0 and <= Directions ? (byte)good : (byte)0;
    internal static bool Allows(int? score) => score is null or > Directions / 2;
    public int At(int x, int y) => cells[y / Step * columns + x / Step];

    public static CameraQuality? Load(string? directory, string digest, int w, int h)
    {
        if (directory == null) return null;
        string key = Key(digest, w, h);
        try
        {
            using var stream = File.OpenRead(Path.Combine(directory, key));
            int count = Columns(w) * Columns(h);
            if (stream.Length != count + SHA256.HashSizeInBytes) return null;
            byte[] values = new byte[count];
            stream.ReadExactly(values);
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            stream.ReadExactly(hash);
            return hash.SequenceEqual(Checksum(key, values)) ? new(w, values) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static byte[] Checksum(string key, byte[] values) => SHA256.HashData([.. Encoding.ASCII.GetBytes(key), .. values]);

    internal static void Save(string directory, string digest, int w, int h, byte[] good, byte[] bad)
    {
        if (good.Length != Columns(w) * Columns(h) || bad.Length != good.Length) throw new InvalidDataException();
        byte[] cells = new byte[good.Length];
        for (int i = 0; i < cells.Length; i++) cells[i] = Score(good[i], bad[i]);
        string key = Key(digest, w, h);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, key), temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, [.. cells, .. Checksum(key, cells)]);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
