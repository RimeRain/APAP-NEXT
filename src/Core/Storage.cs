using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Apap.Core;

public sealed class DataError(string key, Exception? inner = null) : Exception(key, inner)
{
    public string Key { get; } = key;
}

public static class JsonFile
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(
            System.Text.Unicode.UnicodeRanges.BasicLatin,
            System.Text.Unicode.UnicodeRanges.CjkUnifiedIdeographs,
            System.Text.Unicode.UnicodeRanges.CjkSymbolsandPunctuation,
            System.Text.Unicode.UnicodeRanges.HalfwidthandFullwidthForms),
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 48
    };
    private static readonly JsonSerializerOptions Pretty = new(Options) { WriteIndented = true };

    public static T Read<T>(string path) where T : class
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new DataError("error.json");
    }

    public static void Save<T>(string path, T value)
    {
        string destination = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string writing = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(writing, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, value, Pretty);
                file.Flush(true);
            }
            File.Move(writing, destination, true);
        }
        finally
        {
            if (File.Exists(writing)) File.Delete(writing);
        }
    }
}

public sealed record LogLine(DateTimeOffset Time, string Key, string Detail);

public sealed class RecentLog : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private const int LiveCapacity = 80;
    private const int ExportCapacity = 400;
    private readonly Queue<LogLine> _lines = new(ExportCapacity);
    private readonly Lock _gate = new();
    private readonly string? _logDirectory;
    private readonly Channel<LogLine>? _sink;
    private readonly Task? _writer;
    private bool _disposed;

    public Action<LogLine>? OnAdded { get; set; }

    public RecentLog(string? logDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(logDirectory))
        {
            _logDirectory = Path.GetFullPath(logDirectory);
            _sink = Channel.CreateBounded<LogLine>(new BoundedChannelOptions(2048)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest
            });
            _writer = Task.Run(WriteLoopAsync);
        }
    }

    public void Add(string key, string detail = "")
    {
        var entry = new LogLine(DateTimeOffset.Now, key, detail);
        lock (_gate)
        {
            if (_lines.Count == ExportCapacity) _lines.Dequeue();
            _lines.Enqueue(entry);
        }
        _sink?.Writer.TryWrite(entry);
        try { OnAdded?.Invoke(entry); } catch { }
    }

    public LogLine[] Lines()
    {
        lock (_gate) return _lines.Count <= LiveCapacity ? _lines.ToArray() : _lines.TakeLast(LiveCapacity).ToArray();
    }

    public LogLine[] ExportLines()
    {
        lock (_gate) return _lines.ToArray();
    }

    private async Task WriteLoopAsync()
    {
        if (_sink == null || _logDirectory == null) return;
        try
        {
            Directory.CreateDirectory(_logDirectory);
            var reader = _sink.Reader;
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                var batch = new List<LogLine>(32);
                while (batch.Count < 128 && reader.TryRead(out var item))
                    batch.Add(item);
                if (batch.Count == 0) continue;

                string file = Path.Combine(_logDirectory, $"run-{batch[0].Time:yyyyMMdd}.log");
                using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var sw = new StreamWriter(stream, Utf8NoBom);
                foreach (var item in batch)
                {
                    if (string.IsNullOrEmpty(item.Detail))
                        await sw.WriteLineAsync($"{item.Time:yyyy-MM-dd HH:mm:ss.fff} [{item.Key}]").ConfigureAwait(false);
                    else
                        await sw.WriteLineAsync($"{item.Time:yyyy-MM-dd HH:mm:ss.fff} [{item.Key}] {item.Detail}").ConfigureAwait(false);
                }
                await sw.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort diagnostic persistence; never fail execution on log IO errors.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sink?.Writer.TryComplete();
        try { _writer?.Wait(1000); } catch { }
    }
}
