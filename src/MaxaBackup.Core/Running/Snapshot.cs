using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using MaxaBackup.Core.Infrastructure;

namespace MaxaBackup.Core.Running;

/// <summary>
/// A snapshot of the volumes with the folders of a task (Windows volume shadow copy, 0.8.0): files open in another program can
/// be read, and all files are from one and the same moment. Needs administrator rights, which the service has. A volume
/// that cannot have a snapshot (network, FAT, no space) is read directly, as before.
/// </summary>
public sealed class Snapshot : IDisposable
{
    /// <summary>Windows keeps 64 of this kind on a volume and deletes the oldest: the ones of others must not fall out.</summary>
    private const int Most = 60;

    /// <summary>The volume ("D:\") and the link to its snapshot, without a separator at the end.</summary>
    private readonly Dictionary<string, string> _links = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Made> _made = new();
    private readonly Action<string> _log;

    /// <summary>Written down before use, so that a stopped service finds and removes them later.</summary>
    public sealed class Made
    {
        public string Id { get; set; } = "";
        public string Link { get; set; } = "";
    }

    public sealed class MadeList { public List<Made> Items { get; set; } = new(); }

    private static readonly object FileLock = new();
    private static string Folder => Path.Combine(AppPaths.DataDirectory, "snapshots");
    private static string ListFile => Path.Combine(AppPaths.DataDirectory, "snapshots.json");

    private Snapshot(Action<string> log) => _log = log;

    internal Snapshot(Dictionary<string, string> links) : this(_ => { }) => _links = new(links, StringComparer.OrdinalIgnoreCase);

    /// <summary>The volumes that are read directly, with the reason.</summary>
    public List<string> Failed { get; } = new();
    public bool Any => _links.Count > 0;

    public static Snapshot Create(IEnumerable<string> sources, Action<string> log)
    {
        var snapshot = new Snapshot(log);
        if (!OperatingSystem.IsWindows()) return snapshot;
        foreach (var volume in sources.Select(VolumeOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { snapshot.Add(volume); }
            catch (Exception ex) when (ex is ManagementException or COMException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                snapshot.Failed.Add($"{volume} {ex.Message.Trim()}");
                log($"Snapshot of {volume}: {ex.Message.Trim()}");
            }
        }
        return snapshot;
    }

    /// <summary>The path to read instead of this one: inside the snapshot of its volume, or the path itself.</summary>
    public string Map(string path)
    {
        if (path.Length < 3 || !_links.TryGetValue(path[..3], out var link)) return path;
        return link + Path.DirectorySeparatorChar + path[3..];
    }

    /// <summary>"D:\" for a folder on a local NTFS or ReFS disk; null when it cannot have a snapshot.</summary>
    private static string? VolumeOf(string source)
    {
        try
        {
            var full = Path.GetFullPath(source.Trim());
            var mount = new StringBuilder(260);
            // A disk mounted in a folder is another volume than its letter says.
            if (full.Length < 3 || full[1] != ':' || !GetVolumePathName(full, mount, mount.Capacity) || mount.Length != 3) return null;
            var drive = new DriveInfo(full[..3]);
            return drive is { IsReady: true, DriveType: DriveType.Fixed, DriveFormat: "NTFS" or "ReFS" } && StorageProbe.Of(full[..3]) is StorageKind.Internal or StorageKind.External
                ? full[..3].ToUpperInvariant() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private void Add(string volume)
    {
        var scope = new ManagementScope(@"root\cimv2");
        var name = new StringBuilder(80);
        if (GetVolumeNameForVolumeMountPoint(volume, name, name.Capacity))
        {
            using var search = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT VolumeName FROM Win32_ShadowCopy WHERE ClientAccessible = TRUE"));
            using var all = search.Get();
            var count = 0;
            foreach (var one in all) if (string.Equals(one["VolumeName"]?.ToString(), name.ToString(), StringComparison.OrdinalIgnoreCase)) count++;
            if (count >= Most) throw new InvalidOperationException($"The volume already has {count} snapshots.");
        }

        using var shadows = new ManagementClass(scope, new ManagementPath("Win32_ShadowCopy"), null);
        using var question = shadows.GetMethodParameters("Create");
        question["Volume"] = volume;
        question["Context"] = "ClientAccessible";
        using var answer = shadows.InvokeMethod("Create", question, new InvokeMethodOptions { Timeout = TimeSpan.FromMinutes(5) });
        var code = Convert.ToInt64(answer["ReturnValue"]);
        if (code != 0) throw new InvalidOperationException(Reason(code));

        var made = new Made { Id = answer["ShadowID"]?.ToString() ?? "", Link = Path.Combine(Folder, Guid.NewGuid().ToString("N")) };
        Change(list => list.Add(made));
        _made.Add(made);
        using var shadow = new ManagementObject(scope, new ManagementPath($"Win32_ShadowCopy.ID=\"{made.Id}\""), null);
        shadow.Get();
        Directory.CreateDirectory(Folder);
        // A link to the snapshot: 7-Zip needs an ordinary folder to work in. The separator at the end is needed.
        if (!CreateSymbolicLink(made.Link, shadow["DeviceObject"] + "\\", 1)) throw new IOException(Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()));
        if (!Directory.Exists(made.Link)) throw new IOException("The snapshot cannot be opened.");
        _links[volume] = made.Link;
        _log($"Snapshot of {volume} made");
    }

    private static string Reason(long code) => code switch
    {
        1 => "Access denied.",
        3 => "The volume was not found.",
        4 => "The volume cannot have snapshots.",
        8 => "No space for the snapshot.",
        9 => "Too many snapshots.",
        10 => "Another snapshot is being made.",
        _ => $"Windows refused the snapshot (code {code}).",
    };

    public void Dispose()
    {
        foreach (var made in _made) Remove(made, _log);
        _made.Clear();
        _links.Clear();
    }

    /// <summary>At the start of the service: what a stopped run left behind. Only its own, by their numbers.</summary>
    public static void CleanUp(Action<string> log)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(ListFile)) return;
        List<Made> left;
        try { lock (FileLock) left = JsonStore.LoadOrNew<MadeList>(ListFile).Items; }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { log($"Snapshots: {ex.Message}"); return; }
        foreach (var made in left) Remove(made, log);
    }

    private static void Remove(Made made, Action<string> log)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            // Only the link itself, never what is behind it.
            if (new DirectoryInfo(made.Link) is { Exists: true } link && (link.Attributes & FileAttributes.ReparsePoint) != 0) Directory.Delete(made.Link, recursive: false);
            if (Guid.TryParse(made.Id, out _))
            {
                using var search = new ManagementObjectSearcher(@"root\cimv2", $"SELECT * FROM Win32_ShadowCopy WHERE ID = '{made.Id}'");
                using var all = search.Get();
                foreach (ManagementObject one in all) using (one) one.Delete();
            }
            Change(list => list.RemoveAll(m => m.Id == made.Id));
        }
        catch (Exception ex) when (ex is ManagementException or COMException or IOException or UnauthorizedAccessException)
        {
            log($"A snapshot was not removed, it is tried again at the next start: {ex.Message.Trim()}");
        }
    }

    private static void Change(Action<List<Made>> change)
    {
        lock (FileLock)
        {
            var list = JsonStore.LoadOrNew<MadeList>(ListFile);
            change(list.Items);
            JsonStore.Save(ListFile, list);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathName(string file, StringBuilder volume, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mount, StringBuilder volume, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CreateSymbolicLink(string link, string target, int flags);
}
