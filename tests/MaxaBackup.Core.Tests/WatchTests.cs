using MaxaBackup.Core.Health;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Notify;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

/// <summary>Missing backups, the daily report and readable reasons in the mail (0.8.0).</summary>
public class WatchTests
{
    // Thursday, 12:00 local time.
    private static readonly DateTime Now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
    private static readonly DateTime Long = Now.AddDays(-30);

    private static (AppSettings S, ServiceState State, BackupTarget T) One(Schedule schedule, double? successHoursAgo)
    {
        var target = new BackupTarget { Path = @"N:\Copies", Schedule = schedule, CreatedUtc = Long };
        var s = new AppSettings { Email = new EmailSettings { Enabled = true }, Jobs = { new BackupJob { Name = "Работа", Targets = { target } } } };
        var state = new ServiceState();
        if (successHoursAgo is { } h) state.For(target.Id).LastSuccessUtc = Now.AddHours(-h);
        return (s, state, target);
    }

    private static Schedule Daily => new() { Kind = ScheduleKind.Daily, Time = "21:00" };
    private static int Late((AppSettings S, ServiceState State, BackupTarget T) x, DateTime? started = null, Guid? running = null) => BackupWatch.Late(x.S, x.State, Now, started ?? Long, running).Count;

    [Fact]
    public void ADailyTask_IsLateAfterTwoDays()
    {
        Assert.Equal(0, Late(One(Daily, 15)));
        Assert.Equal(0, Late(One(Daily, 47)));
        Assert.Equal(1, Late(One(Daily, 63)));
        Assert.Equal(1, Late(One(Daily, null))); // never succeeded
    }

    [Fact]
    public void ATaskOnTuesdayAndSaturday_IsNotLateBetweenThem()
    {
        var schedule = new Schedule { Kind = ScheduleKind.Weekly, Time = "21:30", Days = { DayOfWeek.Tuesday, DayOfWeek.Saturday } };
        Assert.Equal(0, Late(One(schedule, 38)));      // Tuesday evening
        Assert.Equal(1, Late(One(schedule, 38 + 72))); // Saturday: Tuesday was missed
        var saturday = One(schedule, 38);
        Assert.Empty(BackupWatch.Late(saturday.S, saturday.State, Now.AddHours(48), Long, null)); // Saturday noon, 86 hours old
    }

    [Fact]
    public void WithoutAPlan_SwitchedOff_JustStartedOrRunning_IsNotLate()
    {
        Assert.Equal(0, Late(One(new Schedule { Kind = ScheduleKind.Manual }, 500)));
        Assert.Equal(0, Late(One(new Schedule { Kind = ScheduleKind.OnDriveConnected }, 500)));
        Assert.Equal(0, Late(One(Daily, 500), started: Now.AddHours(-1)));
        var x = One(Daily, 500);
        Assert.Equal(0, Late(x, running: x.T.Id));
        x.T.Enabled = false; Assert.Equal(0, Late(x));
        x.T.Enabled = true; x.S.Jobs[0].Enabled = false; Assert.Equal(0, Late(x));
        x.S.Jobs[0].Enabled = true; x.S.Email.AlertIfNoSuccessHours = 0; Assert.Equal(0, Late(x));
    }

    [Fact]
    public void OneMailADay_AndNoneWhenTheFailureWasTold()
    {
        var x = One(Daily, 100);
        var late = BackupWatch.Late(x.S, x.State, Now, Long, null);
        var box = new MailBox();
        Assert.Single(box.WantsLate(x.S.Email, late, Now));
        Assert.Empty(box.WantsLate(x.S.Email, late, Now.AddHours(1)));
        Assert.Single(box.WantsLate(x.S.Email, late, Now.AddHours(24)));
        Assert.Empty(box.WantsLate(x.S.Email, new List<Overdue>(), Now.AddHours(25)));
        Assert.Empty(box.Late);
        var told = new MailBox();
        Assert.True(told.Wants(x.S.Email, new TargetRunResult { TargetId = x.T.Id, Status = RunStatus.Error, Errors = { "x" } }, Now));
        Assert.Empty(told.WantsLate(x.S.Email, late, Now.AddHours(1)));
        Assert.Contains("отдавна няма успешен бекъп", BackupWatch.LateMail("bg", "SERVER", late).Subject);
    }

    [Fact]
    public void TheReport_ComesOnceADay_AfterItsTime()
    {
        var s = new EmailSettings { Enabled = true, DailySummary = true, DailySummaryTime = "08:00" };
        var day = new DateTime(2026, 12, 24);
        Assert.False(BackupWatch.ReportDue(s, null, day.AddHours(7.9)));
        Assert.True(BackupWatch.ReportDue(s, new DateOnly(2026, 12, 23), day.AddHours(8)));
        Assert.False(BackupWatch.ReportDue(s, new DateOnly(2026, 12, 24), day.AddHours(9)));
        s.DailySummary = false;
        Assert.False(BackupWatch.ReportDue(s, null, day.AddHours(9)));
    }

    [Theory]
    [InlineData(RunStatus.Success, "всичко е наред")]
    [InlineData(RunStatus.Error, "има проблеми – 1")]
    public void TheReport_SaysInTheSubject_WhetherAllIsWell(RunStatus status, string subject)
    {
        var x = One(Daily, 15);
        var history = new[] { new TargetRunResult { TargetId = x.T.Id, Operation = "backup", Status = status, StartedUtc = Now.AddHours(-15) },
                              new TargetRunResult { TargetId = Guid.NewGuid(), Operation = "verify", Status = RunStatus.Error, StartedUtc = Now } };
        var mail = BackupWatch.Report("bg", "SERVER", x.S, x.State, history, Array.Empty<Overdue>(), new HealthReport(), Now);
        Assert.EndsWith("SERVER: " + subject, mail.Subject);
        Assert.Contains("Работа → N:\\Copies", mail.Body);
        Assert.Contains("23.12.2026 21:00", mail.Body);
    }

    [Fact]
    public void TheReason_IsReadable_WithWhatToCheck()
    {
        var r = new TargetRunResult { JobName = "Работа", TargetName = "NAS", Status = RunStatus.Error, Errors = { @"Could not find a part of the path 'Q:\no-such-disk'." }, SkippedFiles = { "a/{p}.txt: Access to the path 'x' is denied." } };
        var mail = Mailer.Run("bg", "SERVER", r, true).Body;
        Assert.Contains(@"• Мястото за копията не е достъпно: Q:\no-such-disk", mail);
        Assert.Contains("• a/{p}.txt: отказан достъп", mail);
        Assert.Contains("Какво да проверите:\n– Проверете дали този диск", mail);
        Assert.DoesNotContain("Could not", mail);
        Assert.Equal("something new", RunMessages.Translate("bg", "something new"));
        Assert.Equal("Folder/a.txt: файлът не е намерен", RunMessages.Translate("bg", @"Folder/a.txt: Could not find file 'E:\Folder\a.txt'."));
    }

    /// <summary>The real texts of Windows and .NET, not only the ones written here.</summary>
    [Fact]
    public void AMissingDisk_GivesATextThatIsKnown()
    {
        var letter = Enumerable.Range('D', 23).Select(c => (char)c).First(c => !Directory.Exists(c + @":\"));
        var ex = Assert.ThrowsAny<IOException>(() => Directory.CreateDirectory(letter + @":\copies"));
        Assert.StartsWith("Мястото за копията", RunMessages.Translate("bg", ex.Message));
    }
}
