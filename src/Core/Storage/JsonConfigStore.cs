using System.Text.Json;
using System.Text.RegularExpressions;

namespace APAPNext.Core.Storage;

public enum ConfigOrigin { BuiltIn, Imported, User }

// Instantiate per collection (e.g. routes or config). Only explicit user saves replace a file.
public sealed class JsonConfigStore(string builtInDirectory, string dataDirectory)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public T Load<T>(ConfigOrigin origin, string name)
    {
        using var file = File.OpenRead(Location(origin, name));
        return JsonSerializer.Deserialize<T>(file, Options) ?? throw new InvalidDataException(name);
    }

    public void Save<T>(string name, T value) => Write(ConfigOrigin.User, name, value);

    public string Import(string name, JsonElement value) => Write(ConfigOrigin.Imported, name, value);

    public IEnumerable<string> Names(ConfigOrigin origin)
    {
        var folder = Folder(origin);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.json")
            .Select(path => Path.GetFileName(path)).Order(StringComparer.OrdinalIgnoreCase) : [];
    }

    public string Import(string sourcePath)
    {
        using var source = File.OpenRead(sourcePath);
        using var document = JsonDocument.Parse(source);
        return Write(ConfigOrigin.Imported, Path.GetFileName(sourcePath), document.RootElement);
    }

    private string Location(ConfigOrigin origin, string name)
    {
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.Length <= 5
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\') || name.Contains(':')
            || Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *\.",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new ArgumentException("Expected a JSON filename", nameof(name));
        var path = Path.Combine(Folder(origin), name);
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Linked configuration file");
        return path;
    }

    private string Folder(ConfigOrigin origin)
    {
        var folder = origin switch
        {
            ConfigOrigin.BuiltIn => builtInDirectory,
            ConfigOrigin.Imported => Path.Combine(dataDirectory, "imported"),
            ConfigOrigin.User => Path.Combine(dataDirectory, "user"),
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        if (Directory.Exists(folder) && File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Linked configuration directory");
        return folder;
    }

    private string Write<T>(ConfigOrigin origin, string name, T value)
    {
        var destination = Location(origin, name);
        var directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                JsonSerializer.Serialize(output, value, Options);
                output.Flush(true);
            }
            for (var copy = 2; ; copy++)
            {
                try
                {
                    File.Move(temp, destination, overwrite: origin == ConfigOrigin.User);
                    return Path.GetFileName(destination);
                }
                catch (IOException) when (origin == ConfigOrigin.Imported && File.Exists(destination))
                {
                    destination = Location(origin, $"{Path.GetFileNameWithoutExtension(name)} ({copy}).json");
                }
            }
        }
        finally { File.Delete(temp); }
    }
}
