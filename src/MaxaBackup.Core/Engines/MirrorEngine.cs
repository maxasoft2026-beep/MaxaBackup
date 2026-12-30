using MaxaBackup.Core.Hashing;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Engines;

/// <summary>
/// "Copy of the files" method. Layout inside the task folder:
///   current\     the files as they are now (opens in Explorer)
///   _versions\   older versions and deleted files, with the date in the name
///   _maxabackup\index.json   size, date and SHA-256 of every file in current\
/// Only new and changed files are copied (size or date differ from index.json).
/// Every copy is read back and compared with the source fingerprint before it replaces the old one.
/// </summary>
public sealed class MirrorEngine : IBackupEngine
{
    public const string CurrentFolder = "current";
    public const string VersionsFolder = "_versions";
    public const string MetaFolder = "_maxabackup";

    public sealed class MirrorIndex
    {
        public int Version { get; set; } = 1;
        public DateTime UpdatedUtc { get; set; }
        public Dictionary<string, IndexEntry> Files { get; set; } = IndexUtil.NewMap();
    }

    public static string IndexPath(string jobFolder) => Path.Combine(jobFolder, MetaFolder, "index.json");

    public static MirrorIndex LoadIndex(string jobFolder)
    {
        var index = JsonStore.Load<MirrorIndex>(IndexPath(jobFolder)) ?? new MirrorIndex();
        index.Files = IndexUtil.NewMap(index.Files);
        IndexUtil.RequireInside(index.Files.Select(f => f.Key));
        IndexUtil.RequireInside(index.Files.Values.Where(e => e.StoredPath is not null).Select(e => e.StoredPath!));
        return index;
    }

