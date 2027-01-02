using System.Runtime.CompilerServices;
using MaxaBackup.Core.Infrastructure;
using Xunit;

namespace MaxaBackup.Core.Tests;

/// <summary>The lists of a finished run do not stay in the memory of the waiting service (0.8.2).</summary>
public class MemoryReleaseTests
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference BigList()
    {
        var list = Enumerable.Range(0, 300_000).Select(i => $"Work/Folder {i / 100}/File {i}.pdf").ToList();
        return new WeakReference(list);
    }

    [Theory]
    [InlineData(20, 5, 64, 60, 20)]     // enough memory: every thread
    [InlineData(20, 5, 16, 15.9, 20)]
    [InlineData(20, 5, 16, 4.1, 12)]    // only what is free
    [InlineData(20, 5, 16, 0.2, 1)]     // almost nothing is free: it still works
    [InlineData(64, 5, 16, 16, 45)]     // at most 80 %
    [InlineData(20, 9, 16, 16, 8)]      // the highest level needs more for a thread
    [InlineData(4, 5, 16, 16, 4)]
    [InlineData(20, 5, 0, 0, 8)]        // not known
    public void The_archiver_takes_as_many_threads_as_the_memory_allows(int processors, int level, double totalGb, double freeGb, int threads) =>
        Assert.Equal(threads, Engines.SevenZip.Threads(processors, level, (long)(totalGb * (1L << 30)), (long)(freeGb * (1L << 30))));

    [Fact]
    public void A_finished_list_is_collected()
    {
        var list = BigList();
        MemoryRelease.AfterRun();
        Assert.False(list.IsAlive);
    }
}
