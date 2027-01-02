using System.Reflection;
using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Remote;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Running;
using MaxaBackup.Core.Update;

namespace MaxaBackup.Service;

/// <summary>Who sent a request: the window on this computer, or a paired computer (by name).</summary>
public sealed record Caller(bool IsRemote, string Name)
{
    public static readonly Caller Local = new(false, "");
    public string Suffix => IsRemote ? $" from {Name}" : "";
}

/// <summary>
/// One place that answers the window, for the local pipe and for remote management alike.
/// Everything that touches files runs here, in the service, so a remote window sees the managed computer.
/// </summary>
public sealed class CommandHandler
{
    private readonly WorkQueue _queue;
    private readonly RemoteHost _remote;
    private readonly LoadMeter _load = new();
    private readonly SemaphoreSlim _duplicates = new(1, 1);
    private readonly UpdateService _updates;
    private readonly HealthService _health;
    private readonly DiskWatch _disks;
    private readonly ILogger<CommandHandler> _logger;
    private static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

    public CommandHandler(WorkQueue queue, RemoteHost remote, UpdateService updates, HealthService health, DiskWatch disks, ILogger<CommandHandler> logger)
    {
        _disks = disks;
        _health = health;
        _updates = updates;
        _queue = queue;
        _remote = remote;
        _logger = logger;
    }

