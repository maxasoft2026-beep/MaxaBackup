using System.Text;
using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Running;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Tests;

/// <summary>Names too long for a NAS and a NAS that refuses for a moment (0.5.1).</summary>
public class NasTests
{
    private const string LongName = "Годишна_данъчна_декларация_по_чл._92_от_ЗКПО_за_2019_г._с_БАРКОД_(образец_1010)_за_данъчния_финансов_резултат_и_дължимия_годишен_корпоративен_данък";

    /// <summary>A local folder that behaves like a NAS: 255 bytes in a name.</summary>
    private sealed class LikeNas : IDestinationResolver
    {
        public OpenedDestination Open(BackupTarget target) => new(target.Path) { LimitedNames = true };
        public bool IsAvailable(BackupTarget target) => true;
    }

    private static TargetRunResult Run(BackupJob job, TargetOperation op = TargetOperation.Backup) =>
        new JobRunner(new AppSettings(), new LikeNas()).RunTarget(job, job.Targets[0], op);

    [Fact]
    public void Shorten_FitsKeepsTheExtensionAndTellsNamesApart()
    {
        var a = StoredNames.Shorten($"ФИРМА/{LongName}/{LongName}.zip");
        Assert.All(a.Split('/'), p => Assert.InRange(Encoding.UTF8.GetByteCount(p), 1, StoredNames.MaxBytes));
        Assert.StartsWith("ФИРМА/Годишна_данъчна", a);
        Assert.EndsWith(".zip", a);
        Assert.Equal(a, StoredNames.Shorten($"ФИРМА/{LongName}/{LongName}.zip"));
        Assert.Equal(a, StoredNames.Shorten(a));
        Assert.NotEqual(StoredNames.Shorten(LongName + "1.pdf"), StoredNames.Shorten(LongName + "2.pdf"));
        Assert.Equal("Папка/кратко име.pdf", StoredNames.Shorten("Папка/кратко име.pdf"));
        // A long path of short names stays as it is.
        var deep = string.Join('/', Enumerable.Repeat("папка с име", 20)) + "/a.txt";
        Assert.Equal(deep, StoredNames.Shorten(deep));
    }

    [Theory]
    [InlineData(@"\\192.168.0.20\share\x", true)]
    [InlineData(@"C:\Backup", false)]
    public void OnlyNetworkPlacesAreLimited(string root, bool limited) => Assert.Equal(limited, new OpenedDestination(root).LimitedNames);

    [Fact]
    public void LongNames_AreCopiedCheckedVersionedAndRestoredWithTheirRealNames()
    {
        using var box = new Sandbox();
        box.Write(LongName + ".pdf", "one");
        box.Write("short.txt", "short");
        var job = box.Job(BackupMethod.Mirror);

        var first = Run(job);
        Assert.Equal(RunStatus.Success, first.Status);
        Assert.Equal(2, first.FilesCopied);
        Assert.Contains(first.Messages, m => m.StartsWith("Names too long", StringComparison.Ordinal));
        string[] Copies(string folder) => Directory.GetFiles(Path.Combine(box.JobFolder, folder), "*", SearchOption.AllDirectories);
        Assert.All(Copies("current"), f => Assert.InRange(Encoding.UTF8.GetByteCount(Path.GetFileName(f)), 1, 255));

        // Nothing changed: nothing is copied again.
        Assert.Equal(0, Run(job).FilesCopied);

        box.Write(LongName + ".pdf", "two!");
        Assert.Equal(1, Run(job).FilesCopied);
        Assert.Equal(2, Copies("current").Length);
        Assert.All(Copies("_versions"), f => Assert.InRange(Encoding.UTF8.GetByteCount(Path.GetFileName(f)), 1, 255));
        Assert.Single(Copies("_versions"));

        Assert.Equal(RunStatus.Success, Run(job, TargetOperation.Verify).Status);
        Assert.Equal(RunStatus.Success, Run(job, TargetOperation.RestoreTest).Status);

        var output = Path.Combine(box.Root, "out");
        var service = new RestoreService(new AppSettings());
        var restored = service.Restore(job, job.Targets[0], box.JobFolder, service.ListPoints(job.Targets[0], box.JobFolder)[0], output, null, default);
        Assert.Equal(RunStatus.Success, restored.Status);
        Assert.Equal("two!", File.ReadAllText(Path.Combine(output, "Data", LongName + ".pdf")));

        File.Delete(Path.Combine(box.Source, LongName + ".pdf"));
        Assert.Equal(1, Run(job).FilesRemoved);
        Assert.Single(Copies("current"));
        Assert.Equal(2, Copies("_versions").Length);
    }

    [Fact]
    public async Task ARefusalForAMoment_IsTriedAgain()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "one");
        var job = box.Job(BackupMethod.Mirror);
        Run(job);
        box.Write("a.txt", "second");
        Task<TargetRunResult> run;
        using (new FileStream(Path.Combine(box.JobFolder, "current", "Data", "a.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            run = Task.Run(() => Run(job));
            await Task.Delay(800);
            Assert.False(run.IsCompleted);
        }
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((RunStatus.Success, 1), (result.Status, result.FilesCopied));
    }

    [Fact]
    public void ARefusedDate_IsNotASkippedFile()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "one");
        var job = box.Job(BackupMethod.Mirror);
        var tries = 0;
        TargetRunResult Once(Action<string, DateTime> setTime)
        {
            var result = new TargetRunResult();
            new MirrorEngine().Run(new EngineContext { Job = job, Target = job.Targets[0], JobFolder = box.JobFolder, SetTime = setTime },
                FileScanner.Scan(job.Sources, new ExclusionMatcher(job.Exclusions)), result, default);
            return result;
        }
        var first = Once((path, time) => { if (++tries < 3) throw new UnauthorizedAccessException(); File.SetLastWriteTimeUtc(path, time); });
        Assert.Equal((3, 1, 0, 0), (tries, first.FilesCopied, first.SkippedFiles.Count, first.Messages.Count));
        Assert.Equal(0, Once(File.SetLastWriteTimeUtc).FilesCopied);
    }

    [Fact]
    public void ACopyThatIsThereButNotInTheIndex_IsTakenWithoutAnOldVersion()
    {
        using var box = new Sandbox();
        box.Write("a.txt", "one");
        var job = box.Job(BackupMethod.Mirror);
        Run(job);
        File.Delete(MirrorEngine.IndexPath(box.JobFolder));
        var again = Run(job);
        Assert.Equal((RunStatus.Success, 1), (again.Status, again.FilesCopied));
        Assert.False(Directory.Exists(Path.Combine(box.JobFolder, "_versions")) && Directory.EnumerateFiles(Path.Combine(box.JobFolder, "_versions"), "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public void WhenThePlaceIsGone_OnlyAFewFilesWait()
    {
        var retry = new DestinationRetry(1, 1);
        var calls = 0;
        for (var i = 0; i < 100; i++)
            Assert.Throws<IOException>(() => retry.Do(() => { calls++; throw new IOException("gone"); }, default));
        Assert.Equal(5 * 3 + 95, calls);
        // It is back: waiting is worth it again.
        retry.Do(() => { }, default);
        calls = 0;
        Assert.Throws<IOException>(() => retry.Do(() => { calls++; throw new IOException("gone"); }, default));
        Assert.Equal(3, calls);
        // A full disk does not wait at all.
        calls = 0;
        Assert.Throws<IOException>(() => retry.Do(() => { calls++; throw new IOException("full", unchecked((int)0x80070070)); }, default));
        Assert.Equal(1, calls);
    }
}
