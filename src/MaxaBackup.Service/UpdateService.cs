using System.Reflection;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Update;

namespace MaxaBackup.Service;

/// <summary>
/// The quiet update: two minutes after the start and then once a day. A downloaded version waits while a backup,
/// a check or a restore runs or somebody works in a window; that is looked at every minute, without the network.
/// </summary>
public sealed class UpdateService : BackgroundService
{
    private readonly WorkQueue _queue;
    private readonly Updater _updater;
    private readonly ILogger<UpdateService> _logger;
    private long _windowUsed = long.MinValue / 2;

    public UpdateService(WorkQueue queue, ILogger<UpdateService> logger)
    {
        _queue = queue;
        _logger = logger;
        var version = UpdatePackage.ParseVersion(Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)) ?? new Version(0, 0, 0);
        _updater = new Updater(AppPaths.DataDirectory, Path.Combine(AppContext.BaseDirectory, "update"), version, m => _logger.LogInformation("{Message}", m));
    }

    /// <summary>A window said that somebody works in it (each "status" says so).</summary>
    public void WindowUsed() => Interlocked.Exchange(ref _windowUsed, Environment.TickCount64);

    private bool WindowInUse => Environment.TickCount64 - Interlocked.Read(ref _windowUsed) < 2 * 60_000;

    private void Install(string setup, string version)
    {
        if (AppPaths.TestMode) { _logger.LogInformation("Test mode: {Setup} is not installed", setup); return; }
        // No new backup in the seconds until the installer stops the service. Limited, so a script that
        // could not start never holds the backups back.
        _queue.HoldUntil = DateTime.UtcNow.AddMinutes(5);
        _updater.Apply(setup, version);
    }

    /// <summary>The window that the quiet setup closed comes back by itself (0.8.1).</summary>
    private void ReopenWindows()
    {
        foreach (var session in ReopenList.Take(AppPaths.DataDirectory, DateTime.UtcNow))
        {
            if (AppPaths.TestMode) { _logger.LogInformation("Test mode: no window in session {Session}", session); continue; }
            try
            {
                SessionLauncher.StartForUser(session, Path.Combine(AppContext.BaseDirectory, "MaxaBackup.exe"), "--after-update");
                _logger.LogInformation("The window is open again in session {Session}", session);
            }
            // The user logged off meanwhile, or is not an administrator: the backups do not depend on the window.
            catch (Exception ex) { _logger.LogWarning("The window was not opened again in session {Session}: {Error}", session, ex.Message); }
        }
    }

    /// <summary>"Check for updates" in the window: does not wait for the window, but never stops a backup.</summary>
    public Task<string> CheckNowAsync(CancellationToken ct) => _updater.CheckAsync(() => _queue.Busy, Install, byHand: true, ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            _updater.MarkStarted();
            ReopenWindows();
            if (AppPaths.TestMode) return;
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            while (true)
            {
                var result = await _updater.CheckAsync(() => _queue.Busy || WindowInUse, Install, byHand: false, stoppingToken);
                if (result != "up-to-date") _logger.LogInformation("Update: {Result}", result);
                var next = DateTime.UtcNow + Updater.NextCheck();
                while (DateTime.UtcNow < next)
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                    await _updater.InstallReadyAsync(() => _queue.Busy || WindowInUse, Install, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