    public async Task<ControlResponse> HandleAsync(ControlRequest request, Caller caller, CancellationToken ct)
    {
        ControlResponse response;
        try
        {
            response = await HandleCoreAsync(request, caller, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Request {Command}{From} failed", request.Command, caller.Suffix);
            response = new ControlResponse { Message = ex.Message };
        }
        response.Version = Version;
        response.MachineName = Environment.MachineName;
        return response;
    }

    private async Task<ControlResponse> HandleCoreAsync(ControlRequest request, Caller caller, CancellationToken ct)
    {
        var command = request.Command.ToLowerInvariant();
        if (caller.IsRemote && command.StartsWith("remote-", StringComparison.Ordinal))
            return new ControlResponse { Message = "Remote management can be changed only on the computer itself." };

        switch (command)
        {
            case "update-check":
                return new ControlResponse { Ok = true, Message = await _updates.CheckNowAsync(ct) };

            case "health-check":
                await Task.Run(_health.Check, ct);
                goto case "health";

            case "health-known":
                if (request.FindingKey is null || !_health.MarkKnown(request.FindingKey)) return new ControlResponse { Message = "This is no longer in the list." };
                goto case "health";

            case "health":
                return new ControlResponse { Ok = true, Health = _health.Report, MailError = _health.MailError };

            case "mail-test":
            {
                // The settings as they are in the window, before they are saved; the saved password when no new one was typed.
                if (request.Settings?.Email is not { } mail) return new ControlResponse { Message = "No settings sent." };
                mail.PasswordProtected = BackupWorker.Current.Email.PasswordProtected;
                // A saved password goes only to the server it was saved for.
                if (string.IsNullOrEmpty(mail.PasswordNew) && !string.IsNullOrWhiteSpace(mail.UserName) &&
                    !string.Equals(mail.SmtpHost.Trim(), BackupWorker.Current.Email.SmtpHost.Trim(), StringComparison.OrdinalIgnoreCase))
                    return new ControlResponse { Message = "MailPasswordAgain" };
                if (MaxaBackup.Core.Notify.Mailer.Missing(mail) is { } missing) return new ControlResponse { Message = missing };
                try { await Task.Run(() => MaxaBackup.Core.Notify.Mailer.Send(mail, MaxaBackup.Core.Notify.Mailer.Test(BackupWorker.Current.Language, Environment.MachineName)), ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { return new ControlResponse { Message = MaxaBackup.Core.Notify.Mailer.Reason(ex) }; }
                return new ControlResponse { Ok = true };
            }

            case "ping":
            case "status":
                if (request.InUse) _updates.WindowUsed();
                return new ControlResponse { Ok = true, Running = _queue.Describe().ToList(), Progress = _queue.Progress?.Snapshot(), Load = command == "status" ? _load.Read() : null,
                    HealthLevel = _health.Report?.Level, HealthUtc = _health.Report?.CheckedUtc };

            case "pause":
            case "resume":
            {
                // Only the run the window shows: a task that ended meanwhile must not pause the next one.
                var progress = _queue.Progress;
                if (progress is null || request.JobId is null || progress.Snapshot().JobId != request.JobId)
                    return new ControlResponse { Message = "This task is not running now." };
                var changed = command == "pause" ? progress.Pause() : progress.Resume();
                if (changed) _logger.LogInformation("Run {Command}d by hand{From}", command, caller.Suffix);
                return new ControlResponse { Ok = true, Progress = progress.Snapshot() };
            }

            case "get-settings":
                return new ControlResponse { Ok = true, Settings = BackupWorker.Current };

            case "save-settings":
            {
                if (request.Settings is null) return new ControlResponse { Message = "No settings sent." };
                SecretProtector.ProtectNewSecrets(request.Settings);
                JsonStore.Save(AppPaths.SettingsFile, request.Settings);
                BackupWorker.Current = request.Settings;
                if (caller.IsRemote) _logger.LogInformation("Settings saved{From}", caller.Suffix);
                return new ControlResponse { Ok = true, Message = "Settings saved." };
            }

            case "run":
            case "verify":
            case "restoretest":
            {
                var op = command switch
                {
                    "verify" => TargetOperation.Verify,
                    "restoretest" => TargetOperation.RestoreTest,
                    _ => TargetOperation.Backup,
                };
                var job = BackupWorker.Current.Jobs.FirstOrDefault(j => j.Id == request.JobId);
                if (job is null) return new ControlResponse { Message = "Task not found (save the settings first)." };
                var targets = job.Targets.Where(t => t.Enabled && (request.TargetId is null || t.Id == request.TargetId)).ToList();
                var added = targets.Count(t => _queue.Enqueue(new WorkItem(job.Id, t.Id, op, "started by hand" + caller.Suffix)));
                return new ControlResponse { Ok = true, Message = $"Queued: {added}", Running = _queue.Describe().ToList() };
            }

            case "get-history":
                return new ControlResponse { Ok = true, History = HistoryStore.ReadLast(request.Count is > 0 and <= 2000 ? request.Count : 300).ToList() };

            case "list-points":
            {
                var (job, target, error) = Find(request);
                if (error is not null) return error;
                return new ControlResponse { Ok = true, Points = ListPoints(job!, target!) };
            }

            case "restore":
            {
                var (job, target, error) = Find(request);
                if (error is not null) return error;
                if (string.IsNullOrWhiteSpace(request.OutputFolder) || !Path.IsPathFullyQualified(request.OutputFolder))
                    return new ControlResponse { Message = "Choose the folder to restore into." };
                // Only a point this service lists itself: a request cannot name an arbitrary archive file.
                var points = ListPoints(job!, target!);
                var point = points.FirstOrDefault(p => request.Point is not null &&
                                                       string.Equals(p.ArchiveFile, request.Point.ArchiveFile, StringComparison.OrdinalIgnoreCase) &&
                                                       Math.Abs((p.CreatedUtc - request.Point.CreatedUtc).TotalSeconds) < 2);
                if (point is null) return new ControlResponse { Message = "This restore point no longer exists. Refresh the list." };
                var output = request.OutputFolder;
                var filter = string.IsNullOrWhiteSpace(request.Filter) ? null : request.Filter.Trim();
                using var restoring = _queue.Restoring();
                var result = await Task.Run(() =>
                {
                    using var dest = new DestinationResolver().Open(target!);
                    return new RestoreService(BackupWorker.Current).Restore(job!, target!, JobRunner.JobFolder(dest.Root, job!), point, output, filter, ct);
                }, ct);
                result.Messages.Insert(0, $"Restore of {point.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm} into {output}" + caller.Suffix);
                HistoryStore.Append(result);
                MemoryRelease.AfterRun();
                return new ControlResponse { Ok = true, Result = result };
            }

            case "list-dir":
                return ListDir(request.Path);

            case "make-dir":
            {
                var created = FolderOps.CreateChild(request.Path?.Trim(), request.Name);
                _logger.LogInformation("Folder created: {Folder}{From}", created, caller.Suffix);
                return new ControlResponse { Ok = true, Path = created };
            }

            case "volume-serial":
            {
                var root = string.IsNullOrWhiteSpace(request.Path) ? null : Path.GetPathRoot(request.Path.Trim());
                if (string.IsNullOrEmpty(root)) return new ControlResponse { Message = "No folder." };
                return new ControlResponse { Ok = true, VolumeSerial = VolumeInfo.GetSerial(root) };
            }

            case "disk-info":
            {
                // Size and free space of the disk of a folder (0.4.0), for the target window.
                // With a saved target (0.5.0) an external disk is found by its serial, not by its old letter.
                var saved = BackupWorker.Current.Jobs.FirstOrDefault(j => j.Id == request.JobId)?.Targets.FirstOrDefault(t => t.Id == request.TargetId);
                var disk = DiskSpaceReader.For(saved is null ? request.Path : new DestinationResolver().DiskPath(saved));
                return disk is null
                    ? new ControlResponse { Message = "The disk of this folder is not reachable." }
                    : new ControlResponse { Ok = true, Disks = new List<DiskSpace> { disk } };
            }

            case "disks":
                return new ControlResponse { Ok = true, KnownDisks = await Task.Run(_disks.Read, ct) };

            case "disk-forget":
            {
                var forgotten = await Task.Run(() => _disks.Forget(request.DiskKey ?? ""), ct);
                if (forgotten) _logger.LogInformation("Disk deleted from the list: {Disk}{From}", request.DiskKey, caller.Suffix);
                return new ControlResponse { Ok = forgotten, Message = forgotten ? "" : "The disk is connected or no longer in the list.", KnownDisks = await Task.Run(_disks.Read, ct) };
            }

            case "measure":
            {
                // Files and size of the folders of a task that is being made (0.4.0); at most 45 seconds.
                if (request.Job is null || request.Job.Sources.Count == 0) return new ControlResponse { Message = "No folders." };
                var (stats, incomplete) = SourceMeasure.Run(request.Job, TimeSpan.FromSeconds(45));
                return new ControlResponse { Ok = true, Measure = stats, MeasureIncomplete = incomplete };
            }

            case "duplicates":
            {
                var job = BackupWorker.Current.Jobs.FirstOrDefault(j => j.Id == request.JobId);
                if (job is null) return new ControlResponse { Message = "Task not found (save the settings first)." };
                // The list of a big task takes a lot of memory: one at a time, and it goes back to Windows after that.
                await _duplicates.WaitAsync(ct);
                try { return new ControlResponse { Ok = true, Duplicates = await Task.Run(() => Duplicates.Of(job, new DestinationResolver(), request.Small, ct), ct) }; }
                finally
                {
                    _duplicates.Release();
                    _ = Task.Run(MemoryRelease.AfterRun, CancellationToken.None);
                }
            }

            case "update":
                return StartUpdate(request, caller);

            case "remote-get":
                return new ControlResponse { Ok = true, Remote = _remote.GetInfo() };

            case "remote-set":
            {
                var current = _remote.Snapshot();
                _remote.Set(request.RemoteEnabled ?? current.Enabled, request.RemotePort ?? current.Port);
                _logger.LogInformation("Remote management {State} on port {Port}", request.RemoteEnabled ?? current.Enabled ? "on" : "off", request.RemotePort ?? current.Port);
                return new ControlResponse { Ok = true, Remote = _remote.GetInfo() };
            }

            case "remote-pair-start":
                _remote.StartPairing();
                return new ControlResponse { Ok = true, Remote = _remote.GetInfo() };

            case "remote-pair-stop":
                _remote.StopPairing();
                return new ControlResponse { Ok = true, Remote = _remote.GetInfo() };

            case "remote-remove-client":
                if (string.IsNullOrEmpty(request.ClientThumbprint)) return new ControlResponse { Message = "No computer chosen." };
                _remote.RemoveClient(request.ClientThumbprint);
                return new ControlResponse { Ok = true, Remote = _remote.GetInfo() };

            default:
                return new ControlResponse { Message = "Unknown command." };
        }
    }

    /// <summary>
    /// Update sent by a window (usually from another computer): runs the installer only if it is signed with a
    /// Maxa Soft update key and newer than this service. The installer stops this service, replaces the files
    /// and starts it again, so the answer goes back first and the installer starts two seconds later.
    /// </summary>
    private ControlResponse StartUpdate(ControlRequest request, Caller caller)
    {
        var current = UpdatePackage.ParseVersion(Version) ?? new Version(0, 0, 0);
        var error = UpdatePackage.Check(request.UpdateFile, request.UpdateSignature, current, UpdatePackage.TrustedKeys, out var newVersion);
        if (error is not null)
        {
            _logger.LogWarning("Update refused{From}: {Error}", caller.Suffix, error);
            return new ControlResponse { Message = error };
        }
        if (_queue.Busy)
            return new ControlResponse { Message = "A backup, check or restore is running now. Update when it has finished." };
        if (AppPaths.TestMode)
            return new ControlResponse { Ok = true, Message = $"Update to {newVersion} checked (test mode: not installed)." };

        var folder = Path.Combine(AppPaths.DataDirectory, "update");
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.EnumerateFiles(folder, "MaxaBackup-Setup-*")) { try { File.Delete(old); } catch (IOException) { } }
        var setup = Path.Combine(folder, $"MaxaBackup-Setup-{newVersion}.exe");
        File.WriteAllBytes(setup, request.UpdateFile!);
        JsonStore.Save(setup + UpdatePackage.SignatureExtension, request.UpdateSignature!);
        // Check again what is on disk, then run exactly that file.
        if (UpdatePackage.Check(File.ReadAllBytes(setup), request.UpdateSignature, current, UpdatePackage.TrustedKeys, out _) is { } diskError)
            return new ControlResponse { Message = diskError };

        var log = Path.Combine(folder, "setup.log");
        _logger.LogInformation("Update {Old} -> {New} started{From}", current, newVersion, caller.Suffix);
        _ = Task.Run(async () =>
        {
            await Task.Delay(2000);
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setup,
                    $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"{log}\"") { UseShellExecute = false });
            }
            catch (Exception ex) { _logger.LogError(ex, "The installer could not be started"); }
        });
        return new ControlResponse { Ok = true, Message = $"Update to {newVersion} started." };
    }

    private static (BackupJob? Job, BackupTarget? Target, ControlResponse? Error) Find(ControlRequest request)
    {
        var job = BackupWorker.Current.Jobs.FirstOrDefault(j => j.Id == request.JobId);
        var target = job?.Targets.FirstOrDefault(t => t.Id == request.TargetId);
        return target is null
            ? (null, null, new ControlResponse { Message = "Task or target not found (save the settings first)." })
            : (job, target, null);
    }

    private static List<RestorePoint> ListPoints(BackupJob job, BackupTarget target)
    {
        using var dest = new DestinationResolver().Open(target);
        return new RestoreService(BackupWorker.Current).ListPoints(target, JobRunner.JobFolder(dest.Root, job))
            .Where(p => p.CreatedUtc > DateTime.MinValue.AddYears(1)).ToList();
    }

    /// <summary>Folders for the folder picker of a remote window. No path: the disks of this computer.</summary>
    private static ControlResponse ListDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            // IsReady of a network or cloud drive can take seconds: ask all at once and wait at most 3 seconds.
            // Each disk comes with its size and free space (0.4.0); Folders stays for older windows.
            var disks = DiskSpaceReader.AllReady(TimeSpan.FromSeconds(3)).OrderBy(d => d.Root, StringComparer.OrdinalIgnoreCase).ToList();
            return new ControlResponse { Ok = true, Path = null, Folders = disks.Select(d => d.Root).ToList(), Disks = disks };
        }
        path = path.Trim();
        // The last source of the task can be a single file: start in its folder.
        if (File.Exists(path)) path = Path.GetDirectoryName(path) ?? path;
        if (!Path.IsPathFullyQualified(path)) return new ControlResponse { Message = "A full path is needed, e.g. D:\\Backup." };
        if (!Directory.Exists(path)) return new ControlResponse { Message = "The folder does not exist: " + path };
        var folders = new List<string>();
        try
        {
            foreach (var dir in new DirectoryInfo(path).EnumerateDirectories())
            {
                if ((dir.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System)) continue;
                folders.Add(dir.FullName);
            }
        }
        catch (UnauthorizedAccessException) { }
        folders.Sort(StringComparer.CurrentCultureIgnoreCase);
        return new ControlResponse { Ok = true, Path = Path.GetFullPath(path), Folders = folders };
    }
}
