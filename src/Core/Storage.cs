using System.Text.Json;
using System.Text.Json.Serialization;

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

public sealed class RecentLog
{
    private readonly Queue<LogLine> _lines = new(80);
    private readonly Lock _gate = new();

    public void Add(string key, string detail = "")
    {
        lock (_gate)
        {
            if (_lines.Count == 80) _lines.Dequeue();
            _lines.Enqueue(new(DateTimeOffset.Now, key, detail));
        }
    }

    public LogLine[] Lines()
    {
        lock (_gate) return _lines.ToArray();
    }
}
