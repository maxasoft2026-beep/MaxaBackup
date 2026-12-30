using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Tests;

/// <summary>Statistics of a run, size of disks and of folders (0.4.0).</summary>
public class StatsTests
{
    [Fact]
    public void DiskSpace_OfAFolderThatDoesNotExistYet_IsItsDisk()
    {
        using var box = new Sandbox();
        var disk = DiskSpaceReader.For(Path.Combine(box.Root, "not", "made", "yet"));
        Assert.NotNull(disk);
        Assert.True(disk!.TotalBytes > 0);
        Assert.InRange(disk.FreeBytes, 0, disk.TotalBytes);
        Assert.Equal(Path.GetPathRoot(box.Root), disk.Root, ignoreCase: true);
        Assert.InRange(disk.UsedFraction, 0, 1);
    }

    [Fact]
    public void DiskSpace_NoPath_IsNull()
    {
        Assert.Null(DiskSpaceReader.For(null));
        Assert.Null(DiskSpaceReader.For(""));
    }

    [Fact]
    public void AllReady_HasTheSystemDisk()
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory)!;
        Assert.Contains(DiskSpaceReader.AllReady(TimeSpan.FromSeconds(3)), d => string.Equals(d.Root, system, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FromScan_CountsFilesAndFindsTheBiggest()
    {
        using var box = new Sandbox();
        box.Write("small.txt", "x");
        box.Write(@"Docs\big.txt", new string('b', 5000));
        box.Write(@"Docs\Sub\mid.txt", new string('m', 900));
        var scan = FileScanner.Scan(new[] { box.Source }, new ExclusionMatcher(new ExclusionSettings()));
        var stats = new RunStats();
        stats.FromScan(scan, top: 2);

        Assert.Equal(3, stats.SourceFiles);
        Assert.Equal(5901, stats.SourceBytes);
        Assert.Equal(2, stats.LargestFiles.Count);
        Assert.EndsWith("big.txt", stats.LargestFiles[0].Path);
        Assert.Equal(5000, stats.LargestFiles[0].Bytes);
        // The folder "Docs" holds both of its files, including the one in "Sub".
        var docs = stats.LargestFolders.First();
        Assert.EndsWith("Docs", docs.Path.TrimEnd('\\'));
        Assert.Equal(5900, docs.Bytes);
        Assert.Equal(2, docs.Files);
    }

    [Fact]
    public void PhaseTimes_AddUpAndIncludeTheRunningPhase()
    {
        var p = new RunProgress();
        p.Start("backup", "job", "target");
        p.Phase(ProgressPhase.Scanning);
        Thread.Sleep(120);
        p.Phase(ProgressPhase.Copying);
        Thread.Sleep(120);
        var phases = p.PhaseTimes();
        Assert.Contains(phases, x => x.Phase == ProgressPhase.Scanning && x.Seconds >= 0.1);
        Assert.Contains(phases, x => x.Phase == ProgressPhase.Copying && x.Seconds >= 0.1);
    }

    [Fact]
    public void Measure_TaskFolders()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "alpha");
        box.Write(@"b\c.txt", "charlie");
        var (stats, incomplete) = SourceMeasure.Run(box.Job(BackupMethod.Mirror), TimeSpan.FromSeconds(30));
        Assert.False(incomplete);
        Assert.Equal(2, stats.SourceFiles);
        Assert.Equal(12, stats.SourceBytes);
    }

    [Fact]
    public void Backup_HasStatistics()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "alpha");
        box.Write(@"Sub\b.txt", "bravo bravo");
        var job = box.Job(BackupMethod.Mirror);
        var r = new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0], TargetOperation.Backup, "schedule", CancellationToken.None);

        Assert.Equal(RunStatus.Success, r.Status);
        var s = r.Stats;
        Assert.NotNull(s);
        Assert.Equal("schedule", s!.TriggeredBy);
        Assert.Equal(2, s.SourceFiles);
        Assert.Equal(16, s.SourceBytes);
        Assert.NotEmpty(s.Phases);
        Assert.True(s.Cores > 0);
        Assert.NotNull(s.DestinationAfter);
        Assert.True(s.MachineMemoryTotalBytes > 0);
    }

    [Fact]
    public void ArchiveBackup_HasTheArchiveSize()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        box.Write("a.txt", new string('a', 20000));
        var job = box.Job(BackupMethod.FullArchive);
        var r = new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0], TargetOperation.Backup);

        Assert.Equal(RunStatus.Success, r.Status);
        Assert.NotNull(r.Stats!.ArchiveBytes);
        Assert.InRange(r.Stats.ArchiveBytes!.Value, 1, 20000); // packed smaller than the file
        Assert.Contains(r.Stats.Phases, x => x.Phase == ProgressPhase.Archiving);
    }

    [Fact]
    public void OldHistory_WithoutStatistics_StillReads()
    {
        var json = """{"JobName":"J","TargetName":"T","FilesCopied":3}""";
        var r = System.Text.Json.JsonSerializer.Deserialize<TargetRunResult>(json)!;
        Assert.Null(r.Stats);
    }
}
