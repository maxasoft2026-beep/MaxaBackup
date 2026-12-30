using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Running;

/// <summary>Size and free space of the disk (or network share) that holds a folder (0.4.0).</summary>
public sealed class DiskSpace
{
    /// <summary>"E:\" or "\\nas\share\".</summary>
    public string Root { get; set; } = "";
    public string? Label { get; set; }

    /// <summary>"Fixed", "Removable", "Network", ... (DriveType); null for a network path without a letter.</summary>
    public string? DriveType { get; set; }
    public string? Format { get; set; }

    /// <summary>Internal, external, flash … (0.8.0); null from older services.</summary>
    public StorageKind? Storage { get; set; }
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }

    [JsonIgnore]
    public double UsedFraction => TotalBytes > 0 ? Math.Clamp(1 - (double)FreeBytes / TotalBytes, 0, 1) : 0;
}

public static class DiskSpaceReader
{
    /// <summary>The disk of a folder; the folder may not exist yet (its nearest existing parent counts). Null when unknown.</summary>
    public static DiskSpace? For(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !OperatingSystem.IsWindows()) return null;
        try
        {
            var full = Path.GetFullPath(path.Trim());
            var existing = full;
            while (!Directory.Exists(existing))
            {
                var parent = Path.GetDirectoryName(existing);
                if (string.IsNullOrEmpty(parent)) return null;
                existing = parent;
            }
            if (!GetDiskFreeSpaceEx(existing.EndsWith('\\') ? existing : existing + "\\", out var free, out var total, out _)) return null;
            var root = Path.GetPathRoot(full) ?? existing;
            var info = new DiskSpace { Root = root, TotalBytes = (long)total, FreeBytes = (long)free, Storage = StorageProbe.Of(root) };
            if (!root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                try
                {
                    var drive = new DriveInfo(root);
                    info.DriveType = drive.DriveType.ToString();
                    info.Label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? null : drive.VolumeLabel;
                    info.Format = drive.DriveFormat;
                }
                catch (Exception) { /* label is extra */ }
            }
            else info.DriveType = "Network";
            return info;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>All ready disks; network and cloud disks that do not answer within <paramref name="wait"/> are left out.</summary>
    public static List<DiskSpace> AllReady(TimeSpan wait)
    {
        var checks = DriveInfo.GetDrives()
            .Select(d => Task.Run(() => { try { return d.IsReady ? For(d.RootDirectory.FullName) : null; } catch { return null; } }))
            .ToList();
        Task.WaitAll(checks.Cast<Task>().ToArray(), wait);
        return checks.Where(c => c.IsCompletedSuccessfully && c.Result is not null).Select(c => c.Result!).ToList();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong freeForCaller, out ulong total, out ulong totalFree);
}

/// <summary>How long a step of a run took.</summary>
public sealed class PhaseTime
{
    public ProgressPhase Phase { get; set; }
    public double Seconds { get; set; }
}

/// <summary>A file or a folder with its size, for "the biggest ones".</summary>
public sealed class SizeItem
{
    public string Path { get; set; } = "";
    public long Bytes { get; set; }
    public int Files { get; set; }
}

/// <summary>Everything measured about one run (0.4.0), for the "Statistics" window. Null in older history.</summary>
public sealed class RunStats
{
    /// <summary>"schedule", "started by hand from LAPTOP", ...</summary>
    public string? TriggeredBy { get; set; }

    public int SourceFiles { get; set; }
    public long SourceBytes { get; set; }

    /// <summary>Size of the archive written in this run (archive methods).</summary>
    public long? ArchiveBytes { get; set; }

    public List<PhaseTime> Phases { get; set; } = new();

    public int Cores { get; set; }

    /// <summary>The whole computer, percent.</summary>
    public double MachineCpuAvg { get; set; }
    public double MachineCpuMax { get; set; }

    /// <summary>MaxaBackup and 7-Zip together, percent of the whole computer.</summary>
    public double TaskCpuAvg { get; set; }
    public double TaskCpuMax { get; set; }
    public double TaskCpuSeconds { get; set; }

