using System.Text.Json;
using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Hashing;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

/// <summary>What others may have changed or broken does not lead the service astray (0.8.0).</summary>
public class HardeningTests
{
    private static TargetRunResult Run(BackupJob job, TargetOperation op = TargetOperation.Backup) =>
        new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0], op);

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("Data/../../outside.txt")]
    [InlineData(@"Data\..\..\outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData(@"\\server\share\x")]
    [InlineData("C:/outside.txt")]
    [InlineData("")]
    public void NamesThatLeadOutAreRefused(string name) => Assert.Throws<InvalidDataException>(() => IndexUtil.RequireInside(new[] { "Data/a.txt", name }));

    [Fact]
    public void UsualNamesAreAccepted() => IndexUtil.RequireInside(new[] { "Data/a..b.txt", "Data/...x", "Папка/.hidden/име (1).txt", "C/Users/x" });

    [Fact]
    public void AChangedListOfTheMirrorMovesAndRestoresNothingOutside()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "a");
        var job = box.Job(BackupMethod.Mirror);
        Assert.Equal(RunStatus.Success, Run(job).Status);
        var victim = Path.Combine(box.Root, "victim.txt");
        File.WriteAllText(victim, "mine");
        var index = MirrorEngine.LoadIndex(box.JobFolder);
        var point = new RestoreService(new AppSettings()).ListPoints(job.Targets[0], box.JobFolder)[0];
        index.Files["Data/../../../../victim.txt"] = new IndexEntry { Length = 4 };
        JsonStore.Save(MirrorEngine.IndexPath(box.JobFolder), index);

        Assert.Equal(RunStatus.Error, Run(job).Status);
        Assert.Equal("mine", File.ReadAllText(victim));
        var output = Path.Combine(box.Root, "out", "in", "here");
        var restored = new RestoreService(new AppSettings()).Restore(job, job.Targets[0], box.JobFolder, point, output, null, default);
        Assert.Equal(RunStatus.Error, restored.Status);
        Assert.Empty(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(BackupMethod.FullArchive)]
    [InlineData(BackupMethod.Mirror)]
    public void OneFileThatCannotBeWrittenDoesNotStopTheRestore(BackupMethod method)
    {
        if (method != BackupMethod.Mirror && !SevenZipAvailable.Yes) return;
        using var box = new Sandbox();
        foreach (var n in new[] { "a", "b", "c" }) box.Write(n + ".txt", n);
        var job = box.Job(method);
        Assert.Equal(RunStatus.Success, Run(job).Status);
        var output = Path.Combine(box.Root, "out");
        Directory.CreateDirectory(Path.Combine(output, "Data", "b.txt", "in the way"));
        var service = new RestoreService(new AppSettings());
        var r = service.Restore(job, job.Targets[0], box.JobFolder, service.ListPoints(job.Targets[0], box.JobFolder)[0], output, null, default);
        Assert.Single(r.Errors);
        Assert.Equal(2, r.FilesCopied);
        Assert.Equal("c", File.ReadAllText(Path.Combine(output, "Data", "c.txt")));
        Assert.Equal(new[] { "Data" }, Directory.EnumerateFileSystemEntries(output).Select(Path.GetFileName)); // no temporary folder left
    }

    [Fact]
    public void AFileChangedInsideTheArchiveIsComparedByItsCrc()
    {
        var copy = new FileFingerprint("AA", 5, 1);
        Assert.True(new IndexEntry { Sha256 = "AA", Crc32 = 9 }.Matches(copy));
        Assert.False(new IndexEntry { Sha256 = "BB", Crc32 = 5 }.Matches(copy));
        Assert.True(new IndexEntry { Crc32 = 5 }.Matches(copy));
        Assert.False(new IndexEntry { Crc32 = 6 }.Matches(copy));
    }

    [Fact]
    public void AShareIsLeftOnlyByItsLastUser()
    {
        var share = @"\\test-" + Guid.NewGuid().ToString("N") + @"\x";
        DestinationResolver.Hold(share);
        DestinationResolver.Hold(share.ToUpperInvariant());
        Assert.False(DestinationResolver.Release(share));
        Assert.True(DestinationResolver.Release(share));
    }

    [Fact]
    public void UnreadableSettingsGiveWayToTheLastGoodOnes()
    {
        using var box = new Sandbox();
        var file = Path.Combine(box.Root, "settings.json");
        var log = new List<string>();
        Assert.Empty(JsonStore.LoadWithBackup<AppSettings>(file, log.Add).Jobs); // first start: no file at all
        JsonStore.Save(file, new AppSettings { Jobs = { new BackupJob { Name = "Work" } } });
        Assert.Single(JsonStore.LoadWithBackup<AppSettings>(file, log.Add).Jobs);
        Assert.Empty(log);

        File.WriteAllBytes(file, new byte[300]); // what a power cut leaves
        Assert.Equal("Work", JsonStore.LoadWithBackup<AppSettings>(file, log.Add).Jobs.Single().Name);
        Assert.Equal(2, log.Count);
        Assert.Equal("Work", JsonStore.Load<AppSettings>(file)!.Jobs.Single().Name);
        Assert.Equal(300, new FileInfo(file + ".damaged").Length);

        File.WriteAllText(file, "{");
        File.Delete(file + ".bak");
        Assert.Throws<JsonException>(() => JsonStore.Load<AppSettings>(file));
        Assert.Empty(JsonStore.LoadWithBackup<AppSettings>(file, log.Add).Jobs);
    }
}
