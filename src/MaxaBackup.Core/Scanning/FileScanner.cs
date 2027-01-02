namespace MaxaBackup.Core.Scanning;

/// <summary>A file found in a backed-up folder.</summary>
/// <param name="RelativePath">"&lt;source name&gt;/sub/file.ext" with '/' separators; the same in every target.</param>
public sealed record ScannedFile(string RelativePath, string FullPath, long Length, DateTime LastWriteUtc);

/// <summary>A backed-up folder, or a single file (0.9.0), and the name it gets inside the copies.</summary>
public sealed record SourceRoot(string FullPath, string Name, bool IsFile = false);

public sealed class ScanResult
{
    public Dictionary<string, ScannedFile> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SourceRoot> Roots { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Errors { get; } = new();

    /// <summary>Folders (relative paths) that could not be read. Their files must not be treated as deleted.</summary>
    public List<string> UnreadableDirectories { get; } = new();

    /// <summary>Source names whose folder was missing. Their files must not be treated as deleted.</summary>
    public HashSet<string> MissingRoots { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when a file that is in an older copy but not in this scan was really deleted
    /// (and not just unreachable because its folder could not be read).</summary>
    public bool CanTreatAsDeleted(string relativePath)
    {
        var slash = relativePath.IndexOf('/');
        var root = slash < 0 ? relativePath : relativePath[..slash];
        if (MissingRoots.Contains(root)) return false;
        if (!Roots.Any(r => string.Equals(r.Name, root, StringComparison.OrdinalIgnoreCase))) return false;
        foreach (var dir in UnreadableDirectories)
            if (relativePath.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}

public static class FileScanner
{
    /// <summary>
    /// Each source folder becomes a top-level folder in the copy, named after the folder
    /// ("D:\Data\Accounting" → "Accounting/..."). Two sources with the same name get "_2", "_3".
    /// A single file (0.9.0) lies next to these folders: "D:\Data\mail.pst" → "mail.pst", the second one "mail_2.pst".
    /// </summary>
    public static IReadOnlyList<SourceRoot> ResolveRoots(IEnumerable<string> sources)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<SourceRoot>();
        foreach (var raw in sources)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var full = Path.GetFullPath(raw.Trim());
            var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(name))
                name = new string(trimmed.Where(char.IsLetterOrDigit).ToArray()); // "D:\" → "D"
            if (string.IsNullOrEmpty(name)) name = "Root";
            var unique = name;
            var isFile = File.Exists(trimmed);
            for (var i = 2; !used.Add(unique); i++)
                unique = isFile ? $"{Path.GetFileNameWithoutExtension(name)}_{i}{Path.GetExtension(name)}" : $"{name}_{i}";
            roots.Add(new SourceRoot(isFile ? trimmed : full, unique, isFile));
        }
        return roots;
    }

    public static ScanResult Scan(IEnumerable<string> sources, ExclusionMatcher exclusions, CancellationToken ct = default,
        Running.RunProgress? progress = null, Func<string, string>? map = null)
    {
        long bytes = 0;
        var result = new ScanResult();
        foreach (var root in ResolveRoots(sources))
        {
            result.Roots.Add(root);
            // With a snapshot (0.8.0) the sizes and dates must be from it too, or a change made meanwhile would be missed next time.
            var folder = map?.Invoke(root.FullPath) ?? root.FullPath;
            if (root.IsFile)
            {
                // Chosen by itself, so the rules for what is left out do not apply to it.
                try
                {
                    var file = new FileInfo(folder);
                    result.Files[root.Name] = new ScannedFile(root.Name, root.FullPath, file.Length, file.LastWriteTimeUtc);
                    bytes += file.Length;
                    progress?.Found(result.Files.Count, bytes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.Errors.Add($"Cannot read {root.FullPath}: {ex.Message}");
                    result.MissingRoots.Add(root.Name);
                }
                continue;
            }
            if (!Directory.Exists(folder))
            {
                result.Errors.Add($"Source folder not found: {root.FullPath}");
                result.MissingRoots.Add(root.Name);
                continue;
            }
            Walk(new DirectoryInfo(folder), root.FullPath, root.Name, exclusions, result, ct, progress, ref bytes);
        }
        return result;
    }

    /// <param name="realDir">The folder as the user knows it; <paramref name="dir"/> may be in a snapshot.</param>
    private static void Walk(DirectoryInfo dir, string realDir, string relDir, ExclusionMatcher exclusions, ScanResult result, CancellationToken ct,
        Running.RunProgress? progress, ref long bytes)
    {
        // Explicit stack instead of recursion: deep folder trees must not overflow the stack.
        var stack = new Stack<(DirectoryInfo Dir, string Real, string Rel)>();
        stack.Push((dir, realDir, relDir));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (current, real, rel) = stack.Pop();
            progress?.Current(real);
            FileSystemInfo[] entries;
            try
            {
                entries = current.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                result.Warnings.Add($"Cannot read folder {real}: {ex.Message}");
                result.UnreadableDirectories.Add(rel);
                continue;
            }

            foreach (var entry in entries)
            {
                // Junctions and symbolic links are not followed: they can point outside or loop back.
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var childRel = rel + "/" + entry.Name;
                if (entry is DirectoryInfo sub)
                {
                    // The path rule is checked without the source name: "Projects/*/bin/" means inside the source.
                    if (exclusions.IsExcludedDirectory(StripRoot(childRel), Path.Combine(real, sub.Name))) continue;
                    stack.Push((sub, Path.Combine(real, sub.Name), childRel));
                }
                else if (entry is FileInfo file)
                {
                    long length;
                    DateTime mtime;
                    try
                    {
                        length = file.Length;
                        mtime = file.LastWriteTimeUtc;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        result.Warnings.Add($"Cannot read file info {Path.Combine(real, file.Name)}: {ex.Message}");
                        continue;
                    }
                    if (exclusions.IsExcludedFile(StripRoot(childRel), length, Path.Combine(real, file.Name))) continue;
                    result.Files[childRel] = new ScannedFile(childRel, Path.Combine(real, file.Name), length, mtime);
                    bytes += length;
                }
            }
            progress?.Found(result.Files.Count, bytes);
        }
    }

    private static string StripRoot(string rel)
    {
        var i = rel.IndexOf('/');
        return i < 0 ? rel : rel[(i + 1)..];
    }
}
