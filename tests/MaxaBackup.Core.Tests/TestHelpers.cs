using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Tests;

/// <summary>A temporary folder with a source and a destination, deleted after the test.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("maxabackup-test-").FullName;
    public string Source => Path.Combine(Root, "src", "Data");
    public string Destination => Path.Combine(Root, "dest");

    public Sandbox()
    {
        Directory.CreateDirectory(Source);
        Directory.CreateDirectory(Destination);
        AppPaths.DataDirectory = Path.Combine(Root, "programdata");
    }

    public string Write(string relative, string content, DateTime? time = null)
    {
        var path = Path.Combine(Source, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        // A different time on every write, as on a real disk (the tests run faster than the clock).
        File.SetLastWriteTimeUtc(path, time ?? NextTime());
        return path;
    }

    private static DateTime _clock = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly object Gate = new();

    private static DateTime NextTime()
    {
        lock (Gate) { _clock = _clock.AddMinutes(1); return _clock; }
    }

    public BackupJob Job(BackupMethod method, int versions = 5) => new()
    {
        Name = "Test job",
        Sources = { Source },
        Targets =
        {
            new BackupTarget
            {
                Name = method.ToString(),
                Kind = DestinationKind.LocalFolder,
                Path = Destination,
                Method = method,
                VersionsToKeep = versions,
            },
        },
    };

    public string JobFolder => Path.Combine(Destination, "Test job");

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
    }
}

public static class SevenZipAvailable
{
    public static bool Yes
    {
        get
        {
            try { Engines.SevenZip.Locate(null); return true; }
            catch { return false; }
        }
    }
}
