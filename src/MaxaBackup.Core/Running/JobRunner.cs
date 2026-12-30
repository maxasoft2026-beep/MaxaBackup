using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Running;

/// <summary>What to do with a target.</summary>
public enum TargetOperation { Backup, Verify, RestoreTest }

/// <summary>Runs one target of a task (or all of them): opens the place, scans, copies, checks.</summary>
public sealed class JobRunner
{
    private readonly AppSettings _settings;
    private readonly IDestinationResolver _destinations;
    private readonly Action<string> _log;
    private readonly RunProgress _progress;
    private readonly Func<IEnumerable<string>, Snapshot?> _snapshots;

    public JobRunner(AppSettings settings, IDestinationResolver? destinations = null, Action<string>? log = null, RunProgress? progress = null,
        Func<IEnumerable<string>, Snapshot?>? snapshots = null)
    {
        // Only the service makes snapshots: they need its rights.
        _snapshots = snapshots ?? (_ => null);
        _settings = settings;
        _destinations = destinations ?? new DestinationResolver();
        _log = log ?? (_ => { });
        _progress = progress ?? new RunProgress();
    }

    public static IBackupEngine EngineFor(BackupMethod method) =>
        method == BackupMethod.Mirror ? new MirrorEngine() : new ArchiveEngine();

    /// <summary>The folder of a task inside an opened destination.</summary>
    public static string JobFolder(string destinationRoot, BackupJob job) =>
        Path.Combine(destinationRoot, NameUtil.SafeFileName(job.Name));

    public IReadOnlyList<TargetRunResult> RunJob(BackupJob job, CancellationToken ct = default) =>
        job.Targets.Where(t => t.Enabled).Select(t => RunTarget(job, t, TargetOperation.Backup, ct)).ToList();

    public TargetRunResult RunTarget(BackupJob job, BackupTarget target, TargetOperation operation = TargetOperation.Backup, CancellationToken ct = default) =>
        RunTarget(job, target, operation, null, ct);

    /// <param name="triggeredBy">Who started it, for the statistics: "schedule", "started by hand from LAPTOP".</param>
    public TargetRunResult RunTarget(BackupJob job, BackupTarget target, TargetOperation operation, string? triggeredBy, CancellationToken ct = default)
    {
        var stats = new RunStats { TriggeredBy = triggeredBy };
        using var monitor = new RunMonitor();
        string? destinationRoot = null;
        var result = new TargetRunResult
        {
            JobId = job.Id,
            TargetId = target.Id,
            JobName = job.Name,
            TargetName = string.IsNullOrEmpty(target.Name) ? $"{target.Method} → {target.Path}" : target.Name,
            Method = target.Method,
            Operation = operation.ToString().ToLowerInvariant(),
            StartedUtc = DateTime.UtcNow,
        };
        _log($"Start {result.Operation}: {job.Name} / {result.TargetName}");
        _progress.Start(operation.ToString(), job.Name, result.TargetName, job.Id, target.Id);
        using var onThisThread = _progress.Enter(ct);

        try
        {
            using var destination = _destinations.Open(target);
            destinationRoot = destination.Root;
            stats.DestinationBefore = DiskSpaceReader.For(destination.Root);
            using var snapshot = operation == TargetOperation.Backup && target.UseSnapshot ? _snapshots(job.Sources) : null;
            foreach (var failed in snapshot?.Failed ?? new List<string>()) result.Messages.Add($"No snapshot, open files may be skipped: {failed}");
            var context = new EngineContext
            {
                Job = job,
                Target = target,
                JobFolder = JobFolder(destination.Root, job),
                Settings = _settings,
                Log = _log,
                MapSource = snapshot is null ? p => p : snapshot.Map,
                Progress = _progress,
                LimitedNames = destination.LimitedNames,
            };
            Directory.CreateDirectory(context.JobFolder);
            var engine = EngineFor(target.Method);

            switch (operation)
            {
                case TargetOperation.Backup:
                    WarnIfSameDisk(job, destination.Root, result);
                    _progress.Phase(ProgressPhase.Scanning);
                    var scan = FileScanner.Scan(job.Sources, new ExclusionMatcher(job.Exclusions), ct, _progress, snapshot is null ? null : snapshot.Map);
                    result.Warnings.AddRange(scan.Warnings);
                    result.Errors.AddRange(scan.Errors);
                    stats.FromScan(scan);
                    if (scan.Roots.Count == 0) result.Errors.Add("The task has no source folders.");
                    else engine.Run(context, scan, result, ct);
                    if (result.ArchiveFile is { } archive && File.Exists(archive)) stats.ArchiveBytes = new FileInfo(archive).Length;
                    // The free space after the run is read while the destination is still open (NAS).
                    stats.DestinationAfter = DiskSpaceReader.For(destination.Root);
                    break;
                case TargetOperation.Verify:
                    engine.Verify(context, result, ct);
                    break;
                case TargetOperation.RestoreTest:
                    engine.RestoreTest(context, 5, result, ct);
                    break;
            }
        }
        catch (DestinationUnavailableException ex)
        {
            result.Status = RunStatus.Skipped;
            result.Messages.Add(ex.Message);
        }
        catch (OperationCanceledException)
        {
            result.Errors.Add("Cancelled.");
        }
        catch (Exception ex)
        {
            result.Errors.Add(ex.Message);
        }

        stats.Phases = _progress.PhaseTimes();
        if (_progress.PausedTotal is { TotalSeconds: >= 1 } paused) result.Messages.Add($"Paused by hand for {paused:h\\:mm\\:ss} in all.");
        monitor.Finish(stats);
        if (stats.DestinationAfter is null && destinationRoot is not null && operation == TargetOperation.Backup)
            stats.DestinationAfter = DiskSpaceReader.For(destinationRoot);
        result.Stats = stats;
        result.Finish();
        _log($"End {result.Operation}: {job.Name} / {result.TargetName}: {result.Status} " +
             $"(copied {result.FilesCopied}, unchanged {result.FilesUnchanged}, removed {result.FilesRemoved}, " +
             $"skipped {result.SkippedFiles.Count}, errors {result.Errors.Count})");
        return result;
    }

    private static void WarnIfSameDisk(BackupJob job, string destinationRoot, TargetRunResult result)
    {
        // Only meaningful with drive letters (Windows). A copy on the same disk does not survive a disk failure.
        if (!OperatingSystem.IsWindows() || destinationRoot.StartsWith(@"\\", StringComparison.Ordinal)) return;
        foreach (var source in job.Sources)
        {
            if (VolumeInfo.SameRoot(source, destinationRoot))
            {
                // A message, not a warning: the user chose this place on purpose, and a permanent
                // "warning" status (and warning e-mails on every run) would hide real problems.
                result.Messages.Add($"The copy is on the same disk as {source}: it protects against deletion and bad changes, but not against a disk failure, theft or a virus.");
                return;
            }
        }
    }
}
