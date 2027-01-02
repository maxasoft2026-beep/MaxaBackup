using System.Runtime;

namespace MaxaBackup.Core.Infrastructure;

/// <summary>
/// Gives the memory of a finished run back to Windows (0.8.2). The lists of a run with hundreds of thousands of
/// files take over a gigabyte, and .NET collects only when something new is asked for: a service that waits for the
/// next night kept all of it. Called between runs, when a short stop of the service is not noticed.
/// </summary>
public static class MemoryRelease
{
    public static void AfterRun()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
}
