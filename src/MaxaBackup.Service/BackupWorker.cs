using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Service;

/// <summary>
/// Every 30 seconds: reloads the settings if they changed, puts due targets in the queue
/// (schedule, disk connected, periodic check of old copies, restore test) and runs the queue.
/// </summary>
public sealed class BackupWorker : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    private readonly WorkQueue _queue;
    private readonly ILogger<BackupWorker> _logger;
    private readonly HealthService _health;
    private readonly DestinationResolver _destinations = new();
    private readonly object _stateLock = new();
    private DateTime _settingsTime;
    private ServiceState _state = new();

    public BackupWorker(WorkQueue queue, HealthService health, ILogger<BackupWorker> logger)
    {
        _health = health;
        _queue = queue;
        _logger = logger;
    }

    /// <summary>The settings the service works with now. The control server replaces them right after
    /// "save-settings", so "Run now" just after "Save" finds the new task.</summary>
    public static AppSettings Current { get; set; } = new();

    private static AppSettings _settings => Current;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        // An unreadable list of the last runs must not stop the backups: everything is then due again.
        try { _state = JsonStore.LoadOrNew<ServiceState>(AppPaths.StateFile); }
        catch (System.Text.Json.JsonException ex) { _logger.LogError(ex, "state.json could not be read; a new one is started"); }
        ReloadSettings(force: true);
        await Task.Run(() => Snapshot.CleanUp(m => _logger.LogInformation("{Message}", m)), stoppingToken);
        _logger.LogInformation("MaxaBackup service started. Data folder: {Folder}", AppPaths.DataDirectory);

        var runner = Task.Run(() => RunQueueAsync(stoppingToken), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                ReloadSettings(force: false);
                PlanDueWork();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Planning failed");
            }
            try { await Task.Delay(Tick, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
        try { await runner; } catch (OperationCanceledException) { }
    }

    private void ReloadSettings(bool force)
    {
        var time = File.Exists(AppPaths.SettingsFile) ? File.GetLastWriteTimeUtc(AppPaths.SettingsFile) : DateTime.MinValue;
        if (!force && time == _settingsTime) return;
        _settingsTime = time;
        try
        {
            Current = JsonStore.LoadWithBackup<AppSettings>(AppPaths.SettingsFile, m => _logger.LogError("{Message}", m));
            _logger.LogInformation("Settings loaded: {Count} task(s)", Current.Jobs.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "settings.json could not be read; the previous settings stay in use");
        }
    }

    private void PlanDueWork()
    {
        var nowUtc = DateTime.UtcNow;
        var nowLocal = DateTime.Now;
        lock (_stateLock)
        {
            foreach (var job in _settings.Jobs.Where(j => j.Enabled))
            foreach (var target in job.Targets.Where(t => t.Enabled))
            {
                var state = _state.For(target.Id);
                var lastRunLocal = (state.LastRunUtc ?? target.CreatedUtc).ToLocalTime();

                if (target.Schedule.Kind == ScheduleKind.OnDriveConnected)
                {
                    var available = _destinations.IsAvailable(target);
                    if (available && !state.WasAvailable)
                        _queue.Enqueue(new WorkItem(job.Id, target.Id, TargetOperation.Backup, "disk connected"));
                    state.WasAvailable = available;
                }
                else if (ScheduleCalculator.IsDue(target.Schedule, lastRunLocal, nowLocal))
                {
                    if (!ScheduleCalculator.AlreadySkipped(target.Schedule, state.SkippedUtc?.ToLocalTime(), nowLocal, state.SkippedUtc is null || _destinations.IsAvailable(target)))
                        _queue.Enqueue(new WorkItem(job.Id, target.Id, TargetOperation.Backup, "schedule"));
                }

                // Periodic checks only after there is something to check.
                if (state.LastSuccessUtc is null) continue;
                if (IsOlderThan(state.LastVerifyUtc, _settings.VerifyDaysFor(job), nowUtc))
                    _queue.Enqueue(new WorkItem(job.Id, target.Id, TargetOperation.Verify, "periodic check"));
                if (IsOlderThan(state.LastRestoreTestUtc, _settings.RestoreTestDaysFor(job), nowUtc))
                    _queue.Enqueue(new WorkItem(job.Id, target.Id, TargetOperation.RestoreTest, "restore test"));
            }
            JsonStore.Save(AppPaths.StateFile, _state);
        }
    }

    private static bool IsOlderThan(DateTime? whenUtc, int days, DateTime nowUtc) =>
        days > 0 && (whenUtc is null || (nowUtc - whenUtc.Value).TotalDays >= days);

    private async Task RunQueueAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var item = await _queue.DequeueAsync(ct);
            // If the service stops for the update, the schedule brings this item back.
            while (DateTime.UtcNow < _queue.HoldUntil) await Task.Delay(1000, ct);
            var job = _settings.Jobs.FirstOrDefault(j => j.Id == item.JobId);
            var target = job?.Targets.FirstOrDefault(t => t.Id == item.TargetId);
            if (job is null || target is null) { _queue.Finished(); continue; }

            _queue.Running = $"{item.Operation}: {job.Name} / {target.Name}";
            var progress = new RunProgress();
            _queue.Progress = progress;
            try
            {
                var runner = new JobRunner(_settings, _destinations, msg => _logger.LogInformation("{Message}", msg), progress,
                    folders => Snapshot.Create(folders, msg => _logger.LogInformation("{Message}", msg)));
                var result = await Task.Run(() => runner.RunTarget(job, target, item.Operation, item.Reason, ct), ct);
                // History shows who started a backup by hand, e.g. "started by hand from LAPTOP".
                if (item.Reason.StartsWith("started by hand", StringComparison.Ordinal)) result.Messages.Insert(0, item.Reason);
                HistoryStore.Append(result);
                _health.RunEnded(result);
                lock (_stateLock)
                {
                    var state = _state.For(target.Id);
                    var now = DateTime.UtcNow;
                    switch (item.Operation)
                    {
                        case TargetOperation.Backup when result.Status != RunStatus.Skipped:
                            state.LastRunUtc = now;
                            state.SkippedUtc = null;
                            state.LastStatus = result.Status;
                            if (result.Status is RunStatus.Success or RunStatus.Warning) state.LastSuccessUtc = now;
                            break;
                        case TargetOperation.Backup:
                            state.SkippedUtc = now;
                            break;
                        case TargetOperation.Verify:
                            state.LastVerifyUtc = now;
                            break;
                        case TargetOperation.RestoreTest:
                            state.LastRestoreTestUtc = now;
                            break;
                    }
                    JsonStore.Save(AppPaths.StateFile, _state);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Run failed: {Item}", item);
            }
            finally
            {
                _queue.Running = null;
                _queue.Progress = null;
                _queue.Finished();
            }
            MemoryRelease.AfterRun();
        }
    }
}