    /// <summary>Memory of MaxaBackup and 7-Zip together, the highest seen.</summary>
    public long TaskMemoryMaxBytes { get; set; }
    public long MachineMemoryTotalBytes { get; set; }

    /// <summary>Memory in use on the whole computer, percent, the highest seen.</summary>
    public int MachineMemoryLoadMax { get; set; }

    /// <summary>Read and written by MaxaBackup and 7-Zip (disk and network).</summary>
    public long TaskReadBytes { get; set; }
    public long TaskWriteBytes { get; set; }

    public DiskSpace? DestinationBefore { get; set; }
    public DiskSpace? DestinationAfter { get; set; }

    public List<SizeItem> LargestFiles { get; set; } = new();
    public List<SizeItem> LargestFolders { get; set; } = new();

    /// <summary>Totals and the biggest files and folders of a scan.</summary>
    public void FromScan(ScanResult scan, int top = 10)
    {
        SourceFiles = scan.Files.Count;
        SourceBytes = scan.Files.Values.Sum(f => f.Length);
        LargestFiles = scan.Files.Values.OrderByDescending(f => f.Length).Take(top)
            .Select(f => new SizeItem { Path = f.FullPath, Bytes = f.Length, Files = 1 }).ToList();
        LargestFolders = FolderSizes(scan, top);
    }

    /// <summary>The biggest folders one and two levels under each source ("Accounting/2025").</summary>
    internal static List<SizeItem> FolderSizes(ScanResult scan, int top)
    {
        var sizes = new Dictionary<string, SizeItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in scan.Files.Values)
        {
            var parts = f.RelativePath.Split('/');
            for (var depth = 2; depth <= Math.Min(3, parts.Length - 1); depth++)
            {
                var key = string.Join('/', parts.Take(depth));
                if (!sizes.TryGetValue(key, out var item)) sizes[key] = item = new SizeItem { Path = key };
                item.Bytes += f.Length;
                item.Files++;
            }
        }
        return sizes.Values.OrderByDescending(s => s.Bytes).Take(top).ToList();
    }
}

/// <summary>Size of a task's folders before it is saved (the new-task steps, 0.4.0).</summary>
public static class SourceMeasure
{
    /// <returns>The numbers, and true when the time ran out (then they are what was found so far).</returns>
    public static (RunStats Stats, bool Incomplete) Run(BackupJob job, TimeSpan limit)
    {
        var stats = new RunStats();
        var progress = new RunProgress();
        using var cts = new CancellationTokenSource(limit);
        try
        {
            var scan = FileScanner.Scan(job.Sources, new ExclusionMatcher(job.Exclusions), cts.Token, progress);
            stats.FromScan(scan);
            return (stats, false);
        }
        catch (OperationCanceledException)
        {
            var p = progress.Snapshot();
            stats.SourceFiles = p.FilesDone;
            stats.SourceBytes = p.BytesDone;
            return (stats, true);
        }
    }
}

/// <summary>
/// The 7-Zip processes of the running backups: started and ended ones, so a run can count their
/// processor time, memory and disk work (they end before the run reads them).
/// </summary>
public static class ProcessWatch
{
    private static readonly ConcurrentDictionary<int, Process> Live = new();
    private static readonly object TotalsLock = new();
    private static ProcessUsage _ended;

    internal static ProcessUsage EndedTotals { get { lock (TotalsLock) return _ended; } }

    internal static IEnumerable<Process> LiveProcesses => Live.Values;

    public static void Started(Process p)
    {
        try { Live[p.Id] = p; } catch (InvalidOperationException) { }
    }

