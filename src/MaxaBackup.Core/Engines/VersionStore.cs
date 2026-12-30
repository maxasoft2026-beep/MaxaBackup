using System.Globalization;
using System.Text.RegularExpressions;

namespace MaxaBackup.Core.Engines;

/// <summary>
/// The _versions folder of a mirror. An old copy of "Accounting/Report.xlsx" is kept as
/// "_versions/Accounting/Report~v20261206-153000.xlsx"; a deleted file as "...~v20261206-153000~deleted.xlsx".
/// The names are readable in Explorer and the copies open without MaxaBackup.
/// </summary>
public static partial class VersionStore
{
    private const string TimeFormat = "yyyyMMdd-HHmmss";

    [GeneratedRegex(@"^(?<base>.+)~v(?<ts>\d{8}-\d{6})(?:-(?<n>\d+))?(?<del>~deleted)?(?<ext>\.[^.]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionName();

    /// <summary>A free path in versionsRoot for the old copy of relativePath.</summary>
    public static string MakeVersionPath(string versionsRoot, string relativePath, DateTime whenUtc, bool deleted)
    {
        var local = IndexUtil.ToLocal(relativePath);
        var dir = Path.GetDirectoryName(local) ?? "";
        var name = Path.GetFileName(local);
        var ext = Path.GetExtension(name);
        var stem = ext.Length > 0 ? name[..^ext.Length] : name;
        var ts = whenUtc.ToLocalTime().ToString(TimeFormat, CultureInfo.InvariantCulture);
        var folder = Path.Combine(versionsRoot, dir);

        // Several versions in the same second get a counter that only grows (-1, -2 ...), so that the
        // order stays right even after older ones were removed.
        var n = 0;
        if (Directory.Exists(folder))
        {
            foreach (var existing in Directory.EnumerateFiles(folder, $"{stem}~v{ts}*"))
            {
                var m = VersionName().Match(Path.GetFileName(existing));
                if (!m.Success || m.Groups["base"].Value != stem || m.Groups["ts"].Value != ts) continue;
                var c = m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 0;
                n = Math.Max(n, c + 1);
            }
        }
        var file = $"{stem}~v{ts}{(n > 0 ? "-" + n : "")}{(deleted ? "~deleted" : "")}{ext}";
        return Path.Combine(folder, file);
    }

    public sealed record VersionFile(string FullPath, string RelativePath, DateTime TakenLocal, int Counter, bool IsDeleted);

    /// <summary>All version files under versionsRoot, with the relative path of the original file.</summary>
    public static IEnumerable<VersionFile> Enumerate(string versionsRoot)
    {
        if (!Directory.Exists(versionsRoot)) yield break;
        foreach (var path in Directory.EnumerateFiles(versionsRoot, "*", SearchOption.AllDirectories))
        {
            var m = VersionName().Match(Path.GetFileName(path));
            if (!m.Success) continue;
            if (!DateTime.TryParseExact(m.Groups["ts"].Value, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var taken))
                continue;
            var relDir = Path.GetRelativePath(versionsRoot, Path.GetDirectoryName(path)!);
            var original = m.Groups["base"].Value + m.Groups["ext"].Value;
            var rel = relDir == "." ? original : IndexUtil.ToRelative(Path.Combine(relDir, original));
            var counter = m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 0;
            yield return new VersionFile(path, rel, taken, counter, m.Groups["del"].Success);
        }
    }

    /// <summary>
    /// Keeps the newest <paramref name="keep"/> old versions of each file. When a file was deleted and
    /// the deletion is older than <paramref name="deletedRetentionDays"/>, all its versions go.
    /// </summary>
    /// <returns>Number of version files removed.</returns>
    public static int ApplyRetention(string versionsRoot, int keep, int deletedRetentionDays, Func<string, bool> existsInCurrent, DateTime nowLocal)
    {
        keep = Math.Max(0, keep);
        var gone = new List<string>();
        var groups = Enumerate(versionsRoot).GroupBy(v => v.RelativePath, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var ordered = group.OrderByDescending(v => v.TakenLocal).ThenByDescending(v => v.Counter).ToList();
            var newest = ordered[0];
            var expiredDeletion = newest.IsDeleted
                && !existsInCurrent(group.Key)
                && (nowLocal - newest.TakenLocal).TotalDays > deletedRetentionDays;
            var toDelete = expiredDeletion ? ordered : ordered.Skip(keep);
            foreach (var v in toDelete)
            {
                try { File.Delete(v.FullPath); gone.Add(v.FullPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        RemoveEmptyParents(versionsRoot, gone);
        return gone.Count;
    }

    /// <summary>
    /// Removes the folders that became empty because these files left them, and their parents up to the root.
    /// Only those are looked at (0.6.2): walking the whole tree took half an hour on a NAS with 270 000 files,
    /// also when nothing had changed.
    /// </summary>
    public static void RemoveEmptyParents(string root, IEnumerable<string> goneFiles)
    {
        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in goneFiles)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(file));
            while (dir is not null && dir.Length > top.Length && dir.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                // Seen and not empty. A folder is asked again only after one of its own folders was removed.
                if (!seen.Add(dir)) break;
                try
                {
                    if (Directory.EnumerateFileSystemEntries(dir).Any()) break;
                    Directory.Delete(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { break; }
                dir = Path.GetDirectoryName(dir);
                if (dir is not null) seen.Remove(dir);
            }
        }
    }
}