    public void Run(EngineContext ctx, ScanResult scan, TargetRunResult result, CancellationToken ct)
    {
        var current = Path.Combine(ctx.JobFolder, CurrentFolder);
        var versions = Path.Combine(ctx.JobFolder, VersionsFolder);
        Directory.CreateDirectory(current);
        Directory.CreateDirectory(Path.Combine(ctx.JobFolder, MetaFolder));

        var index = LoadIndex(ctx.JobFolder);
        var now = DateTime.UtcNow;
        result.FilesScanned = scan.Files.Count;
        var progress = ctx.Progress;
        var retry = new DestinationRetry();
        int datesNotSet = 0;
        var shortened = new List<string>();

        try
        {
            var toCopy = new List<ScannedFile>();
            foreach (var file in scan.Files.Values.OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                if (index.Files.TryGetValue(file.RelativePath, out var known) && known.SameAs(file)) result.FilesUnchanged++;
                else toCopy.Add(file);
            }
            progress.Phase(Running.ProgressPhase.Copying, toCopy.Count, toCopy.Sum(f => f.Length));

            foreach (var file in toCopy)
            {
                ct.ThrowIfCancellationRequested();
                progress.Current(file.RelativePath);
                try
                {
                    index.Files.TryGetValue(file.RelativePath, out var known);
                    var stored = StoredFor(ctx, file.RelativePath, known, current);
                    var entry = CopyOne(ctx, file, stored, known is not null, current, versions, now, retry, ref datesNotSet, result, ct);
                    if (stored != file.RelativePath)
                    {
                        entry.StoredPath = stored;
                        if (known is null) shortened.Add($"{file.RelativePath} → {stored}");
                    }
                    index.Files[file.RelativePath] = entry;
                    result.FilesCopied++;
                    result.BytesCopied += entry.Length;
                }
                catch (VerificationException ex)
                {
                    result.Errors.Add($"{file.RelativePath}: {ex.Message}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.SkippedFiles.Add($"{file.RelativePath}: {ex.Message}");
                }
                progress.Done(file.Length);
            }

            progress.Phase(Running.ProgressPhase.Cleaning);
            // Files that are gone from the source: moved to _versions, not deleted.
            var gone = new List<string>();
            foreach (var rel in index.Files.Keys.Where(k => !scan.Files.ContainsKey(k)).ToList())
            {
                ct.ThrowIfCancellationRequested();
                if (!scan.CanTreatAsDeleted(rel)) continue;
                var stored = index.Files[rel].PathOfCopy(rel);
                var path = Path.Combine(current, IndexUtil.ToLocal(stored));
                try
                {
                    if (File.Exists(path))
                    {
                        var target = VersionStore.MakeVersionPath(versions, ForVersion(ctx, stored), now, deleted: true);
                        retry.Do(() => Directory.CreateDirectory(Path.GetDirectoryName(target)!), ct);
                        retry.Do(() => File.Move(path, target), ct);
                    }
                    index.Files.Remove(rel);
                    gone.Add(path);
                    result.FilesRemoved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.Warnings.Add($"Could not move deleted file {rel} to {VersionsFolder}: {ex.Message}");
                }
            }
            VersionStore.RemoveEmptyParents(current, gone);
        }
        finally
        {
            // Saved even after a cancel or an error, so the next run does not copy again what is done.
            index.UpdatedUtc = DateTime.UtcNow;
            // Without it the next run would copy everything again, so it is tried for longer, also after a cancel.
            new DestinationRetry().Do(() => JsonStore.Save(IndexPath(ctx.JobFolder), index), CancellationToken.None);
        }
        if (datesNotSet > 0) result.Messages.Add($"The place did not accept the date of {datesNotSet} file(s); the files themselves are copied and checked.");
        if (shortened.Count > 0)
        {
            result.Messages.Add($"Names too long for this place, shortened there: {shortened.Count}. A restore gives the full names back.");
            result.Messages.AddRange(shortened.Take(20));
        }

        // The versions are named after the copies.
        var copies = new HashSet<string>(index.Files.Select(f => ForVersion(ctx, f.Value.PathOfCopy(f.Key))), StringComparer.OrdinalIgnoreCase);
        var removedVersions = VersionStore.ApplyRetention(
            versions, ctx.Target.VersionsToKeep, ctx.Target.DeletedRetentionDays,
            copies.Contains, DateTime.Now);
        if (removedVersions > 0) result.Messages.Add($"Old versions removed: {removedVersions}");
    }

    /// <summary>The name of the copy: the one it already has, otherwise the real one or, where it does not fit, a shorter one.</summary>
    private static string StoredFor(EngineContext ctx, string rel, IndexEntry? known, string current)
    {
        if (known is not null) return known.PathOfCopy(rel);
        if (!ctx.LimitedNames) return rel;
        var stored = StoredNames.Shorten(rel);
        // Copied under its real name by an older version but not in the index: it stays the same file.
        return stored != rel && File.Exists(Path.Combine(current, IndexUtil.ToLocal(rel))) ? rel : stored;
    }

    private static string ForVersion(EngineContext ctx, string stored) => ctx.LimitedNames ? StoredNames.Shorten(stored) : stored;

    private static bool CanRead(string source)
    {
        try { using var _ = FileHasher.OpenShared(source); return true; }
        catch (Exception) { return false; }
    }

    private static IndexEntry CopyOne(EngineContext ctx, ScannedFile file, string stored, bool indexed, string current, string versions,
        DateTime nowUtc, DestinationRetry retry, ref int datesNotSet, TargetRunResult result, CancellationToken ct)
    {
        var destination = Path.Combine(current, IndexUtil.ToLocal(stored));
        retry.Do(() => Directory.CreateDirectory(Path.GetDirectoryName(destination)!), ct);
        var temp = destination + ".mbpart";
        var source = ctx.MapSource(file.FullPath);

        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var before = new FileInfo(source);
                var beforeLength = before.Length;
                var beforeTime = before.LastWriteTimeUtc;

                // A source that cannot be read now (locked) is not worth waiting for.
                var copied = retry.Do(() => FileHasher.CopyWithFingerprint(source, temp, ct, ctx.Progress.FileBytes), ct, () => CanRead(source));
                var check = retry.Do(() => FileHasher.Compute(temp, ct), ct);

                var after = new FileInfo(source);
                var changedDuringCopy = after.Length != beforeLength || after.LastWriteTimeUtc != beforeTime;

                if (check.Sha256 != copied.Sha256 || check.Length != copied.Length)
                {
                    if (attempt < 2) continue;
                    throw new VerificationException("the copy does not match the source after two attempts");
                }
                if (changedDuringCopy && attempt < 2) continue;
                if (changedDuringCopy)
                    result.Warnings.Add($"{file.RelativePath}: the file changed while it was being copied; it will be copied again next time");

                // A copy that is there but not in the index (an interrupted run) and is the same needs no old version.
                var already = !indexed && File.Exists(destination) && new FileInfo(destination).Length == copied.Length
                              && retry.Do(() => FileHasher.Compute(destination, ct), ct).Sha256 == copied.Sha256;
                if (!already)
                {
                    if (File.Exists(destination))
                    {
                        var old = VersionStore.MakeVersionPath(versions, ForVersion(ctx, stored), nowUtc, deleted: false);
                        retry.Do(() => Directory.CreateDirectory(Path.GetDirectoryName(old)!), ct);
                        retry.Do(() => File.Move(destination, old), ct);
                    }
                    retry.Do(() => File.Move(temp, destination), ct);
                }
                // The file is copied and checked: a refused date does not make it a skipped file (0.5.1).
                // The index keeps the real date, and a restore puts it back.
                try { retry.Do(() => ctx.SetTime(destination, beforeTime), ct); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { datesNotSet++; }

                return new IndexEntry
                {
                    Length = copied.Length,
                    // The time from before the copy: if the file changed meanwhile, the next run copies it again.
                    LastWriteUtc = beforeTime,
                    Sha256 = copied.Sha256,
                    Crc32 = copied.Crc32,
                };
            }
        }
        finally
        {
            // Best effort: a rest is overwritten by the next run.
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Verify(EngineContext ctx, TargetRunResult result, CancellationToken ct)
    {
        var current = Path.Combine(ctx.JobFolder, CurrentFolder);
        var index = LoadIndex(ctx.JobFolder);
        result.FilesScanned = index.Files.Count;
        var progress = ctx.Progress;
        progress.Phase(Running.ProgressPhase.Verifying, index.Files.Count, index.Files.Values.Sum(e => e.Length));
        foreach (var (rel, entry) in index.Files)
        {
            ct.ThrowIfCancellationRequested();
            progress.Current(rel);
            var path = Path.Combine(current, IndexUtil.ToLocal(entry.PathOfCopy(rel)));
            if (!File.Exists(path))
            {
                result.Errors.Add($"{rel}: missing in the copy");
                progress.Done(entry.Length);
                continue;
            }
            try
            {
                var fp = FileHasher.Compute(path, ct, progress.FileBytes);
                if (fp.Sha256 != entry.Sha256) result.Errors.Add($"{rel}: the copy is damaged (fingerprint differs)");
                else result.FilesUnchanged++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Errors.Add($"{rel}: cannot read the copy: {ex.Message}");
            }
            progress.Done(entry.Length);
        }
    }

    public void RestoreTest(EngineContext ctx, int sampleSize, TargetRunResult result, CancellationToken ct)
    {
        var current = Path.Combine(ctx.JobFolder, CurrentFolder);
        var index = LoadIndex(ctx.JobFolder);
        var sample = index.Files.OrderBy(_ => Random.Shared.Next()).Take(sampleSize).ToList();
        ctx.Progress.Phase(Running.ProgressPhase.RestoreTest, sample.Count);
        var temp = Directory.CreateTempSubdirectory("MaxaBackup-restoretest-").FullName;
        try
        {
            foreach (var (rel, entry) in sample)
            {
                ct.ThrowIfCancellationRequested();
                ctx.Progress.Current(rel);
                ctx.Progress.Done(0);
                var from = Path.Combine(current, IndexUtil.ToLocal(entry.PathOfCopy(rel)));
                var to = Path.Combine(temp, IndexUtil.ToLocal(rel));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                try
                {
                    File.Copy(from, to);
                    if (FileHasher.Compute(to, ct).Sha256 != entry.Sha256)
                        result.Errors.Add($"{rel}: restored file does not match");
                    else result.FilesCopied++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.Errors.Add($"{rel}: could not restore: {ex.Message}");
                }
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
