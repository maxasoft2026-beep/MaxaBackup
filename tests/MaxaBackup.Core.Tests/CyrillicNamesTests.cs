using MaxaBackup.Core.Model;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

/// <summary>
/// File and folder names in Cyrillic (0.2.6). 7-Zip writes its listing in the console code page
/// (866 on a Bulgarian Windows) unless told to use UTF-8: the names came back broken and every
/// archive with Cyrillic names was refused as "missing in the archive".
/// </summary>
public class CyrillicNamesTests
{
    private static TargetRunResult Run(BackupJob job, TargetOperation op = TargetOperation.Backup) =>
        new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0], op);

    [Theory]
    [InlineData(BackupMethod.FullArchive)]
    [InlineData(BackupMethod.DifferentialArchive)]
    [InlineData(BackupMethod.IncrementalArchive)]
    [InlineData(BackupMethod.Mirror)]
    public void BackupCheckAndRestoreWithCyrillicNames(BackupMethod method)
    {
        if (method != BackupMethod.Mirror && !SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        box.Write("html/описание_импорт_фактури_аналитично.txt", "описание");
        box.Write("html/IMPORT_SKLAD_opisanie.TXT", "sklad");
        box.Write("Фактури 2026/Декември/фактура №15 (копие).txt", "фактура 15");
        box.Write("Ёжик_ъгъл_ѝ.txt", "редки букви");
        var job = box.Job(method);

        var first = Run(job);
        Assert.True(first.Status == RunStatus.Success, string.Join(" | ", first.Errors));
        Assert.Equal(4, first.FilesCopied);

        box.Write("Фактури 2026/Декември/фактура №15 (копие).txt", "фактура 15, поправена");
        box.Write("html/ново_описание.txt", "ново");
        var second = Run(job);
        Assert.True(second.Status == RunStatus.Success, string.Join(" | ", second.Errors));

        var verify = Run(job, TargetOperation.Verify);
        Assert.True(verify.Status == RunStatus.Success, string.Join(" | ", verify.Errors));
        var test = Run(job, TargetOperation.RestoreTest);
        Assert.True(test.Status == RunStatus.Success, string.Join(" | ", test.Errors));

        var service = new RestoreService(new AppSettings());
        var point = service.ListPoints(job.Targets[0], box.JobFolder).First(); // newest
        var output = Path.Combine(box.Root, "възстановени");
        var restored = service.Restore(job, job.Targets[0], box.JobFolder, point, output, null, default);
        Assert.True(restored.Status == RunStatus.Success, string.Join(" | ", restored.Errors));
        Assert.Equal("фактура 15, поправена", File.ReadAllText(Path.Combine(output, "Data", "Фактури 2026", "Декември", "фактура №15 (копие).txt")).Trim());
        Assert.Equal("описание", File.ReadAllText(Path.Combine(output, "Data", "html", "описание_импорт_фактури_аналитично.txt")).Trim());
        Assert.Equal("ново", File.ReadAllText(Path.Combine(output, "Data", "html", "ново_описание.txt")).Trim());
        Assert.Equal("sklad", File.ReadAllText(Path.Combine(output, "Data", "html", "IMPORT_SKLAD_opisanie.TXT")).Trim());
    }

    [Fact]
    public void SourceFolderWithACyrillicName()
    {
        if (!SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        var source = Path.Combine(box.Root, "src", "Счетоводство");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "отчет.txt"), "отчет");
        var job = box.Job(BackupMethod.FullArchive);
        job.Sources.Clear();
        job.Sources.Add(source);

        var r = Run(job);
        Assert.True(r.Status == RunStatus.Success, string.Join(" | ", r.Errors));
        Assert.Equal(1, r.FilesCopied);
    }
}
