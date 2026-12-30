using MaxaBackup.Core.Model;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

/// <summary>
/// Empty files (0 bytes), 7-Zip lists them with "CRC = " (no value),
/// and every archive with an empty file was refused as "the archived file does not match the source".
/// </summary>
public class EmptyFilesTests
{
    private static TargetRunResult Run(BackupJob job, TargetOperation op = TargetOperation.Backup) =>
        new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0], op);

    [Theory]
    [InlineData(BackupMethod.FullArchive)]
    [InlineData(BackupMethod.DifferentialArchive)]
    [InlineData(BackupMethod.IncrementalArchive)]
    [InlineData(BackupMethod.Mirror)]
    public void EmptyFilesAreBackedUpCheckedAndRestored(BackupMethod method)
    {
        if (method != BackupMethod.Mirror && !SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        var empty = box.Write("html/IMPORT_SKLAD_opisanie.TXT", "x");
        File.WriteAllBytes(empty, Array.Empty<byte>());
        var emptyCyr = box.Write("html/празен.txt", "x");
        File.WriteAllBytes(emptyCyr, Array.Empty<byte>());
        box.Write("html/full.txt", "full");
        var job = box.Job(method);

        var first = Run(job);
        Assert.True(first.Status == RunStatus.Success, string.Join(" | ", first.Errors));
        Assert.Equal(3, first.FilesCopied);

        box.Write("html/full.txt", "full, changed");
        var second = Run(job);
        Assert.True(second.Status == RunStatus.Success, string.Join(" | ", second.Errors));

        var verify = Run(job, TargetOperation.Verify);
        Assert.True(verify.Status == RunStatus.Success, string.Join(" | ", verify.Errors));

        var service = new RestoreService(new AppSettings());
        var point = service.ListPoints(job.Targets[0], box.JobFolder).First();
        var output = Path.Combine(box.Root, "restored");
        var restored = service.Restore(job, job.Targets[0], box.JobFolder, point, output, null, default);
        Assert.True(restored.Status == RunStatus.Success, string.Join(" | ", restored.Errors));
        Assert.Equal(0, new FileInfo(Path.Combine(output, "Data", "html", "IMPORT_SKLAD_opisanie.TXT")).Length);
        Assert.Equal(0, new FileInfo(Path.Combine(output, "Data", "html", "празен.txt")).Length);
    }
}
