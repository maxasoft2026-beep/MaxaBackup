using System.Diagnostics;
using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

/// <summary>Pause, time left and load of the computer (0.5.0).</summary>
public class PauseAndEstimateTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Target = Guid.NewGuid();

    private static ProgressInfo At(ProgressPhase phase, double elapsed, long done = 0, long total = 0) => new()
    {
        Operation = "Backup", TargetId = Target, Phase = phase, BytesDone = done, BytesTotal = total,
        StartedUtc = Now.AddSeconds(-elapsed), PhaseStartedUtc = Now.AddSeconds(-elapsed), NowUtc = Now,
    };

    private static TargetRunResult Earlier(long bytes, int daysAgo, params (ProgressPhase Phase, double Seconds)[] phases) => new()
    {
        TargetId = Target, Operation = "backup", Status = RunStatus.Success, BytesCopied = bytes, StartedUtc = Now.AddDays(-daysAgo),
        Stats = new RunStats { Phases = phases.Select(p => new PhaseTime { Phase = p.Phase, Seconds = p.Seconds }).ToList() },
    };

    private static TargetRunResult FullRun => Earlier(1000, 7, (ProgressPhase.Scanning, 5), (ProgressPhase.Reading, 20),
        (ProgressPhase.Archiving, 100), (ProgressPhase.Testing, 30), (ProgressPhase.Checking, 2));

    [Fact]
    public void Estimate_AddsTheStepsThatFollow()
    {
        // Half of the packing took 60 s: 60 more, then the test and the comparison as last time.
        var e = RunEstimate.For(At(ProgressPhase.Archiving, 60, 500, 1000), new[] { FullRun }, Now);
        Assert.True(e!.WholeRun);
        Assert.Equal(92, e.Left.TotalSeconds, 1);
    }

    [Fact]
    public void Estimate_ComparesWithTheRunOfTheSameSize()
    {
        var small = Earlier(10, 1, (ProgressPhase.Reading, 1), (ProgressPhase.Archiving, 2), (ProgressPhase.Testing, 1), (ProgressPhase.Checking, 1));
        // The newest run was a small incremental one; this one is twice the full one.
        var e = RunEstimate.For(At(ProgressPhase.Archiving, 100, 1000, 2000), new[] { small, FullRun }, Now);
        Assert.Equal(100 + 64, e!.Left.TotalSeconds, 1);
    }

    [Fact]
    public void Estimate_WithoutAnEarlierRun_IsOnlyTheStep()
    {
        var e = RunEstimate.For(At(ProgressPhase.Archiving, 60, 500, 1000), Array.Empty<TargetRunResult>(), Now);
        Assert.False(e!.WholeRun);
        Assert.Equal(60, e.Left.TotalSeconds, 1);
        // Copying is the last long step: there the step is the whole run.
        Assert.True(RunEstimate.For(At(ProgressPhase.Copying, 60, 500, 1000), Array.Empty<TargetRunResult>(), Now)!.WholeRun);
        Assert.Null(RunEstimate.For(At(ProgressPhase.Scanning, 60), Array.Empty<TargetRunResult>(), Now));
    }

    [Fact]
    public void Estimate_IgnoresFailedRunsAndOldHistory()
    {
        var failed = FullRun; failed.Status = RunStatus.Error;
        var old = FullRun; old.Stats = null;
        Assert.False(RunEstimate.For(At(ProgressPhase.Archiving, 60, 500, 1000), new[] { failed, old }, Now)!.WholeRun);
    }

    [Fact]
    public void Estimate_StandsStillDuringAPause()
    {
        var p = At(ProgressPhase.Copying, 60, 500, 1000);
        p.PausedUtc = Now;
        p.NowUtc = Now.AddHours(1);
        Assert.Equal(60, RunEstimate.For(p, Array.Empty<TargetRunResult>(), Now)!.Left.TotalSeconds, 1);
    }

    [Fact]
    public async Task Pause_StopsTheWorkAndDoesNotCountInTheTime()
    {
        var progress = new RunProgress();
        progress.Start("Backup", "job", "target");
        progress.Phase(ProgressPhase.Copying, 10, 10);
        Assert.False(progress.Resume());
        Assert.True(progress.Pause());
        Assert.False(progress.Pause());

        var work = Task.Run(() => progress.Current("a.txt"));
        await Task.Delay(1200);
        Assert.False(work.IsCompleted);
        Assert.NotNull(progress.Snapshot().PausedUtc);

        Assert.True(progress.Resume());
        await work.WaitAsync(TimeSpan.FromSeconds(5));
        var after = progress.Snapshot();
        Assert.Null(after.PausedUtc);
        Assert.InRange((DateTime.UtcNow - after.StartedUtc).TotalSeconds, 0, 0.9);
        Assert.InRange(progress.PausedTotal.TotalSeconds, 1.1, 5);
    }

    [Fact]
    public async Task Pause_EndsWhenTheServiceStops()
    {
        using var stop = new CancellationTokenSource();
        var progress = new RunProgress();
        progress.Start("Backup", "job", "target");
        var work = Task.Run(() => { using var _ = progress.Enter(stop.Token); progress.Pause(); progress.Current("a.txt"); });
        await Task.Delay(200);
        Assert.False(work.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>A real archive paused while 7-Zip packs: nothing moves, then it ends well and the archive is good.</summary>
    [Fact]
    public async Task Pause_SuspendsSevenZipAndTheArchiveIsStillGood()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        var data = new byte[40 * 1024 * 1024];
        new Random(7).NextBytes(data);
        Directory.CreateDirectory(box.Source);
        File.WriteAllBytes(Path.Combine(box.Source, "big.bin"), data);
        var job = box.Job(BackupMethod.FullArchive);
        job.Targets[0].CompressionLevel = 9;
        var progress = new RunProgress();
        var run = Task.Run(() => new JobRunner(new AppSettings(), progress: progress).RunTarget(job, job.Targets[0]));

        var clock = Stopwatch.StartNew();
        while (progress.Snapshot() is not { Phase: ProgressPhase.Archiving, Percent: > 0 } && !run.IsCompleted && clock.Elapsed.TotalSeconds < 40) await Task.Delay(10);
        Assert.Equal(ProgressPhase.Archiving, progress.Snapshot().Phase);
        Assert.True(progress.Pause());
        await Task.Delay(500); // what 7-Zip wrote before the pause still arrives
        var archive = Directory.GetFiles(box.Destination, "*.mbpart*", SearchOption.AllDirectories).Single();
        var (percent, size) = (progress.Snapshot().Percent, new FileInfo(archive).Length);
        await Task.Delay(2000);
        Assert.False(run.IsCompleted);
        Assert.Equal((percent, size), (progress.Snapshot().Percent, new FileInfo(archive).Length));

        Assert.True(progress.Resume());
        var result = await run.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Contains(result.Messages, m => m.StartsWith("Paused by hand", StringComparison.Ordinal));
        Assert.True(new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0], TargetOperation.Verify).Status == RunStatus.Success);
    }

    [Fact]
    public void Load_IsMeasured()
    {
        var load = new LoadMeter().Read();
        Assert.NotNull(load);
        Assert.InRange(load!.CpuPercent, 0, 100);
        Assert.InRange(load.MemoryUsedBytes, 1, load.MemoryTotalBytes);
    }

    [Fact]
    public void DiskPath_OfAnExternalDiskThatIsNotThere_IsUnknown()
    {
        var target = new BackupTarget { Kind = DestinationKind.ExternalDrive, Path = @"C:\Backup", VolumeSerial = "0000-0000" };
        Assert.Null(new DestinationResolver().DiskPath(target));
        target.Kind = DestinationKind.LocalFolder;
        Assert.Equal(@"C:\Backup", new DestinationResolver().DiskPath(target));
    }
}
