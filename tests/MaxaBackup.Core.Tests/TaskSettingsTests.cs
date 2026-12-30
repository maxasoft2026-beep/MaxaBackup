using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

/// <summary>Each task can have its own checks; without them it uses the computer's (0.2.7).</summary>
public class TaskSettingsTests
{
    [Fact]
    public void TaskWithoutOwnChecksUsesTheComputerDefaults()
    {
        var settings = new AppSettings { VerifyOldCopiesEveryDays = 7, RestoreTestEveryDays = 30 };
        var job = new BackupJob { Name = "A" };
        Assert.Equal(7, settings.VerifyDaysFor(job));
        Assert.Equal(30, settings.RestoreTestDaysFor(job));
    }

    [Fact]
    public void TaskOwnChecksWinIncludingZero()
    {
        var settings = new AppSettings { VerifyOldCopiesEveryDays = 7, RestoreTestEveryDays = 30 };
        var job = new BackupJob { Name = "A", VerifyOldCopiesEveryDays = 1, RestoreTestEveryDays = 0 };
        Assert.Equal(1, settings.VerifyDaysFor(job));
        Assert.Equal(0, settings.RestoreTestDaysFor(job));
    }

    [Fact]
    public void OwnChecksSurviveSavingAndOldFilesHaveNone()
    {
        using var box = new Sandbox();
        var file = Path.Combine(box.Root, "settings.json");
        var job = new BackupJob { Name = "A", VerifyOldCopiesEveryDays = 3 };
        JsonStore.Save(file, new AppSettings { Jobs = { job, new BackupJob { Name = "B" } } });

        var loaded = JsonStore.LoadOrNew<AppSettings>(file);
        Assert.Equal(3, loaded.Jobs[0].VerifyOldCopiesEveryDays);
        Assert.Null(loaded.Jobs[0].RestoreTestEveryDays);
        Assert.Null(loaded.Jobs[1].VerifyOldCopiesEveryDays);

        // A settings file of 0.2.6 (no such fields) still loads.
        File.WriteAllText(file, "{ \"Jobs\": [ { \"Name\": \"Old\" } ] }");
        var old = JsonStore.LoadOrNew<AppSettings>(file);
        Assert.Null(old.Jobs[0].VerifyOldCopiesEveryDays);
        Assert.Equal(old.VerifyOldCopiesEveryDays, old.VerifyDaysFor(old.Jobs[0]));
    }

    [Fact]
    public void ProgressNamesTheTaskAndTargetById()
    {
        var p = new RunProgress();
        var jobId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        p.Start("Backup", "A", "NAS", jobId, targetId);
        var s = p.Snapshot()!;
        Assert.Equal(jobId, s.JobId);
        Assert.Equal(targetId, s.TargetId);
    }
}
