using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace MaxaBackup.Core.Health;

/// <summary>
/// Asks Windows about the disks, the volumes and its own RAID (0.7.0). Only reads. Every part stands alone: one that
/// cannot be asked is reported as such and the others go on.
/// </summary>
public static class DiskReader
{
    public static DiskProbe Read(Action<string>? log = null)
    {
        var probe = new DiskProbe();
        if (!OperatingSystem.IsWindows()) return probe;
        void Try(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is ManagementException or COMException or IOException or UnauthorizedAccessException or InvalidCastException or InvalidOperationException)
            {
                log?.Invoke($"Disk check, {what}: {ex.Message}");
            }
        }
        Try("disks", () => { ReadDisks(probe); probe.DisksRead = probe.Disks.Count > 0; });
        Try("health", () => ReadWindowsHealth(probe));
        Try("failure prediction", () => ReadPrediction(probe));
        Try("counters", () => ReadCounters(probe));
        Try("volumes", () => { ReadVolumes(probe); probe.VolumesRead = true; });
        var spaces = false;
        Try("storage spaces", () => { ReadSpaces(probe); spaces = true; });
        Try("dynamic disks", () => { ReadDynamic(probe); probe.ArraysRead = spaces; });
        foreach (var d in probe.Disks)
            d.Letters = string.Join(", ", probe.Volumes.Where(v => v.Letter.Length > 0 && v.Disks.Contains(d.Index)).Select(v => v.Letter).Order(StringComparer.Ordinal));
        return probe;
    }

    [SupportedOSPlatform("windows")]
    private static List<ManagementBaseObject> Query(string scope, string query)
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(query),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(30), ReturnImmediately = true, Rewindable = false });
        using var all = searcher.Get();
        // One by one: the answer can be read only once, and ToList() on it would first count it.
        var list = new List<ManagementBaseObject>();
        foreach (var one in all) list.Add(one);
        return list;
    }

    private static string Text(object? value) => value?.ToString()?.Trim() ?? "";

    [SupportedOSPlatform("windows")]
    private static void ReadDisks(DiskProbe probe)
    {
        foreach (var d in Query(@"root\cimv2", "SELECT Index, Model, SerialNumber, Size, InterfaceType, MediaType, PNPDeviceID FROM Win32_DiskDrive"))
        {
            var pnp = Text(d["PNPDeviceID"]);
            var model = Text(d["Model"]);
            // Disks that are files (Hyper-V, sandbox) and card readers without a card.
            if (d["Size"] is null || pnp.Contains("PROD_VIRTUAL_DISK", StringComparison.OrdinalIgnoreCase) || model.Contains("Virtual Disk", StringComparison.OrdinalIgnoreCase)) continue;
            var serial = Text(d["SerialNumber"]);
            probe.Disks.Add(new DiskStatus
            {
                Index = Convert.ToInt32(d["Index"]),
                Name = string.Join(' ', model.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                Key = serial.Length > 0 ? $"{model}|{serial}" : pnp,
                SizeBytes = Convert.ToInt64(d["Size"]),
                Removable = Text(d["InterfaceType"]) is "USB" or "1394" || Text(d["MediaType"]).StartsWith("Removable", StringComparison.OrdinalIgnoreCase) || Text(d["MediaType"]).StartsWith("External", StringComparison.OrdinalIgnoreCase),
            });
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReadWindowsHealth(DiskProbe probe)
    {
        foreach (var p in Query(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, HealthStatus, BusType FROM MSFT_PhysicalDisk"))
        {
            if (!int.TryParse(Text(p["DeviceId"]), out var index) || probe.Disks.FirstOrDefault(d => d.Index == index) is not { } disk) continue;
            // 5 = "unknown": the same as not read.
            if (p["HealthStatus"] is { } h && Convert.ToInt32(h) is >= 0 and <= 2 and var health) disk.WindowsHealth = health;
            disk.BehindController = Convert.ToInt32(p["BusType"] ?? 0) == 8;
        }
    }

    /// <summary>The failure prediction names a disk by its device path with "_0" at the end.</summary>
    [SupportedOSPlatform("windows")]
    private static DiskStatus? ByInstance(DiskProbe probe, Dictionary<int, string> paths, string instance)
    {
        var name = instance.EndsWith("_0", StringComparison.Ordinal) ? instance[..^2] : instance;
        return probe.Disks.FirstOrDefault(d => paths.TryGetValue(d.Index, out var pnp) && pnp.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    [SupportedOSPlatform("windows")]
    private static Dictionary<int, string> Paths() =>
        Query(@"root\cimv2", "SELECT Index, PNPDeviceID FROM Win32_DiskDrive").ToDictionary(d => Convert.ToInt32(d["Index"]), d => Text(d["PNPDeviceID"]));

    [SupportedOSPlatform("windows")]
    private static void ReadPrediction(DiskProbe probe)
    {
        var paths = Paths();
        foreach (var s in Query(@"root\wmi", "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus"))
            if (ByInstance(probe, paths, Text(s["InstanceName"])) is { } disk) disk.PredictsFailure = Convert.ToBoolean(s["PredictFailure"]);
    }

    [SupportedOSPlatform("windows")]
    private static void ReadCounters(DiskProbe probe)
    {
        var paths = Paths();
        foreach (var s in Query(@"root\wmi", "SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictData"))
            if (ByInstance(probe, paths, Text(s["InstanceName"])) is { } disk && s["VendorSpecific"] is byte[] data) ApplyCounters(disk, data);
    }

    /// <summary>
    /// The table of an ATA disk: 30 entries of 12 bytes after a 2-byte version: id, flags (2), value, worst, raw (6).
    /// An NVMe disk answers with something else, so the table is used only when it looks like one.
    /// </summary>
    internal static void ApplyCounters(DiskStatus disk, byte[] data)
    {
        var raw = new Dictionary<byte, long>();
        for (var at = 2; at + 12 <= Math.Min(data.Length, 362); at += 12)
            if (data[at] != 0) raw.TryAdd(data[at], BitConverter.ToUInt32(data, at + 5));
        // Power-on hours and power cycles are in the table of every ATA disk.
        if (!raw.ContainsKey(9) || !raw.ContainsKey(12)) return;
        disk.Reallocated = raw.TryGetValue(5, out var r) ? r : null;
        disk.Pending = raw.TryGetValue(197, out var p) ? p : null;
        disk.Uncorrectable = raw.TryGetValue(198, out var u) ? u : null;
        disk.CableErrors = raw.TryGetValue(199, out var c) ? c : null;
    }

    [SupportedOSPlatform("windows")]
    private static void ReadVolumes(DiskProbe probe)
    {
        foreach (var v in Query(@"root\cimv2", "SELECT DeviceID, DriveLetter, Label, SerialNumber, Capacity, SystemVolume, BootVolume FROM Win32_Volume WHERE DriveType = 3"))
        {
            // Google Drive and its kind also say "disk 0" here, but their device is no disk.
            if (!VirtualDiskService.Device(Text(v["DeviceID"])).StartsWith(@"\Device\Harddisk", StringComparison.OrdinalIgnoreCase)) continue;
            var disks = DisksOf(Text(v["DeviceID"]));
            if (disks.Count == 0 || disks.All(i => probe.Disks.All(d => d.Index != i))) continue; // a cloud drive or a disk that is a file
            probe.Volumes.Add(new VolumeStatus
            {
                Key = Text(v["DeviceID"]), Letter = Text(v["DriveLetter"]), Label = Text(v["Label"]), Disks = disks,
                Serial = v["SerialNumber"] is { } s ? Convert.ToUInt32(s) : 0, SizeBytes = v["Capacity"] is { } c ? Convert.ToInt64(c) : 0,
                System = v["SystemVolume"] is true || v["BootVolume"] is true,
            });
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReadSpaces(DiskProbe probe)
    {
        foreach (var s in Query(@"root\Microsoft\Windows\Storage", "SELECT UniqueId, FriendlyName, HealthStatus, OperationalStatus, ResiliencySettingName FROM MSFT_VirtualDisk"))
        {
            var working = s["OperationalStatus"] is ushort[] op && op.Contains((ushort)11); // "in service": repairing
            probe.Arrays.Add(new ArrayStatus
            {
                Key = "space|" + Text(s["UniqueId"]), Name = Text(s["FriendlyName"]), Kind = Text(s["ResiliencySettingName"]),
                State = Convert.ToInt32(s["HealthStatus"] ?? 5) switch { 0 => ArrayState.Good, 1 => working ? ArrayState.Rebuilding : ArrayState.Degraded, 2 => ArrayState.Failed, _ => ArrayState.Unknown },
            });
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReadDynamic(DiskProbe probe)
    {
        foreach (var v in VirtualDiskService.Volumes())
        {
            var kind = v.Type switch { 11 => "Span", 12 => "Stripe", 13 => "Mirror", 14 => "Parity", _ => "" };
            if (kind.Length == 0) continue; // an ordinary volume
            var mine = probe.Volumes.FirstOrDefault(p => VirtualDiskService.SameDevice(p.Key, v.Name));
            probe.Arrays.Add(new ArrayStatus
            {
                Key = "volume|" + (mine?.Key ?? v.Name), Kind = kind,
                Name = mine is null ? $"{kind} {v.Size / 1e9:0} GB" : $"{(mine.Letter.Length > 0 ? mine.Letter : mine.Label)} ({v.Size / 1e9:0} GB)",
                State = VirtualDiskService.State(v.Status, v.Health),
            });
        }
    }

    // ---------- the physical disks under a volume; works for dynamic disks too ----------

    private const uint GetExtents = 0x00560000; // IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS

    [SupportedOSPlatform("windows")]
    private static List<int> DisksOf(string volume)
    {
        // Access 0: only questions about the volume, neither reading nor writing it.
        using var handle = CreateFile(volume.TrimEnd('\\'), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid) return new();
        var buffer = new byte[8 + 24 * 64];
        if (!DeviceIoControl(handle, GetExtents, IntPtr.Zero, 0, buffer, buffer.Length, out _, IntPtr.Zero)) return new();
        var count = Math.Min(BitConverter.ToInt32(buffer, 0), 64);
        return Enumerable.Range(0, count).Select(i => BitConverter.ToInt32(buffer, 8 + 24 * i)).Distinct().ToList();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
