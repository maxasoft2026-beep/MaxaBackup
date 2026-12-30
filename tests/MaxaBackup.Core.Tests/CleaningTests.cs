using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

/// <summary>Empty folders of the copies are removed without walking the whole tree (0.6.2).</summary>
public class CleaningTests
{
    [Fact]
    public void FoldersThatBecameEmpty_AreRemoved_AndNoOthersAreLookedAt()
    {
        using var box = new Sandbox();
        box.Write("keep/a.txt", "a");
        box.Write("gone/one/deep/b.txt", "b");
        box.Write("gone/two/c.txt", "c");
        box.Write("half/d.txt", "d");
        box.Write("half/sub/e.txt", "e");
        var job = box.Job(BackupMethod.Mirror);
        new JobRunner(new AppSettings()).RunJob(job);
        var data = Path.Combine(box.JobFolder, "current", "Data");
        // An empty folder nobody touched in this run shows that the tree is not walked.
        Directory.CreateDirectory(Path.Combine(data, "keep", "untouched"));

        Directory.Delete(Path.Combine(box.Source, "gone"), true);
        File.Delete(Path.Combine(box.Source, "half", "sub", "e.txt"));
        var result = new JobRunner(new AppSettings()).RunJob(job).Single();

        Assert.Equal((RunStatus.Success, 3), (result.Status, result.FilesRemoved));
        Assert.False(Directory.Exists(Path.Combine(data, "gone")));
        Assert.False(Directory.Exists(Path.Combine(data, "half", "sub")));
        Assert.True(File.Exists(Path.Combine(data, "half", "d.txt")));
        Assert.True(Directory.Exists(Path.Combine(data, "keep", "untouched")));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(box.JobFolder, "_versions"), "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void TheRootAndFoldersOutsideStay()
    {
        using var box = new Sandbox();
        var root = Path.Combine(box.Root, "r");
        var inside = Directory.CreateDirectory(Path.Combine(root, "x", "y")).FullName;
        var beside = Directory.CreateDirectory(Path.Combine(box.Root, "r2", "z")).FullName;
        VersionStore.RemoveEmptyParents(root, new[] { Path.Combine(inside, "f.txt"), Path.Combine(beside, "f.txt") });
        Assert.True(Directory.Exists(root));
        Assert.Empty(Directory.GetDirectories(root));
        Assert.True(Directory.Exists(beside));
    }
}
