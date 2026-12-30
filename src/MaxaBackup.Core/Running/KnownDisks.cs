using System.Net.Sockets;
using System.Text.RegularExpressions;
using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Model;
using Microsoft.Win32;

namespace MaxaBackup.Core.Running;

public enum DiskPresence { Here, Missing, Unknown }

/// <summary>A disk or a network place in the list at the bottom of the window (0.8.0).</summary>
public sealed class KnownDisk
{
    /// <summary>"vol|1A2B-3C4D" (the number of the volume, not its letter), "net|\\nas\share" or "map|user|Z|\\nas\share".</summary>
    public string Key { get; set; } = "";

    /// <summary>"E:\", "\\nas\share" or "Z:\".</summary>
    public string Root { get; set; } = "";
    public string? Label { get; set; }

    /// <summary>A mapped drive: the network place behind the letter.</summary>
    public string? Share { get; set; }
    public StorageKind Kind { get; set; }
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    public DateTime SeenUtc { get; set; }
    public DiskPresence Presence { get; set; }

    /// <summary>Sticks and external disks come and go: they are shown only while connected.</summary>
    public bool Remembered => Kind is StorageKind.Internal or StorageKind.Network;
}

/// <summary>What was found now. A mapped drive belongs to a user: of one who is not signed in nothing is known.</summary>
public sealed record DiskScan(List<KnownDisk> Found, HashSet<string> SignedIn);

/// <summary>Remembers the disks (disks.json, only the service writes it): a remembered one that disappears stays in the list as missing.</summary>
public sealed class DiskMemory
{
    public List<KnownDisk> Disks { get; set; } = new();

    /// <summary>A network place that is silent for a moment is not missing yet.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(90);

