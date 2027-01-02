using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Remote;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Update;

namespace MaxaBackup.Core.Running;

/// <summary>
/// Messages between the window and the service. The window runs as the user (on this computer or,
/// for remote management, on another one); the service runs as SYSTEM and does all the work.
/// One JSON line per request and one per response, over the local pipe or over TLS.
/// </summary>
public sealed class ControlRequest
{
    /// <summary>
    /// "ping", "status", "get-settings", "save-settings", "run", "verify", "restoretest", "get-history",
    /// "list-points", "restore", "list-dir", "make-dir", "volume-serial", "disk-info", "measure", "update", "pair" (remote only),
    /// "pause", "resume" (the running task, 0.5.0), "update-check" (0.6.0), "health", "health-check", "health-known", "mail-test" (0.7.0), "disks", "disk-forget" (0.8.0), "duplicates" (0.9.0), "remote-get", "remote-set", "remote-pair-start", "remote-pair-stop", "remote-remove-client" (this computer only).
    /// </summary>
    public string Command { get; set; } = "ping";

    /// <summary>status: somebody works in the window now, so a quiet update waits (0.6.0).</summary>
    public bool InUse { get; set; }

    public Guid? JobId { get; set; }
    public Guid? TargetId { get; set; }
    public AppSettings? Settings { get; set; }

    /// <summary>list-dir, volume-serial, make-dir (the parent folder): a path on the computer that runs the service.</summary>
    public string? Path { get; set; }

    /// <summary>make-dir: the name of the new folder.</summary>
    public string? Name { get; set; }

    /// <summary>restore: the chosen point, the folder to restore into and an optional path filter.</summary>
    public RestorePoint? Point { get; set; }
    public string? OutputFolder { get; set; }
    public string? Filter { get; set; }

    /// <summary>get-history: how many entries.</summary>
    public int Count { get; set; }

    /// <summary>pair: the name of the managing computer and its proof that it knows the pairing code.</summary>
    public string? ComputerName { get; set; }
    public string? Proof { get; set; }

    /// <summary>remote-set: switch remote management on or off and the TCP port.</summary>
    public bool? RemoteEnabled { get; set; }
    public int? RemotePort { get; set; }

    /// <summary>remote-remove-client: the paired computer to remove.</summary>
    public string? ClientThumbprint { get; set; }

    /// <summary>health-known: the finding the user knows about (0.7.0).</summary>
    public string? FindingKey { get; set; }

    /// <summary>disk-forget: the disk that is deleted from the list (0.8.0).</summary>
    public string? DiskKey { get; set; }

    /// <summary>duplicates: the files under 1 MB too (0.9.0).</summary>
    public bool Small { get; set; }

    /// <summary>measure (0.4.0): the task whose folders are measured (its sources and exclusions).</summary>
    public BackupJob? Job { get; set; }

    /// <summary>update: the installer (base64 in JSON) and its Maxa Soft signature.</summary>
    public byte[]? UpdateFile { get; set; }
    public UpdateSignature? UpdateSignature { get; set; }
}