    /// <summary>Stops all threads of a 7-Zip (pause, 0.5.0). A process that has just ended needs nothing.</summary>
    internal static void Suspend(Process p)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { if (!p.HasExited) Native.NtSuspendProcess(p.Handle); } catch (Exception) { /* just ended */ }
    }

    internal static void Resume(Process p)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { if (!p.HasExited) Native.NtResumeProcess(p.Handle); } catch (Exception) { /* just ended */ }
    }

    /// <summary>Call after the process exited and before it is disposed.</summary>
    public static void Ended(Process p)
    {
        try
        {
            Live.TryRemove(p.Id, out _);
            var u = ProcessUsage.Of(p);
            lock (TotalsLock) _ended = _ended.Add(u);
        }
        catch (Exception) { /* statistics never break a backup */ }
    }
}

/// <summary>Processor time, peak memory and bytes read and written of a process.</summary>
internal readonly record struct ProcessUsage(double CpuSeconds, long PeakMemory, long ReadBytes, long WriteBytes)
{
    public ProcessUsage Add(ProcessUsage o) => new(CpuSeconds + o.CpuSeconds, Math.Max(PeakMemory, o.PeakMemory), ReadBytes + o.ReadBytes, WriteBytes + o.WriteBytes);

    public static ProcessUsage Of(Process p)
    {
        if (!OperatingSystem.IsWindows()) return default;
        var handle = p.Handle;
        double cpu = 0;
        if (Native.GetProcessTimes(handle, out _, out _, out var kernel, out var user)) cpu = (kernel + user) / 1e7;
        long peak = 0;
        var mem = new Native.PROCESS_MEMORY_COUNTERS { cb = (uint)Marshal.SizeOf<Native.PROCESS_MEMORY_COUNTERS>() };
        if (Native.GetProcessMemoryInfo(handle, ref mem, mem.cb)) peak = (long)mem.PeakWorkingSetSize;
        long read = 0, write = 0;
        if (Native.GetProcessIoCounters(handle, out var io)) { read = (long)io.ReadTransferCount; write = (long)io.WriteTransferCount; }
        return new ProcessUsage(cpu, peak, read, write);
    }
}

/// <summary>
/// Watches the computer while a run goes on (every 2 seconds): processor and memory of the whole
/// computer and of MaxaBackup with its 7-Zip. Windows only; elsewhere it measures nothing.
/// </summary>
public sealed class RunMonitor : IDisposable
{
    private readonly Thread? _thread;
    private readonly ManualResetEventSlim _stop = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ProcessUsage _endedAtStart;
    private readonly ProcessUsage _ownAtStart;
    private readonly int _cores = Environment.ProcessorCount;
    private readonly object _lock = new();

    private double _machineSum, _machineMax, _taskMax;
    private int _samples, _memoryLoadMax;
    private long _memoryMax, _memoryTotal;

    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(2);

