using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

public class ArchiveEngineTests
{
    private static TargetRunResult Run(BackupJob job, int target = 0, TargetOperation op = TargetOperation.Backup) =>
        new JobRunner(new AppSettings()).RunTarget(job, job.Targets[target], op);

    private static ArchiveManifest Manifest(TargetRunResult r) =>
        ArchiveEngine.LoadManifest(r.ArchiveFile!.EndsWith(".json") ? r.ArchiveFile[..^5] : r.ArchiveFile)!;

    [Fact]
    public void Incremental_FullThenOnlyChanges()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        box.Write("a.txt", "alpha");
        box.Write("b.txt", "bravo");
        var job = box.Job(BackupMethod.IncrementalArchive);

        var full = Run(job);
        Assert.Equal(RunStatus.Success, full.Status);
        Assert.EndsWith("_full.7z", full.ArchiveFile);
        Assert.Equal(2, full.FilesCopied);

        var none = Run(job);
        Assert.Equal(RunStatus.Success, none.Status);
        Assert.Null(none.ArchiveFile);

        box.Write("a.txt", "alpha 2");
        var incr = Run(job);
        Assert.Equal(RunStatus.Success, incr.Status);
        Assert.EndsWith("_incr.7z", incr.ArchiveFile);
        Assert.Equal(1, incr.FilesCopied);
        Assert.Equal(ArchiveKind.Incremental, Manifest(incr).Kind);
    }

    [Fact]
    public void Differential_AlwaysAgainstTheFull()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        box.Write("a.txt", "a1");
        box.Write("b.txt", "b1");
        var job = box.Job(BackupMethod.DifferentialArchive);
        Run(job);

        box.Write("a.txt", "a2");
        var d1 = Run(job);
        box.Write("b.txt", "b2");
        var d2 = Run(job);

        Assert.Equal(1, d1.FilesCopied);
        Assert.Equal(2, d2.FilesCopied); // a and b both differ from the full
        Assert.Equal(ArchiveKind.Differential, Manifest(d2).Kind);
    }

    [Fact]
    public void FullArchiveMethod_KeepsChosenNumberOfArchives()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        var job = box.Job(BackupMethod.FullArchive, versions: 2);
        for (var i = 0; i < 4; i++)
        {
            box.Write("a.txt", "v" + i);
            Assert.Equal(RunStatus.Success, Run(job).Status);
        }
        var archives = Directory.GetFiles(Path.Combine(box.JobFolder, "archives"), "*.7z");
        Assert.Equal(2, archives.Length);
    }

    [Fact]
    public void Incremental_RestoreAppliesChangesAndDeletions()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        box.Write("keep.txt", "k1");
        var gone = box.Write("gone.txt", "will be deleted");
        box.Write("sub/c.txt", "c1");
        var job = box.Job(BackupMethod.IncrementalArchive);
        Run(job);

        box.Write("keep.txt", "k2");
        File.Delete(gone);
        var incr = Run(job);
        Assert.Equal(1, incr.FilesRemoved);

        var service = new RestoreService(new AppSettings());
        var point = service.ListPoints(job.Targets[0], box.JobFolder).First(); // newest
        var output = Path.Combine(box.Root, "restored");
        var r = service.Restore(job, job.Targets[0], box.JobFolder, point, output, null, default);

        Assert.Equal(RunStatus.Success, r.Status);
        Assert.Equal("k2", File.ReadAllText(Path.Combine(output, "Data", "keep.txt")));
        Assert.Equal("c1", File.ReadAllText(Path.Combine(output, "Data", "sub", "c.txt")));
        Assert.False(File.Exists(Path.Combine(output, "Data", "gone.txt")));
    }

    [Fact]
    public void VerifyAndRestoreTestPass_DamagedArchiveFails()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        box.Write("a.txt", new string('x', 5000));
        var job = box.Job(BackupMethod.FullArchive);
        var full = Run(job);

        Assert.Equal(RunStatus.Success, Run(job, op: TargetOperation.Verify).Status);
        Assert.Equal(RunStatus.Success, Run(job, op: TargetOperation.RestoreTest).Status);

        var bytes = File.ReadAllBytes(full.ArchiveFile!);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(full.ArchiveFile!, bytes);
        Assert.Equal(RunStatus.Error, Run(job, op: TargetOperation.Verify).Status);
    }

    [Fact]
    public void PasswordProtectedArchive()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        box.Write("secret.txt", "top secret");
        var job = box.Job(BackupMethod.FullArchive);
        job.Targets[0].ArchivePasswordProtected = Infrastructure.SecretProtector.Protect("Pa55word!");

        Assert.Equal(RunStatus.Success, Run(job).Status);
        Assert.Equal(RunStatus.Success, Run(job, op: TargetOperation.RestoreTest).Status);
    }

    [Fact]
    public void OneJob_SeveralMethodsAtOnce()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        box.Write("a.txt", "alpha");
        var job = box.Job(BackupMethod.Mirror);
        job.Targets.Add(new BackupTarget
        {
            Name = "Archive", Kind = DestinationKind.LocalFolder,
            Path = Path.Combine(box.Root, "dest2"), Method = BackupMethod.IncrementalArchive,
        });

        var results = new JobRunner(new AppSettings()).RunJob(job);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(RunStatus.Success, r.Status));
        Assert.True(File.Exists(Path.Combine(box.JobFolder, "current", "Data", "a.txt")));
        Assert.Single(Directory.GetFiles(Path.Combine(box.Root, "dest2", "Test job", "archives"), "*.7z"));
    }
}
