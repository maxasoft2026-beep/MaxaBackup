using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Hashing;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Restore;

/// <summary>A point in time that can be restored.</summary>
public sealed record RestorePoint(DateTime CreatedUtc, string Description, string? ArchiveFile);

/// <summary>
/// Restores files from a copy. By default into another folder, so nothing is overwritten by mistake.
/// Every restored file is compared with the recorded SHA-256.
/// </summary>
public sealed class RestoreService
{
    private readonly AppSettings _settings;

    public RestoreService(AppSettings settings) => _settings = settings;

    /// <summary>The restore points of a target folder: "now" for a mirror, every archive for 7-Zip.</summary>
    public IReadOnlyList<RestorePoint> ListPoints(BackupTarget target, string jobFolder)
    {
        if (target.Method == BackupMethod.Mirror)
        {
            var index = MirrorEngine.LoadIndex(jobFolder);
            return new[] { new RestorePoint(index.UpdatedUtc, "Current copy", null) };
        }
        var state = ArchiveEngine.LoadState(jobFolder);
        var dir = Path.Combine(jobFolder, ArchiveEngine.ArchivesFolder);
        return state.Chains
            .SelectMany(c => c.Parts.Prepend(c.Full))
            .Select(f => (File: Path.Combine(dir, f), Manifest: ArchiveEngine.LoadManifest(Path.Combine(dir, f))))
            .Where(x => x.Manifest is not null)
            .Select(x => new RestorePoint(x.Manifest!.CreatedUtc, $"{x.Manifest.Kind} – {Path.GetFileName(x.File)}", x.File))
            .OrderByDescending(p => p.CreatedUtc)
            .ToList();
    }

    /// <param name="filter">Optional: restore only paths that start with this ("Accounting/2026/").</param>
    public TargetRunResult Restore(BackupJob job, BackupTarget target, string jobFolder, RestorePoint point,
        string outputFolder, string? filter, CancellationToken ct)
    {
        var result = new TargetRunResult
        {
            JobId = job.Id, TargetId = target.Id, JobName = job.Name, TargetName = target.Name,
            Method = target.Method, Operation = "restore", StartedUtc = DateTime.UtcNow,
        };
        try
        {
            Directory.CreateDirectory(outputFolder);
            if (target.Method == BackupMethod.Mirror) RestoreMirror(jobFolder, outputFolder, filter, result, ct);
            else RestoreArchive(target, jobFolder, point, outputFolder, filter, result, ct);
        }
        catch (OperationCanceledException)
        {
            result.Errors.Add("Cancelled.");
        }
        catch (Exception ex)
        {
            result.Errors.Add(ex.Message);
        }
        result.Finish();
        return result;
    }

    private static bool Wanted(string rel, string? filter) =>
        string.IsNullOrEmpty(filter) || rel.StartsWith(filter.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static void RestoreMirror(string jobFolder, string output, string? filter, TargetRunResult result, CancellationToken ct)
    {
        var current = Path.Combine(jobFolder, MirrorEngine.CurrentFolder);
        var index = MirrorEngine.LoadIndex(jobFolder);
        foreach (var (rel, entry) in index.Files.Where(kv => Wanted(kv.Key, filter)))
        {
            ct.ThrowIfCancellationRequested();
            var from = Path.Combine(current, IndexUtil.ToLocal(entry.PathOfCopy(rel)));
            var to = Path.Combine(output, IndexUtil.ToLocal(rel));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                var fp = FileHasher.CopyWithFingerprint(from, to, ct);
                File.SetLastWriteTimeUtc(to, entry.LastWriteUtc);
                if (fp.Sha256 != entry.Sha256) result.Errors.Add($"{rel}: the copy in the backup is damaged");
                else { result.FilesCopied++; result.BytesCopied += fp.Length; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Errors.Add($"{rel}: {ex.Message}");
            }
        }
    }

    private void RestoreArchive(BackupTarget target, string jobFolder, RestorePoint point, string output,
        string? filter, TargetRunResult result, CancellationToken ct)
    {
        if (point.ArchiveFile is null) throw new ArgumentException("An archive restore point is required.");
        var dir = Path.Combine(jobFolder, ArchiveEngine.ArchivesFolder);
        var state = ArchiveEngine.LoadState(jobFolder);
        var name = Path.GetFileName(point.ArchiveFile);
        var chain = state.Chains.FirstOrDefault(c => c.Full == name || c.Parts.Contains(name))
            ?? throw new InvalidOperationException($"{name} is not in the list of archives.");

        // Which archives make up this point in time.
        var sequence = new List<string> { chain.Full };
        if (name != chain.Full)
        {
            var target_ = ArchiveEngine.LoadManifest(point.ArchiveFile)!;
            if (target_.Kind == ArchiveKind.Differential) sequence.Add(name);
            else sequence.AddRange(chain.Parts.Take(chain.Parts.IndexOf(name) + 1));
        }

        // Work out the final content: the newest archive that holds each file, minus deleted files.
        var latest = new Dictionary<string, (string Archive, ArchiveManifest Manifest)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in sequence)
        {
            var path = Path.Combine(dir, file);
            var manifest = ArchiveEngine.LoadManifest(path) ?? throw new InvalidOperationException($"{file}: manifest missing");
            foreach (var rel in manifest.Deleted) latest.Remove(rel);
            foreach (var rel in manifest.Files.Keys) latest[rel] = (path, manifest);
        }

        var tool = SevenZip.Locate(_settings.SevenZipPath);
        var password = SecretProtector.Unprotect(target.ArchivePasswordProtected);
        // Unpacked next to the result (0.8.0): needs no room on the disk of Windows, and the restored files get the
        // rights of the chosen folder, not those of the temporary folder of the service.
        var temp = Path.Combine(output, ".maxabackup-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var group in latest.Where(kv => Wanted(kv.Key, filter)).GroupBy(kv => kv.Value.Archive))
            {
                ct.ThrowIfCancellationRequested();
                var manifest = group.First().Value.Manifest;
                var entries = group.Select(kv => IndexUtil.ToLocal(manifest.ArchivePaths[kv.Key])).ToList();
                var partDir = Path.Combine(temp, Path.GetFileNameWithoutExtension(group.Key));
                foreach (var chunk in entries.Chunk(200))
                {
                    var r = tool.Extract(group.Key, partDir, password, chunk, ct);
                    if (r.ExitCode != 0) result.Errors.Add($"{Path.GetFileName(group.Key)}: 7-Zip code {r.ExitCode}");
                }
                foreach (var (rel, value) in group)
                {
                    var from = Path.Combine(partDir, IndexUtil.ToLocal(manifest.ArchivePaths[rel]));
                    var to = Path.Combine(output, IndexUtil.ToLocal(rel));
                    if (!File.Exists(from)) { result.Errors.Add($"{rel}: not extracted"); continue; }
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                        File.Move(from, to, overwrite: true);
                        var entry = value.Manifest.Files[rel];
                        File.SetLastWriteTimeUtc(to, entry.LastWriteUtc);
                        if (!entry.Matches(FileHasher.Compute(to, ct))) result.Errors.Add($"{rel}: restored file does not match");
                        else { result.FilesCopied++; result.BytesCopied += entry.Length; }
                    }
                    // One file that cannot be written does not stop the others.
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.Errors.Add($"{rel}: {ex.Message}"); }
                }
            }
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.Warnings.Add($"{temp}: {ex.Message}"); }
        }
    }
}
