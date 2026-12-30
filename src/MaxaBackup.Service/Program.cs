using MaxaBackup.Service;

// MaxaBackup service: runs the backups on schedule, also when nobody is logged in.
// Install (as administrator):
//   sc.exe create MaxaBackup binPath= "C:\Program Files\MaxaBackup\MaxaBackup.Service.exe" start= auto
//   sc.exe start MaxaBackup
//
// For trying it out without installing (developer use): MaxaBackup.Service.exe --test-data C:\Temp\MBTest
// Allowed only when started by hand, not as a Windows service.
// The uninstaller, after the service has stopped: snapshots of an interrupted backup must not stay in Windows (0.8.0).
if (args is ["--cleanup"])
{
    MaxaBackup.Core.Running.Snapshot.CleanUp(Console.WriteLine);
    return;
}

var testIndex = Array.IndexOf(args, "--test-data");
if (testIndex >= 0 && testIndex + 1 < args.Length && !Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
{
    MaxaBackup.Core.Infrastructure.AppPaths.DataDirectory = Path.GetFullPath(args[testIndex + 1]);
    MaxaBackup.Core.Infrastructure.AppPaths.PipeName += ".Test";
    MaxaBackup.Core.Infrastructure.AppPaths.TestMode = true;
}

// Before anything reads a file there.
if (!MaxaBackup.Core.Infrastructure.AppPaths.TestMode) DataFolder.Secure();

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "MaxaBackup");
builder.Services.AddSingleton<WorkQueue>();
builder.Services.AddSingleton(_ => MaxaBackup.Core.Infrastructure.AppPaths.TestMode
    ? new MaxaBackup.Core.Remote.RemoteHost(MaxaBackup.Core.Infrastructure.AppPaths.RemoteFile, MaxaBackup.Core.Infrastructure.AppPaths.RemoteIdentityFile, machineScope: false)
    : MaxaBackup.Core.Remote.RemoteHost.ForThisComputer());
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddHostedService(p => p.GetRequiredService<UpdateService>());
builder.Services.AddSingleton<HealthService>();
builder.Services.AddHostedService(p => p.GetRequiredService<HealthService>());
builder.Services.AddSingleton<DiskWatch>();
builder.Services.AddHostedService(p => p.GetRequiredService<DiskWatch>());
builder.Services.AddSingleton<CommandHandler>();
// Remote desktop (0.3.0): only for paired computers, over the same connection.
builder.Services.AddSingleton<DesktopHost>();
builder.Services.AddHostedService<BackupWorker>();
builder.Services.AddHostedService<ControlServer>();
// Remote management (off until switched on at this computer): TLS, paired computers only, local network and VPN.
builder.Services.AddHostedService<RemoteServer>();

var host = builder.Build();
host.Run();
