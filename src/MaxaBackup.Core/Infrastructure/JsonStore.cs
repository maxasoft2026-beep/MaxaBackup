using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaxaBackup.Core.Infrastructure;

/// <summary>Reads and writes JSON files. A write never leaves a half-written file behind.</summary>
public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly JsonSerializerOptions CompactOptions = new(Options) { WriteIndented = false };

    public static T? Load<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, Options);
    }

    public static T LoadOrNew<T>(string path) where T : class, new() => Load<T>(path) ?? new T();

    public static void Save<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, Options);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// For the settings (0.8.0): after a power cut a file can be unreadable. Then the last good one (".bak") is used
    /// and the unreadable one is kept aside, so that the tasks are not lost. A good file becomes the new ".bak".
    /// </summary>
    public static T LoadWithBackup<T>(string path, Action<string> log) where T : class, new()
    {
        var backup = path + ".bak";
        try
        {
            var value = LoadOrNew<T>(path);
            if (File.Exists(path)) File.Copy(path, backup, overwrite: true);
            return value;
        }
        catch (JsonException ex)
        {
            log($"{path} could not be read: {ex.Message}");
            File.Copy(path, path + ".damaged", overwrite: true);
            var last = LoadOrNew<T>(backup);
            log(File.Exists(backup) ? "The last good settings are used." : "There are no earlier settings.");
            if (File.Exists(backup)) Save(path, last);
            return last;
        }
    }

    public static void AppendLine<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.AppendAllText(path, JsonSerializer.Serialize(value, CompactOptions) + Environment.NewLine);
    }
}
