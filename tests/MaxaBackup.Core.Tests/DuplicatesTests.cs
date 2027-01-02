using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Tests;

/// <summary>The list of duplicate files (0.9.0).</summary>
public sealed class DuplicatesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mb-dup-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private static IndexEntry E(long length, string sha) => new() { Length = length, Sha256 = sha };

    private static DuplicateReport Find(Dictionary<string, IndexEntry> files, long min = 1, Func<string, bool>? there = null) =>
        Duplicates.Find(IndexUtil.NewMap(files), [new SourceRoot(@"D:\Data\Work", "Work"), new SourceRoot(@"E:\Work", "Work_2")], min, (p, _) => there?.Invoke(p) ?? true, CancellationToken.None);

    [Fact]
    public void OnlyTheSameContentIsAGroup_TheBiggestFirst_WithTheRealPaths()
    {
        var r = Find(new()
        {
            ["Work/a.txt"] = E(10, "AA"), ["Work/sub/b.txt"] = E(10, "aa"), ["Work_2/c.txt"] = E(10, "AA"),
            ["Work/d.txt"] = E(10, "BB"),                                   // the same size, another content
            ["Work/x.iso"] = E(500, "CC"), ["Work_2/x.iso"] = E(500, "CC"),
            ["Work/changing1"] = E(7, ""), ["Work/changing2"] = E(7, ""),   // no fingerprint: not compared
            ["Gone/x.iso"] = E(500, "CC"),                                  // a folder that is no longer in the task
        });
        Assert.Equal(2, r.GroupCount);
        Assert.Equal(5, r.FileCount);
        Assert.Equal(500 + 20, r.ExtraBytes);
        Assert.Equal([@"D:\Data\Work\x.iso", @"E:\Work\x.iso"], r.Groups[0].Paths);
        Assert.Equal(3, r.Groups[1].Files);
        Assert.Contains(@"D:\Data\Work\sub\b.txt", r.Groups[1].Paths);
    }

    [Fact]
    public void SmallFilesAndFilesThatAreGone_AreLeftOut()
    {
        var files = new Dictionary<string, IndexEntry> { ["Work/a"] = E(10, "AA"), ["Work/b"] = E(10, "AA"), ["Work/c"] = E(900, "BB"), ["Work/d"] = E(900, "BB") };
        Assert.Equal(1, Find(files, min: 100).GroupCount);
        var r = Find(files, there: p => !p.EndsWith("d", StringComparison.Ordinal));
        Assert.Equal(10, Assert.Single(r.Groups).Bytes);
        Assert.Equal((1, 2, 10L), (r.GroupCount, r.FileCount, r.ExtraBytes));
    }

    [Fact]
    public void ALongListIsCut_ButCountedToTheEnd()
    {
        var files = new Dictionary<string, IndexEntry>();
        for (var i = 0; i < Duplicates.MaxGroups + 50; i++) { files[$"Work/a{i}"] = E(1000 + i, $"S{i}"); files[$"Work/b{i}"] = E(1000 + i, $"S{i}"); }
        for (var i = 0; i < Duplicates.MaxPaths + 7; i++) files[$"Work/many{i}"] = E(5000, "M");
        var r = Find(files);
        Assert.Equal(Duplicates.MaxGroups, r.Groups.Count);
        Assert.Equal(Duplicates.MaxGroups + 51, r.GroupCount);
        Assert.Equal(Duplicates.MaxPaths, r.Groups[0].Paths.Count);
        Assert.Equal(Duplicates.MaxPaths + 7, r.Groups[0].Files);
    }

    /// <summary>A real backup by both methods; then a file is changed and is no longer listed.</summary>
    [Theory]
    [InlineData(BackupMethod.Mirror)]
    [InlineData(BackupMethod.DifferentialArchive)]
    public void FromARealBackup(BackupMethod method)
    {
        var source = Path.Combine(_root, "Данни");
        Directory.CreateDirectory(Path.Combine(source, "Копие"));
        foreach (var f in new[] { "едно.txt", "Копие/едно.txt", "Копие/друго име.txt" }) File.WriteAllText(Path.Combine(source, f), "same");
        File.WriteAllText(Path.Combine(source, "друго.txt"), "diff");
        var job = new BackupJob { Name = "T", Sources = [source], Targets = [new BackupTarget { Name = "B", Kind = DestinationKind.LocalFolder, Path = Path.Combine(_root, "copies"), Method = method }] };
        Assert.Null(Duplicates.Of(job, new DestinationResolver(), true, CancellationToken.None));
        var run = new JobRunner(new AppSettings()).RunTarget(job, job.Targets[0]);
        Assert.True(run.Status == RunStatus.Success, string.Join("; ", run.Errors.Concat(run.Warnings)));

        var r = Duplicates.Of(job, new DestinationResolver(), true, CancellationToken.None)!;
        Assert.Equal("B", r.TargetName);
        Assert.Equal(3, Assert.Single(r.Groups).Files);
        Assert.All(r.Groups[0].Paths, p => Assert.True(File.Exists(p), p));
        Assert.Empty(Duplicates.Of(job, new DestinationResolver(), false, CancellationToken.None)!.Groups);

        File.WriteAllText(Path.Combine(source, "едно.txt"), "changed since");
        Assert.Equal(2, Assert.Single(Duplicates.Of(job, new DestinationResolver(), true, CancellationToken.None)!.Groups).Files);
    }
}
