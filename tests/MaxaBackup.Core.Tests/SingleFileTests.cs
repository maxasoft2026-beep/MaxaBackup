using MaxaBackup.Core.Model;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Running;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Tests;

/// <summary>A single file as a source of a task, next to folders (0.9.0).</summary>
public sealed class SingleFileTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mb-one-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private string Make(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData(BackupMethod.Mirror)]
    [InlineData(BackupMethod.FullArchive)]
    [InlineData(BackupMethod.DifferentialArchive)]
    [InlineData(BackupMethod.IncrementalArchive)]
    public void OnlyTheChosenFileIsKept_AndComesBack(BackupMethod method)
    {
        // "*.tmp" is left out by the rules, but this file was chosen by itself.
        var file = Make("Данни/база.tmp", "first");
        Make("Данни/друг.txt", "not chosen");
        Make("Папка/вътре.txt", "inside");
        var job = new BackupJob { Name = "T", Sources = [file, Path.Combine(_root, "Папка")], Targets = [new BackupTarget { Name = "B", Kind = DestinationKind.LocalFolder, Path = Path.Combine(_root, "copies"), Method = method }] };
        TargetRunResult Run(TargetOperation op = TargetOperation.Backup)
        {
            var r = new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0], op);
            Assert.True(r.Status == RunStatus.Success, string.Join("; ", r.Errors.Concat(r.Warnings).Concat(r.SkippedFiles)));
            return r;
        }
        Assert.Equal(2, Run().FilesCopied);
        Run(TargetOperation.Verify);
        Run(TargetOperation.RestoreTest);
        File.WriteAllText(file, "second, longer");
        Assert.Equal(method == BackupMethod.FullArchive ? 2 : 1, Run().FilesCopied);

        var service = new RestoreService(new AppSettings());
        var folder = JobRunner.JobFolder(job.Targets[0].Path, job);
        var back = Path.Combine(_root, "back");
        var restored = service.Restore(job, job.Targets[0], folder, service.ListPoints(job.Targets[0], folder)[0], back, null, CancellationToken.None);
        Assert.Empty(restored.Errors);
        Assert.Equal("second, longer", File.ReadAllText(Path.Combine(back, "база.tmp")));
        Assert.Equal("inside", File.ReadAllText(Path.Combine(back, "Папка", "вътре.txt")));
        Assert.Equal(2, Directory.GetFiles(back, "*", SearchOption.AllDirectories).Length);

        // The file is gone: that is an error to be seen, and its copy stays.
        File.Delete(file);
        var gone = new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0]);
        Assert.Contains(gone.Errors, e => e.Contains("база.tmp", StringComparison.Ordinal));
        Assert.Equal(0, gone.FilesRemoved);
    }

    [Fact]
    public void TwoFilesWithTheSameName_KeepTheirExtension()
    {
        var roots = FileScanner.ResolveRoots([Make("a/mail.pst", "1"), Make("b/mail.pst", "2")]);
        Assert.Equal(["mail.pst", "mail_2.pst"], roots.Select(r => r.Name));
        Assert.All(roots, r => Assert.True(r.IsFile));
    }
}