public sealed class ControlResponse
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public List<string> Running { get; set; } = new();

    /// <summary>status: what the running backup or check is doing now (null when nothing runs).</summary>
    public ProgressInfo? Progress { get; set; }

    /// <summary>status: processor and memory of the computer now (0.5.0); null from older services.</summary>
    public MachineLoad? Load { get; set; }

    /// <summary>status: the light of the disks and when they were checked (0.7.0); null before the first check.</summary>
    public Health.HealthLevel? HealthLevel { get; set; }
    public DateTime? HealthUtc { get; set; }

    /// <summary>health, health-check, health-known: the whole report.</summary>
    public Health.HealthReport? Health { get; set; }

    /// <summary>health: why the last mail could not be sent.</summary>
    public string? MailError { get; set; }

    public string Version { get; set; } = "";

    /// <summary>Name of the computer that answered.</summary>
    public string MachineName { get; set; } = "";

    public AppSettings? Settings { get; set; }
    public List<TargetRunResult>? History { get; set; }
    public List<RestorePoint>? Points { get; set; }
    public TargetRunResult? Result { get; set; }

    /// <summary>list-dir: the folder that was listed (null: the list of disks) and its sub-folders.</summary>
    public string? Path { get; set; }
    public List<string>? Folders { get; set; }

    public string? VolumeSerial { get; set; }

    /// <summary>list-dir of the disks: each disk with its size and free space (0.4.0). disk-info: Disks[0].</summary>
    public List<DiskSpace>? Disks { get; set; }

    /// <summary>disks: everything at the bottom of the window (0.8.0).</summary>
    public List<KnownDisk>? KnownDisks { get; set; }

    /// <summary>measure (0.4.0): files and size of the task's folders (Stats.SourceFiles, SourceBytes, the biggest ones).</summary>
    public RunStats? Measure { get; set; }

    /// <summary>measure: the folders were not read to the end in time; the numbers are what was found.</summary>
    public bool MeasureIncomplete { get; set; }

    /// <summary>duplicates (0.9.0); null when there is no backup to compare by yet.</summary>
    public DuplicateReport? Duplicates { get; set; }

    /// <summary>pair: the service's proof that it knows the code too.</summary>
    public string? Proof { get; set; }

    public RemoteInfo? Remote { get; set; }
}

/// <summary>A way to reach a MaxaBackup service: the local pipe or a TLS connection to another computer.</summary>
public interface IControlChannel
{
    /// <summary>Shown in the window, e.g. "This computer" or "Server".</summary>
    string DisplayName { get; }
    bool IsRemote { get; }
    Task<ControlResponse> SendAsync(ControlRequest request, int timeoutMs = 5000, CancellationToken ct = default);
}

/// <summary>The service on this computer, through the named pipe (administrators only).</summary>
public sealed class PipeChannel : IControlChannel
{
    public string DisplayName { get; init; } = Environment.MachineName;
    public bool IsRemote => false;

    public async Task<ControlResponse> SendAsync(ControlRequest request, int timeoutMs = 5000, CancellationToken ct = default)
    {
        using var pipe = new NamedPipeClientStream(".", AppPaths.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(Math.Min(timeoutMs, 3000), ct);
        await LineIO.WriteJsonAsync(pipe, request, ct);
        return await LineIO.ReadJsonAsync<ControlResponse>(pipe, LineIO.MaxResponseBytes, ct)
               ?? throw new IOException("No answer from the MaxaBackup service.");
    }
}

/// <summary>Kept for the old call sites: the local service.</summary>
public static class ControlClient
{
    public static Task<ControlResponse> SendAsync(ControlRequest request, int timeoutMs = 3000, CancellationToken ct = default) =>
        new PipeChannel().SendAsync(request, timeoutMs, ct);
}

/// <summary>One JSON object per line, with a size limit so a stranger cannot fill the memory.</summary>
public static class LineIO
{
    public const int MaxRequestBytes = 16 * 1024 * 1024;
    public const int MaxUnpairedRequestBytes = 64 * 1024;
    public const int MaxResponseBytes = 256 * 1024 * 1024;

    public static async Task WriteJsonAsync<T>(Stream stream, T value, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonStore.CompactOptions) + "\n");
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    public static async Task<T?> ReadJsonAsync<T>(Stream stream, int maxBytes, CancellationToken ct) where T : class
    {
        var line = await ReadLineAsync(stream, maxBytes, ct);
        return line is null ? null : JsonSerializer.Deserialize<T>(line, JsonStore.Options);
    }

    /// <returns>The line without the newline, or null when the other side closed the connection first.</returns>
    public static async Task<string?> ReadLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct);
            if (read == 0) return buffer.Length == 0 ? null : throw new IOException("The connection was closed in the middle of a message.");
            var newline = Array.IndexOf(chunk, (byte)'\n', 0, read);
            var take = newline >= 0 ? newline : read;
            if (buffer.Length + take > maxBytes) throw new InvalidDataException("The message is too long.");
            buffer.Write(chunk, 0, take);
            // One request and one answer per connection: nothing is expected after the newline.
            if (newline >= 0) return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
    }
}
