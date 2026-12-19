using System.Threading.Channels;
using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

/// <summary>
/// Keeps pictures of single moments: a special kibo found on a line, or a mount that failed while
/// the developer option is on. The picture is encoded on the spot and written by a background
/// task for mount diagnostics. Finds are saved before their names enter the journal.
/// </summary>
public sealed class FarmShots : IDisposable
{
    public const string Found = "found", Mount = "mount";
    private readonly string _home;
    private readonly Channel<(string Path, byte[] Jpeg)> _queue = Channel.CreateBounded<(string, byte[])>(
        new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = false, SingleReader = true });
    private readonly Task _writer;
    private long _sequence = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 100;

    /// <param name="home">The data directory. Pictures go to its <c>found</c> or <c>diagnostics</c> folder.</param>
    public FarmShots(string home)
    {
        _home = home;
        _writer = Task.Run(WriteAsync);
    }

    /// <summary>
    /// Queues the content area of a frame and returns its name, which is later used to read it back.
    /// The name is empty when the frame could not be encoded.
    /// </summary>
    public string Keep(Frame frame, string kind)
    {
        try
        {
            return Encode(frame, kind);
        }
        catch (Exception error) when (error is OpenCVException or ArgumentException or ObjectDisposedException or IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private string Encode(Frame frame, string kind)
    {
        using var view = frame.View();
        using var area = view.Crop(frame.Content);
        using var bgr = new Mat();
        Cv2.CvtColor(area, bgr, ColorConversionCodes.BGRA2BGR);
        var jpeg = bgr.ToBytes(".jpg", [new ImageEncodingParam(ImwriteFlags.JpegQuality, 88)]);
        string name = $"{kind}-{Interlocked.Increment(ref _sequence):D22}.jpg";
        if (kind == Found)
        {
            string directory = Path.Combine(_home, Found);
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, name), jpeg);
        }
        else _queue.Writer.TryWrite((Path.Combine(_home, "diagnostics", name), jpeg));
        return name;
    }

    /// <summary>The full path of a kept picture, or null when no picture has that name.</summary>
    public string? PathOf(string name)
    {
        bool mount = name.StartsWith(Mount + "-", StringComparison.Ordinal);
        bool plain = name.Length is > 6 and <= 64 && name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');
        return plain && (mount || name.StartsWith(Found + "-", StringComparison.Ordinal))
            ? Path.Combine(_home, mount ? "diagnostics" : Found, name) : null;
    }

    private async Task WriteAsync()
    {
        await foreach (var (path, jpeg) in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, jpeg).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A picture that cannot be stored is lost; the record of the event stays.
            }
        }
    }

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _writer.GetAwaiter().GetResult();
    }
}