    public RunMonitor()
    {
        if (!OperatingSystem.IsWindows()) return;
        _endedAtStart = ProcessWatch.EndedTotals;
        _ownAtStart = Own();
        _thread = new Thread(Sample) { IsBackground = true, Name = "run monitor", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    private static ProcessUsage Own()
    {
        using var me = Process.GetCurrentProcess();
        return ProcessUsage.Of(me);
    }

    private double TaskCpuNow()
    {
        var cpu = Own().CpuSeconds - _ownAtStart.CpuSeconds + ProcessWatch.EndedTotals.CpuSeconds - _endedAtStart.CpuSeconds;
        foreach (var p in ProcessWatch.LiveProcesses)
        {
            try { cpu += ProcessUsage.Of(p).CpuSeconds; } catch (Exception) { /* just ended */ }
        }
        return cpu;
    }

    private long TaskMemoryNow()
    {
        long mem;
        using (var me = Process.GetCurrentProcess()) mem = me.WorkingSet64;
        foreach (var p in ProcessWatch.LiveProcesses)
        {
            try { p.Refresh(); mem += p.WorkingSet64; } catch (Exception) { /* just ended */ }
        }
        return mem;
    }

    private void Sample()
    {
        Native.GetSystemTimes(out var idle0, out var kernel0, out var user0);
        var lastCpu = TaskCpuNow();
        var lastTime = _clock.Elapsed.TotalSeconds;
        while (!_stop.Wait(Interval))
        {
            try
            {
                Native.GetSystemTimes(out var idle, out var kernel, out var user);
                var busy = (kernel - kernel0) + (user - user0) - (idle - idle0); // kernel time includes idle
                var all = (kernel - kernel0) + (user - user0);
                var machine = all > 0 ? 100.0 * busy / all : 0;
                (idle0, kernel0, user0) = (idle, kernel, user);

                var cpu = TaskCpuNow();
                var now = _clock.Elapsed.TotalSeconds;
                var task = now > lastTime ? 100.0 * (cpu - lastCpu) / ((now - lastTime) * _cores) : 0;
                (lastCpu, lastTime) = (cpu, now);

                var memory = TaskMemoryNow();
                var status = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
                Native.GlobalMemoryStatusEx(ref status);
                lock (_lock)
                {
                    _samples++;
                    _machineSum += machine;
                    _machineMax = Math.Max(_machineMax, machine);
                    _taskMax = Math.Max(_taskMax, Math.Clamp(task, 0, 100));
                    _memoryMax = Math.Max(_memoryMax, memory);
                    _memoryLoadMax = Math.Max(_memoryLoadMax, (int)status.dwMemoryLoad);
                    _memoryTotal = (long)status.ullTotalPhys;
                }
            }
            catch (Exception) { /* statistics never break a backup */ }
        }
    }

    /// <summary>Stops watching and writes what was measured.</summary>
    public void Finish(RunStats stats)
    {
        Dispose();
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var seconds = Math.Max(0.001, _clock.Elapsed.TotalSeconds);
            var own = Own();
            var ended = ProcessWatch.EndedTotals;
            var cpu = own.CpuSeconds - _ownAtStart.CpuSeconds + ended.CpuSeconds - _endedAtStart.CpuSeconds;
            stats.Cores = _cores;
            stats.TaskCpuSeconds = Math.Round(cpu, 1);
            stats.TaskCpuAvg = Math.Round(Math.Clamp(100.0 * cpu / (seconds * _cores), 0, 100), 1);
            stats.TaskReadBytes = own.ReadBytes - _ownAtStart.ReadBytes + ended.ReadBytes - _endedAtStart.ReadBytes;
            stats.TaskWriteBytes = own.WriteBytes - _ownAtStart.WriteBytes + ended.WriteBytes - _endedAtStart.WriteBytes;
            lock (_lock)
            {
                stats.MachineCpuAvg = _samples > 0 ? Math.Round(_machineSum / _samples, 1) : 0;
                stats.MachineCpuMax = Math.Round(_machineMax, 1);
                stats.TaskCpuMax = Math.Round(Math.Max(_taskMax, stats.TaskCpuAvg), 1);
                // A short run may end before the first sample: then the memory of MaxaBackup now.
                stats.TaskMemoryMaxBytes = _memoryMax > 0 ? _memoryMax : TaskMemoryNow();
                stats.MachineMemoryLoadMax = _memoryLoadMax;
                stats.MachineMemoryTotalBytes = _memoryTotal;
            }
            if (stats.MachineMemoryTotalBytes == 0)
            {
                var status = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
                if (Native.GlobalMemoryStatusEx(ref status))
                {
                    stats.MachineMemoryTotalBytes = (long)status.ullTotalPhys;
                    stats.MachineMemoryLoadMax = Math.Max(stats.MachineMemoryLoadMax, (int)status.dwMemoryLoad);
                }
            }
        }
        catch (Exception) { /* statistics never break a backup */ }
    }

    public void Dispose()
    {
        if (_stop.IsSet) return;
        _stop.Set();
        _thread?.Join(TimeSpan.FromSeconds(5));
    }
}

internal static class Native
{
    [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    [DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr process);

    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    public static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    public static extern bool GetProcessIoCounters(IntPtr process, out IO_COUNTERS counters);

    [DllImport("psapi.dll")]
    public static extern bool GetProcessMemoryInfo(IntPtr process, ref PROCESS_MEMORY_COUNTERS counters, uint size);

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_MEMORY_COUNTERS
    {
        public uint cb, PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
    }
}
