using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Tests;

/// <summary>The list of disks, memory sticks, disks that are away and reading from a snapshot (0.8.0).</summary>
public class DiskListTests
{
    private static readonly DateTime T0 = new(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);

    private static KnownDisk D(string key, string root, StorageKind kind, DiskPresence p = DiskPresence.Here) => new() { Key = key, Root = root, Kind = kind, Presence = p, TotalBytes = 100, FreeBytes = 40 };
    private static DiskScan Scan(params KnownDisk[] found) => new(found.ToList(), new() { "S-1" });

    [Fact]
    public void ANewDisk_AppearsByItself_AndWhenGone_StaysMissing()
    {
        var m = new DiskMemory();
        Assert.Single(m.Update(Scan(D("vol|1", @"C:\", StorageKind.Internal)), T0));
        Assert.Equal(2, m.Update(Scan(D("vol|1", @"C:\", StorageKind.Internal), D("vol|2", @"E:\", StorageKind.Internal)), T0.AddSeconds(10)).Count);
        var gone = m.Update(Scan(D("vol|1", @"C:\", StorageKind.Internal)), T0.AddSeconds(20)).Single(d => d.Key == "vol|2");
        Assert.Equal(DiskPresence.Missing, gone.Presence);
        Assert.Equal(T0.AddSeconds(10), gone.SeenUtc);
        // Back under another letter: the same disk, once.
        var back = m.Update(Scan(D("vol|1", @"C:\", StorageKind.Internal), D("vol|2", @"F:\", StorageKind.Internal)), T0.AddSeconds(30));
        Assert.Equal(@"F:\", Assert.Single(back, d => d.Key == "vol|2").Root);
        Assert.All(back, d => Assert.Equal(DiskPresence.Here, d.Presence));
    }

    [Theory]
    [InlineData(StorageKind.Flash)]
    [InlineData(StorageKind.External)]
    [InlineData(StorageKind.Other)]
    public void SticksAndExternalDisks_LeaveNoTrace(StorageKind kind)
    {
        var m = new DiskMemory();
        Assert.Single(m.Update(Scan(D("vol|9", @"H:\", kind)), T0));
        Assert.Empty(m.Update(Scan(), T0.AddSeconds(10)));
        Assert.Empty(m.Disks);
    }

    [Fact]
    public void OnlyAMissingDisk_CanBeDeleted_AndItStaysDeleted()
    {
        var m = new DiskMemory();
        m.Update(Scan(D("vol|2", @"E:\", StorageKind.Internal)), T0);
        Assert.False(m.Forget("vol|2"));
        m.Update(Scan(), T0.AddSeconds(10));
        Assert.True(m.Forget("vol|2"));
        Assert.Empty(m.Update(Scan(), T0.AddSeconds(20)));
    }

    [Fact]
    public void ANetworkPlace_IsMissingOnlyAfterAWhile_AndGoesWithItsTask()
    {
        var m = new DiskMemory();
        KnownDisk Nas(DiskPresence p) => D(@"net|\\nas\b", @"\\nas\b", StorageKind.Network, p);
        m.Update(Scan(Nas(DiskPresence.Here)), T0);
        Assert.Equal(DiskPresence.Here, m.Update(Scan(Nas(DiskPresence.Missing)), T0.AddSeconds(60)).Single().Presence);
        Assert.Equal(DiskPresence.Missing, m.Update(Scan(Nas(DiskPresence.Missing)), T0.AddSeconds(120)).Single().Presence);
        Assert.Empty(m.Update(Scan(), T0.AddSeconds(130)));
        // One that never answered is missing at once.
        Assert.Equal(DiskPresence.Missing, m.Update(Scan(Nas(DiskPresence.Missing)), T0.AddSeconds(140)).Single().Presence);
    }

    [Fact]
    public void AMappedDrive_IsNotMissing_WhenItsUserIsNotSignedIn()
    {
        var m = new DiskMemory();
        m.Update(Scan(D(@"map|S-1|Z|\\nas\x", @"Z:\", StorageKind.Network)), T0);
        Assert.Equal(DiskPresence.Unknown, m.Update(new DiskScan(new(), new()), T0.AddHours(1)).Single().Presence);
        Assert.Equal(DiskPresence.Missing, m.Update(Scan(), T0.AddHours(2)).Single().Presence);
    }

    [Theory]
    [InlineData(false, 11, "Samsung SSD", 1000, false, StorageKind.Internal)]
    [InlineData(false, null, "", 2000, null, StorageKind.Internal)]                // a mirror of two disks
    [InlineData(false, 7, "WD Elements", 2000, null, StorageKind.External)]
    [InlineData(true, 7, "Seagate Portable", 2000, true, StorageKind.External)]    // a disk that calls itself removable
    [InlineData(true, 7, "Generic USB", 62, null, StorageKind.Flash)]
    [InlineData(false, 7, "SanDisk Extreme", 64, null, StorageKind.Flash)]         // a stick that calls itself a disk
    [InlineData(false, 7, "Kingston DataTraveler", 256, null, StorageKind.Flash)]
    [InlineData(true, 12, "SD card", 128, null, StorageKind.Flash)]
    public void SticksAndDisks_AreToldApart(bool removable, int? bus, string model, long gb, bool? seek, StorageKind expected) =>
        Assert.Equal(expected, StorageProbe.Judge(removable, bus, model, gb * 1_000_000_000, seek));

    [Fact]
    public void ThisComputer_HasItsSystemDisk()
    {
        var scan = DiskScanner.Read(new AppSettings());
        Assert.Contains(scan.Found, d => d.Root.StartsWith(Environment.SystemDirectory[..2], StringComparison.OrdinalIgnoreCase) && d.Kind == StorageKind.Internal && d.TotalBytes > 0);
        Assert.Equal(@"\\nas\share", DiskScanner.Share(@"\\nas\share\a\b"));
        Assert.Null(DiskScanner.Share(@"E:\x"));
    }

    [Fact]
    public void ADiskThatIsAway_IsWrittenDownOncePerPlannedRun()
    {
        var s = new Schedule { Kind = ScheduleKind.Daily, Time = "21:00" };
        var skipped = new DateTime(2026, 12, 28, 21, 0, 30);
        Assert.False(ScheduleCalculator.AlreadySkipped(s, null, skipped, false));
        Assert.True(ScheduleCalculator.AlreadySkipped(s, skipped, skipped.AddSeconds(30), false));
        Assert.False(ScheduleCalculator.AlreadySkipped(s, skipped, skipped.AddHours(3), true));   // connected: it runs now
        Assert.False(ScheduleCalculator.AlreadySkipped(s, skipped, skipped.AddDays(1), false));   // the next evening
    }

    /// <summary>The "snapshot" is another folder with the same files, one of them already changed in the real one.</summary>
    [Theory]
    [InlineData(BackupMethod.Mirror)]
    [InlineData(BackupMethod.FullArchive)]
    public void FromASnapshot_TheOldContentIsTaken_WithTheRealNames(BackupMethod method)
    {
        var root = Directory.CreateTempSubdirectory("mb-snap-").FullName;
        try
        {
            string real = Path.Combine(root, "real"), copy = Path.Combine(root, "snap"), rest = real[3..];
            Directory.CreateDirectory(Path.Combine(real, "sub"));
            Directory.CreateDirectory(Path.Combine(copy, rest, "sub"));
            File.WriteAllText(Path.Combine(copy, rest, "sub", "a.txt"), "then");
            File.WriteAllText(Path.Combine(real, "sub", "a.txt"), "changed later");
            using var open = new FileStream(Path.Combine(real, "sub", "a.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var target = new BackupTarget { Path = Path.Combine(root, "to"), Method = method };
            var job = new BackupJob { Name = "J", Sources = { real }, Targets = { target } };
            var runner = new JobRunner(new AppSettings(), snapshots: _ => new Snapshot(new Dictionary<string, string> { [real[..3]] = copy }));
            var r = runner.RunTarget(job, target);
            Assert.True(r.Status == RunStatus.Success, string.Join("; ", r.Errors.Concat(r.Warnings).Concat(r.SkippedFiles)));
            Assert.Equal(1, r.FilesCopied);
            Assert.StartsWith(real, r.Stats!.LargestFiles.Single().Path);
            var point = new Restore.RestoreService(new AppSettings()).ListPoints(target, JobRunner.JobFolder(target.Path, job)).First();
            Assert.NotNull(point);
            if (method == BackupMethod.Mirror) Assert.Equal("then", File.ReadAllText(Directory.GetFiles(target.Path, "a.txt", SearchOption.AllDirectories).Single()));
            Assert.Equal(1, runner.RunTarget(job, target, TargetOperation.Verify).FilesScanned);
            // The same moment again: nothing is new.
            if (method == BackupMethod.Mirror) Assert.Equal(0, runner.RunTarget(job, target).FilesCopied);
        }
        finally { Directory.Delete(root, true); }
    }
}
