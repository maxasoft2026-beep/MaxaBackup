using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Running;

/// <summary>Files with the same content: one size, all the places.</summary>
public sealed class DuplicateGroup
{
    public long Bytes { get; set; }
    /// <summary>How many files there are; <see cref="Paths"/> lists at most <see cref="Duplicates.MaxPaths"/> of them.</summary>
    public int Files { get; set; }
    public List<string> Paths { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore]
    public long Extra => Bytes * (Files - 1);
}

public sealed class DuplicateReport
{
    /// <summary>The backup the list is made from.</summary>
    public string TargetName { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }

    /// <summary>Of all groups, also of those that are not listed.</summary>
    public int GroupCount { get; set; }
    public int FileCount { get; set; }
    public long ExtraBytes { get; set; }

    /// <summary>The groups that take the most, the biggest first.</summary>
    public List<DuplicateGroup> Groups { get; set; } = new();
}

/// <summary>
/// The duplicate files of a task (0.9.0), from the fingerprints (SHA-256) of its last backup: no file is read again.
/// It only lists them. A file that was changed, moved or deleted since that backup is left out of the listed groups.
/// </summary>
public static class Duplicates
{
    public const int MaxGroups = 1000;
    public const int MaxPaths = 100;
    public const long SmallBytes = 1024 * 1024;

    /// <summary>Null when no target of the task has a backup that can be read now.</summary>
    public static DuplicateReport? Of(BackupJob job, IDestinationResolver destinations, bool small, CancellationToken ct)
    {
        // The newest backup of the task, whatever its method is. A place that cannot be reached is passed over.
        (BackupTarget Target, string Folder, DateTime Updated)? newest = null;
        var opened = new List<OpenedDestination>();
        try
        {
            foreach (var target in job.Targets.Where(t => t.Enabled))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!destinations.IsAvailable(target)) continue;
                    var place = destinations.Open(target);
                    opened.Add(place);
                    var folder = JobRunner.JobFolder(place.Root, job);
                    var list = target.Method == BackupMethod.Mirror ? MirrorEngine.IndexPath(folder) : ArchiveEngine.StatePath(folder);
                    if (File.Exists(list) && File.GetLastWriteTimeUtc(list) is var updated && (newest is null || updated > newest.Value.Updated))
                        newest = (target, folder, updated);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            if (newest is not { } n) return null;
            var files = n.Target.Method == BackupMethod.Mirror ? MirrorEngine.LoadIndex(n.Folder).Files : ArchiveEngine.LoadState(n.Folder).Last;
            var report = Find(files, FileScanner.ResolveRoots(job.Sources), small ? 1 : SmallBytes, Unchanged, ct);
            report.TargetName = n.Target.Name;
            report.UpdatedUtc = n.Updated;
            return report;
        }
        finally
        {
            foreach (var place in opened) place.Dispose();
        }
    }

    /// <param name="unchanged">Is the file still as it was in the backup?</param>
    internal static DuplicateReport Find(Dictionary<string, IndexEntry> files, IReadOnlyList<SourceRoot> roots, long minBytes,
        Func<string, IndexEntry, bool> unchanged, CancellationToken ct)
    {
        var folders = roots.ToDictionary(r => r.Name, r => r.FullPath, StringComparer.OrdinalIgnoreCase);
        string? Full(string relative)
        {
            var slash = relative.IndexOf('/');
            if (slash < 0) return folders.GetValueOrDefault(relative); // a single file
            return slash > 0 && folders.TryGetValue(relative[..slash], out var folder) ? Path.Combine(folder, IndexUtil.ToLocal(relative[(slash + 1)..])) : null;
        }

        var report = new DuplicateReport();
        // By size first: most files have a size of their own, so few fingerprints have to be compared.
        var all = files.Where(f => f.Value.Length >= minBytes && f.Value.Sha256.Length > 0)
            .GroupBy(f => f.Value.Length).Where(g => g.Skip(1).Any())
            .SelectMany(g => g.GroupBy(f => f.Value.Sha256, StringComparer.OrdinalIgnoreCase))
            // A folder that was taken out of the task may still be in its copies; the same file through two folders is one file.
            .Select(g => g.Select(f => (Path: Full(f.Key), Entry: f.Value)).Where(f => f.Path is not null).DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList())
            .Where(g => g.Count > 1)
            .OrderByDescending(g => g[0].Entry.Length * (g.Count - 1)).ThenBy(g => g[0].Path, StringComparer.OrdinalIgnoreCase);
        foreach (var group in all)
        {
            ct.ThrowIfCancellationRequested();
            var now = group;
            // Only what is shown is looked at on the disk.
            if (report.Groups.Count < MaxGroups)
            {
                now = group.Where(f => unchanged(f.Path!, f.Entry)).ToList();
                if (now.Count < 2) continue;
                report.Groups.Add(new DuplicateGroup
                {
                    Bytes = now[0].Entry.Length, Files = now.Count,
                    Paths = now.Select(f => f.Path!).Order(StringComparer.CurrentCultureIgnoreCase).Take(MaxPaths).ToList(),
                });
            }
            report.GroupCount++;
            report.FileCount += now.Count;
            report.ExtraBytes += now[0].Entry.Length * (now.Count - 1);
        }
        report.Groups = report.Groups.OrderByDescending(g => g.Extra).ToList();
        return report;
    }

    private static bool Unchanged(string path, IndexEntry entry)
    {
        try { return new FileInfo(path) is { Exists: true } f && f.Length == entry.Length && f.LastWriteTimeUtc == entry.LastWriteUtc; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
}
