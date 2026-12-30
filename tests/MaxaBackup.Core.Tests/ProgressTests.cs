using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

/// <summary>Progress in the window and "New folder" (0.2.5).</summary>
public class ProgressTests
{
    [Theory]
    [InlineData("  0%", 0, null, null)]
    [InlineData(" 45% + f1.bin               ", 45, null, "f1.bin")]
    [InlineData(" 67% 2 + Docs\\f3.bin   ", 67, 2, "Docs\\f3.bin")]
    [InlineData("100% 12 T Data\\a b.txt", 100, 12, "Data\\a b.txt")]
    [InlineData("  8% 3", 8, 3, null)]
    public void SevenZipProgressIsRead(string piece, int percent, int? files, string? current)
    {
        var p = SevenZip.ParseProgress(piece);
        Assert.NotNull(p);
        Assert.Equal(percent, p!.Value.Percent);
        Assert.Equal(files, p.Value.FilesDone);
        Assert.Equal(current, p.Value.Current);
    }

    [Theory]
    [InlineData("Everything is Ok")]
    [InlineData("Creating archive: C:\\x\\a.7z")]
    [InlineData("  0M Scan  C:\\Users\\")]
    [InlineData("")]
    public void OtherOutputIsNotProgress(string piece) => Assert.Null(SevenZip.ParseProgress(piece));

    [Fact]
    public void BytesOfABigFileCountWhileItIsRead()
    {
        var p = new RunProgress();
        p.Phase(ProgressPhase.Copying, 2, 300);
        p.FileBytes(50);
        Assert.Equal(50, p.Snapshot().BytesDone);
        p.Done(100);
        p.FileBytes(120);
        var s = p.Snapshot();
        Assert.Equal(1, s.FilesDone);
        Assert.Equal(220, s.BytesDone);
        Assert.Equal(220 / 300.0, s.Fraction!.Value, 3);
        p.Phase(ProgressPhase.Cleaning);
        Assert.Null(p.Snapshot().Fraction);
        Assert.Equal(0, p.Snapshot().BytesDone);
    }

    [Fact]
    public void MirrorReportsEveryStep()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "aaaa");
        box.Write("sub/b.txt", "bbbbbbbb");
        box.Write("sub/c.txt", "cc");
        var job = box.Job(BackupMethod.Mirror);
        var ended = new List<ProgressInfo>();
        var progress = new RunProgress { PhaseEnded = ended.Add };

        var result = new JobRunner(new AppSettings(), progress: progress).RunTarget(job, job.Targets[0]);

        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Equal(new[] { ProgressPhase.Starting, ProgressPhase.Scanning, ProgressPhase.Copying }, ended.Select(e => e.Phase));
        var scan = ended[1];
        Assert.Equal(3, scan.FilesDone);
        Assert.Equal(14, scan.BytesDone);
        var copy = ended[2];
        Assert.Equal((3, 3, 14L, 14L), (copy.FilesDone, copy.FilesTotal, copy.BytesDone, copy.BytesTotal));
        var last = progress.Snapshot();
        Assert.Equal(ProgressPhase.Cleaning, last.Phase);
        Assert.Equal("Backup", last.Operation);
        Assert.Equal("Test job", last.JobName);

        // Second run: nothing changed, nothing to copy.
        ended.Clear();
        new JobRunner(new AppSettings(), progress: progress).RunTarget(job, job.Targets[0]);
        Assert.Equal(0, ended.Single(e => e.Phase == ProgressPhase.Copying).FilesTotal);
    }

    [Fact]
    public void ArchiveReportsSevenZipPercent()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        // Big enough for 7-Zip to report progress on the way.
        var data = new byte[24 * 1024 * 1024];
        new Random(5).NextBytes(data);
        Directory.CreateDirectory(box.Source);
        File.WriteAllBytes(Path.Combine(box.Source, "big.bin"), data);
        box.Write("small.txt", "small");
        var job = box.Job(BackupMethod.FullArchive);
        var ended = new List<ProgressInfo>();
        var progress = new RunProgress { PhaseEnded = ended.Add };

        var result = new JobRunner(new AppSettings(), progress: progress).RunTarget(job, job.Targets[0]);

        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Equal(new[] { ProgressPhase.Starting, ProgressPhase.Scanning, ProgressPhase.Reading, ProgressPhase.Archiving, ProgressPhase.Testing },
            ended.Select(e => e.Phase));
        var reading = ended[2];
        Assert.Equal((2, data.Length + 5L), (reading.FilesDone, reading.BytesDone));
        var archiving = ended[3];
        Assert.NotNull(archiving.Percent);
        Assert.True(archiving.Percent > 0, "7-Zip should report a percent while packing");
        Assert.Equal(ProgressPhase.Checking, progress.Snapshot().Phase);
    }

    [Fact]
    public void NewFolderIsCreated()
    {
        using var box = new Sandbox();
        var made = FolderOps.CreateChild(box.Destination, "Нова папка");
        Assert.True(Directory.Exists(made));
        Assert.Equal(Path.Combine(box.Destination, "Нова папка"), made);
        // The same name again: refused, nothing is overwritten.
        Assert.Throws<InvalidOperationException>(() => FolderOps.CreateChild(box.Destination, "нова папка"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData("name.")]
    [InlineData(" name")]
    [InlineData("what?")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    public void BadFolderNamesAreRefused(string name)
    {
        Assert.NotNull(FolderOps.CheckName(name));
        using var box = new Sandbox();
        Assert.Throws<InvalidOperationException>(() => FolderOps.CreateChild(box.Destination, name));
    }

    [Fact]
    public void NewFolderNeedsAnExistingFullParent()
    {
        using var box = new Sandbox();
        Assert.Throws<InvalidOperationException>(() => FolderOps.CreateChild("relative\\path", "x"));
        Assert.Throws<InvalidOperationException>(() => FolderOps.CreateChild(null, "x"));
        Assert.Throws<InvalidOperationException>(() => FolderOps.CreateChild(Path.Combine(box.Root, "missing"), "x"));
        Assert.False(Directory.Exists(Path.Combine(box.Root, "missing")));
    }
}
