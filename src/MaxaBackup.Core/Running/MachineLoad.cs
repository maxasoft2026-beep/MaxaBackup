using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace MaxaBackup.Core.Running;

/// <summary>Processor and memory of the whole computer now (0.5.0), for the gauges of the start screen.</summary>
public sealed class MachineLoad
{
    public double CpuPercent { get; set; }
    public long MemoryUsedBytes { get; set; }
    public long MemoryTotalBytes { get; set; }

    [JsonIgnore]
    public double MemoryPercent => MemoryTotalBytes > 0 ? Math.Clamp(100.0 * MemoryUsedBytes / MemoryTotalBytes, 0, 100) : 0;
}

/// <summary>
/// Measures the load only when somebody asks: the processor between two questions. No thread of its own,
/// so a computer nobody looks at does no extra work.
/// </summary>
public sealed class LoadMeter
{
    private static readonly TimeSpan Shortest = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Stale = TimeSpan.FromSeconds(10);

    private readonly object _lock = new();
    private long _idle, _kernel, _user;
    private long _at;
    private MachineLoad? _last;

    /// <summary>Null where it cannot be measured. The first question after a pause takes about 0.3 seconds.</summary>
    public MachineLoad? Read()
    {
        if (!OperatingSystem.IsWindows()) return null;
        lock (_lock)
        {
            var since = _at == 0 ? TimeSpan.MaxValue : TimeSpan.FromMilliseconds(Environment.TickCount64 - _at);
            // Two windows asking at the same moment get the same answer.
            if (_last is not null && since < Shortest) return _last;
            if (since > Stale)
            {
                // Too long ago: the average since then would say nothing about now.
                if (!Baseline()) return null;
                Thread.Sleep(300);
            }
            var (idle0, kernel0, user0) = (_idle, _kernel, _user);
            if (!Baseline()) return null;
            var all = (_kernel - kernel0) + (_user - user0); // kernel time includes idle
            var busy = all - (_idle - idle0);
            var memory = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
            if (!Native.GlobalMemoryStatusEx(ref memory)) return null;
            return _last = new MachineLoad
            {
                CpuPercent = all > 0 ? Math.Round(Math.Clamp(100.0 * busy / all, 0, 100), 1) : _last?.CpuPercent ?? 0,
                MemoryTotalBytes = (long)memory.ullTotalPhys,
                MemoryUsedBytes = (long)(memory.ullTotalPhys - memory.ullAvailPhys),
            };
        }
    }

    private bool Baseline()
    {
        if (!Native.GetSystemTimes(out _idle, out _kernel, out _user)) return false;
        _at = Environment.TickCount64;
        return true;
    }
}
