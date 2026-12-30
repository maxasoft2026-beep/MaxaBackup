using MaxaBackup.Core.Health;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Notify;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Service;

/// <summary>Looks at the disks once a day and tells by mail what is wrong with them and with the backups (0.7.0).</summary>
public sealed class HealthService : BackgroundService
{
    private readonly ILogger<HealthService> _logger;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private HealthMemory _memory = new();
    private MailBox _box = new();

    private static string MemoryFile => Path.Combine(AppPaths.DataDirectory, "health.json");
    private static string MailFile => Path.Combine(AppPaths.DataDirectory, "mail.json");

    private readonly WorkQueue _queue;
    private readonly DateTime _startedUtc = DateTime.UtcNow;

    public HealthService(WorkQueue queue, ILogger<HealthService> logger)
    {
        _queue = queue;
        _logger = logger;
    }

    /// <summary>The last check, for the window; null before the first one.</summary>
    public HealthReport? Report { get { lock (_lock) return _memory.Last; } }

    /// <summary>Why the last mail could not be sent; null when all is well.</summary>
    public string? MailError { get; private set; }

    public HealthReport Check()
    {
        var probe = DiskReader.Read(m => _logger.LogInformation("{Message}", m));
        List<HealthFinding> news;
        HealthReport report;
        lock (_lock)
        {
            report = HealthJudge.Judge(probe, _memory, BackupWorker.Current, DateTime.UtcNow);
            HealthJudge.Remember(probe, report, _memory);
            news = report.Findings.Where(f => !f.Known && f.Level >= HealthLevel.Warning && !_memory.Mailed.Contains(f.Key)).ToList();
            foreach (var f in news)
            {
                _logger.LogWarning("{Finding}", HealthTexts.What("en", f));
                if (BackupWorker.Current.Email.Enabled) _memory.Mailed.Add(f.Key);
            }
            Save(MemoryFile, _memory);
            if (news.Count > 0 && BackupWorker.Current.Email.Enabled)
            {
                _box.Add(Mailer.Disks(BackupWorker.Current.Language, Environment.MachineName, news));
                Save(MailFile, _box);
            }
        }
        if (news.Count > 0) _ = SendAsync();
        return report;
    }

    public bool MarkKnown(string key)
    {
        lock (_lock)
        {
            if (!HealthJudge.MarkKnown(_memory, key)) return false;
            Save(MemoryFile, _memory);
            return true;
        }
    }

    /// <summary>A backup or a check has ended.</summary>
    public void RunEnded(TargetRunResult result)
    {
        var settings = BackupWorker.Current;
        lock (_lock)
        {
            if (!_box.Wants(settings.Email, result, DateTime.UtcNow)) return;
            _box.Add(Mailer.Run(settings.Language, Environment.MachineName, result, repeats: result.Status is RunStatus.Error or RunStatus.Warning));
            Save(MailFile, _box);
        }
        _ = SendAsync();
    }

    /// <summary>Backups that are missing, and the daily report (0.8.0).</summary>
    private void Watch()
    {
        var settings = BackupWorker.Current;
        if (!settings.Email.Enabled) return;
        var state = Load<ServiceState>(AppPaths.StateFile);
        var now = DateTime.UtcNow;
        var late = BackupWatch.Late(settings, state, now, _startedUtc, _queue.Progress?.Snapshot().TargetId);
        lock (_lock)
        {
            var news = _box.WantsLate(settings.Email, late, now);
            if (news.Count > 0) _box.Add(BackupWatch.LateMail(settings.Language, Environment.MachineName, news));
            var report = BackupWatch.ReportDue(settings.Email, _box.LastReport, now.ToLocalTime());
            if (report)
            {
                _box.Add(BackupWatch.Report(settings.Language, Environment.MachineName, settings, state, HistoryStore.ReadLast(500), late, _memory.Last, now));
                _box.LastReport = DateOnly.FromDateTime(now.ToLocalTime());
            }
            if (news.Count > 0 || report) Save(MailFile, _box);
        }
    }

    private async Task SendAsync()
    {
        if (!await _sending.WaitAsync(0)) return;
        try
        {
            await Task.Run(() =>
            {
                var settings = BackupWorker.Current.Email;
                MailBox copy;
                lock (_lock) copy = new MailBox { Waiting = _box.Waiting.ToList() };
                if (!settings.Enabled || copy.Waiting.Count == 0) return;
                var all = copy.Waiting.ToList();
                var error = copy.SendWaiting(settings, DateTime.UtcNow);
                if (error is not null && error != MailError) _logger.LogWarning("Mail not sent, tried again later: {Error}", error);
                MailError = error;
                lock (_lock)
                {
                    _box.Waiting.RemoveAll(m => all.Contains(m) && !copy.Waiting.Contains(m));
                    Save(MailFile, _box);
                }
            });
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Mail"); }
        finally { _sending.Release(); }
    }

    private void Save<T>(string file, T value)
    {
        try { JsonStore.Save(file, value); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning("{File}: {Error}", file, ex.Message); }
    }

    private T Load<T>(string file) where T : class, new()
    {
        try { return JsonStore.LoadOrNew<T>(file); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return new T(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        lock (_lock) { _memory = Load<HealthMemory>(MemoryFile); _box = Load<MailBox>(MailFile); }
        try
        {
            // After a start Windows may still be finding its disks.
            await Task.Delay(TimeSpan.FromMinutes(AppPaths.TestMode ? 0.05 : 3), stoppingToken);
            while (true)
            {
                if (Report is not { } last || DateTime.UtcNow - last.CheckedUtc > TimeSpan.FromHours(24))
                {
                    try { await Task.Run(Check, stoppingToken); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Disk check"); }
                }
                try { await Task.Run(Watch, stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Missing backups"); }
                await SendAsync();
                await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }
}
