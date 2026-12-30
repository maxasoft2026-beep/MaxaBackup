using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Service;

/// <summary>The list of disks at the bottom of the window (0.8.0). Looked at once a minute also without a window, so a disk is remembered in time.</summary>
public sealed class DiskWatch : BackgroundService
{
    private static readonly string FileName = Path.Combine(AppPaths.DataDirectory, "disks.json");
    private readonly ILogger<DiskWatch> _logger;
    private readonly object _lock = new();
    private DiskMemory? _memory;
    private List<KnownDisk> _shown = new();
    private DateTime _readUtc;
    private string _saved = "";

    public DiskWatch(ILogger<DiskWatch> logger) => _logger = logger;

    public List<KnownDisk> Read()
    {
        lock (_lock)
        {
            // Several windows may ask at once.
            if (DateTime.UtcNow - _readUtc < TimeSpan.FromSeconds(5)) return _shown;
            _memory ??= Load();
            _shown = _memory.Update(DiskScanner.Read(BackupWorker.Current), DateTime.UtcNow);
            _readUtc = DateTime.UtcNow;
            Save();
            return _shown;
        }
    }

    public bool Forget(string key)
    {
        lock (_lock)
        {
            _memory ??= Load();
            if (!_memory.Forget(key)) return false;
            _readUtc = default;
            _saved = "";
            Save();
            return true;
        }
    }

    private DiskMemory Load()
    {
        try { return JsonStore.LoadOrNew<DiskMemory>(FileName); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { _logger.LogWarning(ex, "disks.json"); return new DiskMemory(); }
    }

    /// <summary>Only when a disk came, went or was renamed, not for every change of the free space.</summary>
    private void Save()
    {
        var now = string.Join("\n", _memory!.Disks.Select(d => $"{d.Key}|{d.Root}|{d.Label}|{d.Presence}|{d.SeenUtc:yyyyMMdd}"));
        if (now == _saved) return;
        try { JsonStore.Save(FileName, _memory); _saved = now; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning(ex, "disks.json"); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); // the network and the settings first
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Run(Read, stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Disks"); }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
