using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Service;

/// <summary>
/// Named pipe for the window. Only administrators and SYSTEM may connect: the service runs as SYSTEM
/// and can read every file, so a normal user must not be able to point a backup at someone else's folder.
/// </summary>
public sealed class ControlServer : BackgroundService
{
    private readonly CommandHandler _handler;
    private readonly ILogger<ControlServer> _logger;

    public ControlServer(CommandHandler handler, ILogger<ControlServer> logger)
    {
        _handler = handler;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(stoppingToken);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(() => HandleAsync(connected, stoppingToken), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Control pipe error");
                await Task.Delay(1000, stoppingToken);
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        // Test mode (started by hand): also the user who started it.
        if (AppPaths.TestMode && WindowsIdentity.GetCurrent().User is { } me)
            security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(AppPaths.PipeName, PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
            inBufferSize: 0, outBufferSize: 0, security);
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            try
            {
                var request = await LineIO.ReadJsonAsync<ControlRequest>(pipe, LineIO.MaxRequestBytes, ct);
                if (request is null) return;
                var response = await _handler.HandleAsync(request, Caller.Local, ct);
                await LineIO.WriteJsonAsync(pipe, response, ct);
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
            {
                _logger.LogWarning(ex, "Bad control request");
            }
        }
    }
}

/// <summary>C:\ProgramData\MaxaBackup holds encrypted passwords: only SYSTEM and administrators get in.</summary>
public static class DataFolder
{
    public static void Secure()
    {
        var dir = new DirectoryInfo(AppPaths.DataDirectory);
        // Any user may make a folder in C:\ProgramData. One that was put there before the first start could hold
        // settings that this service would follow with full rights: what is not from an administrator is set aside.
        if (dir.Exists && !IsTrusted(dir.GetAccessControl(AccessControlSections.Owner)))
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) Aside(dir);
            else
                foreach (var item in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 }).ToList())
                    if (item.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                        !IsTrusted(item is DirectoryInfo d ? d.GetAccessControl(AccessControlSections.Owner) : ((FileInfo)item).GetAccessControl(AccessControlSections.Owner)))
                        Aside(item);
            dir = new DirectoryInfo(AppPaths.DataDirectory);
        }
        dir.Create();
        var security = new DirectorySecurity();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        dir.SetAccessControl(security);
    }

    internal static bool IsTrusted(ObjectSecurity security) =>
        security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner &&
        (owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));

    /// <summary>Renamed, not deleted, next to the folder.</summary>
    private static void Aside(FileSystemInfo item)
    {
        var to = Path.Combine(Path.GetDirectoryName(AppPaths.DataDirectory)!, $"MaxaBackup-not-used-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{item.Name}");
        if (item is DirectoryInfo d) d.MoveTo(to); else ((FileInfo)item).MoveTo(to);
    }
}