    /// <summary>Takes in what is there now and returns the whole list to show.</summary>
    public List<KnownDisk> Update(DiskScan scan, DateTime nowUtc)
    {
        var shown = new List<KnownDisk>();
        foreach (var d in scan.Found.DistinctBy(d => d.Key, StringComparer.OrdinalIgnoreCase))
        {
            var old = Disks.FirstOrDefault(o => o.Key.Equals(d.Key, StringComparison.OrdinalIgnoreCase));
            if (d.Presence == DiskPresence.Here) d.SeenUtc = nowUtc;
            else
            {
                d.SeenUtc = old?.SeenUtc ?? default;
                if (nowUtc - d.SeenUtc < Patience) d.Presence = DiskPresence.Here;
            }
            if (d.TotalBytes == 0 && old is not null) (d.TotalBytes, d.FreeBytes, d.Label) = (old.TotalBytes, old.FreeBytes, d.Label ?? old.Label);
            if (old is not null) Disks.Remove(old);
            if (d.Remembered) Disks.Add(d);
            shown.Add(d);
        }
        // A network place that no task uses any more is only a changed task. The mapped drives and the disks stay until deleted by hand.
        Disks.RemoveAll(o => o.Key.StartsWith("net|", StringComparison.Ordinal) && !shown.Contains(o));
        foreach (var gone in Disks.Where(o => !shown.Contains(o)).ToList())
        {
            gone.Presence = gone.Key.StartsWith("map|", StringComparison.Ordinal) && !scan.SignedIn.Contains(gone.Key.Split('|')[1]) ? DiskPresence.Unknown : DiskPresence.Missing;
            shown.Add(gone);
        }
        return shown.OrderBy(d => d.Root.StartsWith(@"\\", StringComparison.Ordinal)).ThenBy(d => d.Root, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Only one that is not there: a present disk would come back at once.</summary>
    public bool Forget(string key) => Disks.RemoveAll(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && d.Presence != DiskPresence.Here) > 0;
}

public static class DiskScanner
{
    public static DiskScan Read(AppSettings settings)
    {
        var found = new List<KnownDisk>();
        var signedIn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return new DiskScan(found, signedIn);
        var checks = DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable).Select(d => Task.Run(() => Local(d))).ToList();
        Task.WaitAll(checks.Cast<Task>().ToArray(), TimeSpan.FromSeconds(5));
        found.AddRange(checks.Where(c => c.IsCompletedSuccessfully && c.Result is not null).Select(c => c.Result!));

        foreach (var target in settings.Jobs.SelectMany(j => j.Targets))
            if (Share(target.Path) is { } share) found.Add(new KnownDisk { Key = "net|" + share.ToLowerInvariant(), Root = share, Kind = StorageKind.Network });
        ReadMapped(found, signedIn);

        var servers = found.Where(d => d.Kind == StorageKind.Network).Select(d => Server(d.Share ?? d.Root)).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(s => s, s => Task.Run(() => Answers(s)), StringComparer.OrdinalIgnoreCase);
        Task.WaitAll(servers.Values.Cast<Task>().ToArray(), TimeSpan.FromSeconds(4));
        foreach (var d in found.Where(d => d.Kind == StorageKind.Network))
            d.Presence = servers[Server(d.Share ?? d.Root)] is { IsCompletedSuccessfully: true, Result: true } ? DiskPresence.Here : DiskPresence.Missing;
        return new DiskScan(found, signedIn);
    }

    private static KnownDisk? Local(DriveInfo d)
    {
        try
        {
            if (!d.IsReady || VolumeInfo.GetSerial(d.RootDirectory.FullName) is not { } serial) return null;
            return new KnownDisk
            {
                Key = "vol|" + serial, Root = d.RootDirectory.FullName, Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? null : d.VolumeLabel,
                Kind = StorageProbe.Of(d.RootDirectory.FullName), TotalBytes = d.TotalSize, FreeBytes = d.TotalFreeSpace, Presence = DiskPresence.Here,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The mapped drives of everybody who is signed in, from the registry: neither the service nor a window that runs as
    /// administrator sees the drives themselves. Mappings that are not reconnected at sign-in are not written there.
    /// </summary>
    private static void ReadMapped(List<KnownDisk> found, HashSet<string> signedIn)
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var sid in Registry.Users.GetSubKeyNames().Where(s => Regex.IsMatch(s, @"^S-1-(5-21|12-1)-[\d-]+$")))
        {
            try
            {
                using var user = Registry.Users.OpenSubKey(sid);
                if (user is null) continue;
                signedIn.Add(sid);
                using var network = user.OpenSubKey("Network");
                foreach (var letter in network?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    using var one = network!.OpenSubKey(letter);
                    if (letter.Length != 1 || one?.GetValue("RemotePath") is not string path || Share(path) is not { } share) continue;
                    found.Add(new KnownDisk { Key = $"map|{sid}|{letter.ToUpperInvariant()}|{path.ToLowerInvariant()}", Root = letter.ToUpperInvariant() + @":\", Share = path, Kind = StorageKind.Network });
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { signedIn.Remove(sid); }
        }
    }

    /// <summary>\\nas\share\folder → \\nas\share; null for anything else.</summary>
    internal static string? Share(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 2 ? null : $@"\\{parts[0]}\{parts[1]}";
    }

    private static string Server(string share) => share.Split('\\', StringSplitOptions.RemoveEmptyEntries)[0];

    /// <summary>
    /// Whether the server of the share answers. The folder itself is not opened: the service has no rights for the drives
    /// of a user, and wrong attempts could lock an account.
    /// </summary>
    private static bool Answers(string server)
    {
        try
        {
            var web = server.IndexOf('@'); // \\server@SSL\DavWWWRoot
            using var client = new TcpClient();
            return client.ConnectAsync(web < 0 ? server : server[..web], web < 0 ? 445 : 443).Wait(TimeSpan.FromSeconds(3)) && client.Connected;
        }
        catch (Exception ex) when (ex is AggregateException or SocketException) { return false; }
    }
}
