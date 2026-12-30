using MaxaBackup.Core.Model;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Engines;

/// <summary>What an engine needs for one run of one target.</summary>
public sealed class EngineContext
{
    public required BackupJob Job { get; init; }
    public required BackupTarget Target { get; init; }

    /// <summary>The folder of this task inside the target: &lt;target path&gt;\&lt;task name&gt;.</summary>
    public required string JobFolder { get; init; }

    public AppSettings Settings { get; init; } = new();

    /// <summary>Maps a source file to the path it is read from (a VSS snapshot path, or itself).</summary>
    public Func<string, string> MapSource { get; init; } = p => p;

    public Action<string> Log { get; init; } = _ => { };

    /// <summary>What the engine is doing now, for the window (0.2.5).</summary>
    public Running.RunProgress Progress { get; init; } = new();

    /// <summary>The place takes only 255 bytes in a name (NAS): longer names are shortened there (0.5.1).</summary>
    public bool LimitedNames { get; init; }

    /// <summary>For the tests: writes the date of a copy.</summary>
    internal Action<string, DateTime> SetTime { get; init; } = File.SetLastWriteTimeUtc;
}

public interface IBackupEngine
{
    /// <summary>Copies what changed and checks every copy.</summary>
    void Run(EngineContext context, ScanResult scan, TargetRunResult result, CancellationToken ct);

    /// <summary>Reads the existing copies again and compares them with the recorded fingerprints.</summary>
    void Verify(EngineContext context, TargetRunResult result, CancellationToken ct);

    /// <summary>Restores a few random files to a temporary folder and compares them.</summary>
    void RestoreTest(EngineContext context, int sampleSize, TargetRunResult result, CancellationToken ct);
}

/// <summary>What is recorded about each file in a copy.</summary>
public sealed class IndexEntry
{
    public long Length { get; set; }
    public DateTime LastWriteUtc { get; set; }
    public string Sha256 { get; set; } = "";
    public uint Crc32 { get; set; }

    /// <summary>Copy of the files: the shorter name on the NAS (0.5.1); null when the copy has the real name.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StoredPath { get; set; }

    /// <summary>Where the copy of the file with this real path is, relative to the folder of the copies.</summary>
    public string PathOfCopy(string relativePath) => StoredPath ?? relativePath;

    /// <summary>True when a copy has this content. A file that changed while it was archived has only a CRC (0.8.0).</summary>
    public bool Matches(Hashing.FileFingerprint copy) => Sha256.Length > 0 ? copy.Sha256 == Sha256 : copy.Crc32 == Crc32;

    public bool SameAs(ScannedFile f) => Length == f.Length && LastWriteUtc == f.LastWriteUtc;
}

public static class IndexUtil
{
    public static Dictionary<string, IndexEntry> NewMap(IDictionary<string, IndexEntry>? from = null) =>
        from is null
            ? new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, IndexEntry>(from, StringComparer.OrdinalIgnoreCase);

    /// <summary>'/'-separated relative path → path for this machine.</summary>
    public static string ToLocal(string relativePath) => relativePath.Replace('/', Path.DirectorySeparatorChar);

    /// <summary>
    /// The lists next to the copies are read by a service with full rights, and others may write in that place
    /// (a NAS). A name there may never lead out of the folder of the copies (0.8.0).
    /// </summary>
    public static void RequireInside(IEnumerable<string> names)
    {
        foreach (var name in names)
            if (string.IsNullOrEmpty(name) || name.Contains(':') || name[0] is '/' or '\\' || name.Split('/', '\\').Any(part => part is ".." or "."))
                throw new InvalidDataException($"The list of the copies is damaged or was changed: \"{name}\" is not a name inside the backup.");
    }

    public static string ToRelative(string localPath) => localPath.Replace('\\', '/');
}

public sealed class VerificationException(string message) : Exception(message);
