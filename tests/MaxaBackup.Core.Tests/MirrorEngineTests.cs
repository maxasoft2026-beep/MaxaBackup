using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

public class MirrorEngineTests
{
    private static TargetRunResult Run(Sandbox box, BackupJob job, TargetOperation op = TargetOperation.Backup) =>
        new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0], op);

    [Fact]
    public void FirstRunCopiesEverything_SecondRunCopiesNothing()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "alpha");
        box.Write("sub/b.txt", "bravo");
        var job = box.Job(BackupMethod.Mirror);

        var first = Run(box, job);
        Assert.Equal(RunStatus.Success, first.Status);
        Assert.Equal(2, first.FilesCopied);
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(box.JobFolder, "current", "Data", "a.txt")));
        Assert.Equal("bravo", File.ReadAllText(Path.Combine(box.JobFolder, "current", "Data", "sub", "b.txt")));

        var second = Run(box, job);
        Assert.Equal(RunStatus.Success, second.Status);
        Assert.Equal(0, second.FilesCopied);
        Assert.Equal(2, second.FilesUnchanged);
    }

    [Fact]
    public void SameDisk_IsAMessage_NotAWarning()
    {
        if (!OperatingSystem.IsWindows()) return; // drive letters only
        using var box = new Sandbox();
        box.Write("a.txt", "alpha");
        var job = box.Job(BackupMethod.Mirror);

        var r = Run(box, job);
        Assert.Equal(RunStatus.Success, r.Status);
        Assert.Contains(r.Messages, m => m.Contains("same disk"));
    }

    [Fact]
    public void ChangedFileIsCopied_OldVersionGoesToVersions()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "v1");
        box.Write("b.txt", "unchanged");
        var job = box.Job(BackupMethod.Mirror);
        Run(box, job);

        box.Write("a.txt", "v2");
        var r = Run(box, job);

        Assert.Equal(1, r.FilesCopied);
        Assert.Equal(1, r.FilesUnchanged);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(box.JobFolder, "current", "Data", "a.txt")));
        var versions = VersionStore.Enumerate(Path.Combine(box.JobFolder, "_versions")).ToList();
        var old = Assert.Single(versions);
        Assert.Equal("Data/a.txt", old.RelativePath);
        Assert.False(old.IsDeleted);
        Assert.Equal("v1", File.ReadAllText(old.FullPath));
    }

    [Fact]
    public void DeletedFileIsKeptInVersions_NotDeleted()
    {
        using var box = new Sandbox();
        var path = box.Write("gone.txt", "keep me");
        var job = box.Job(BackupMethod.Mirror);
        Run(box, job);

        File.Delete(path);
        var r = Run(box, job);

        Assert.Equal(1, r.FilesRemoved);
        Assert.False(File.Exists(Path.Combine(box.JobFolder, "current", "Data", "gone.txt")));
        var v = Assert.Single(VersionStore.Enumerate(Path.Combine(box.JobFolder, "_versions")));
        Assert.True(v.IsDeleted);
        Assert.Equal("keep me", File.ReadAllText(v.FullPath));
    }

    [Fact]
    public void OnlyTheChosenNumberOfVersionsIsKept()
    {
        using var box = new Sandbox();
        var job = box.Job(BackupMethod.Mirror, versions: 2);
        for (var i = 1; i <= 5; i++)
        {
            box.Write("a.txt", "v" + i);
            Run(box, job);
        }
        var versions = VersionStore.Enumerate(Path.Combine(box.JobFolder, "_versions"))
            .OrderByDescending(v => v.TakenLocal).ThenByDescending(v => v.Counter).ToList();
        Assert.Equal(2, versions.Count);
        Assert.Equal(new[] { "v4", "v3" }, versions.Select(v => File.ReadAllText(v.FullPath)));
        Assert.Equal("v5", File.ReadAllText(Path.Combine(box.JobFolder, "current", "Data", "a.txt")));
    }

    [Fact]
    public void MissingSourceFolderDoesNotDeleteTheCopy()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "precious");
        var job = box.Job(BackupMethod.Mirror);
        Run(box, job);

        Directory.Delete(box.Source, recursive: true);
        var r = Run(box, job);

        Assert.Equal(RunStatus.Error, r.Status);
        Assert.Equal(0, r.FilesRemoved);
        Assert.True(File.Exists(Path.Combine(box.JobFolder, "current", "Data", "a.txt")));
    }

    [Fact]
    public void ExcludedFilesAreNotCopied()
    {
        using var box = new Sandbox();
        box.Write("report.xlsx", "data");
        box.Write("~$report.xlsx", "office lock");
        box.Write("node_modules/x.js", "junk");
        box.Write("video.mp4", "big");
        var job = box.Job(BackupMethod.Mirror);
        job.Exclusions.Patterns.Add("*.mp4");

        var r = Run(box, job);

        Assert.Equal(1, r.FilesCopied);
        Assert.True(File.Exists(Path.Combine(box.JobFolder, "current", "Data", "report.xlsx")));
    }

    [Fact]
    public void VerifyDetectsADamagedCopy()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "original");
        var job = box.Job(BackupMethod.Mirror);
        Run(box, job);

        Assert.Equal(RunStatus.Success, Run(box, job, TargetOperation.Verify).Status);

        File.WriteAllText(Path.Combine(box.JobFolder, "current", "Data", "a.txt"), "damaged!");
        var verify = Run(box, job, TargetOperation.Verify);
        Assert.Equal(RunStatus.Error, verify.Status);
        Assert.Contains(verify.Errors, e => e.Contains("damaged"));
    }

    [Fact]
    public void RestoreTestAndRestoreWork()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "one");
        box.Write("sub/b.txt", "two");
        var job = box.Job(BackupMethod.Mirror);
        Run(box, job);

        Assert.Equal(RunStatus.Success, Run(box, job, TargetOperation.RestoreTest).Status);

        var service = new RestoreService(new AppSettings());
        var point = service.ListPoints(job.Targets[0], box.JobFolder).Single();
        var output = Path.Combine(box.Root, "restored");
        var r = service.Restore(job, job.Targets[0], box.JobFolder, point, output, null, default);
        Assert.Equal(RunStatus.Success, r.Status);
        Assert.Equal("two", File.ReadAllText(Path.Combine(output, "Data", "sub", "b.txt")));
    }
}
