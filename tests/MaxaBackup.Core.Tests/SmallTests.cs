using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Engines;
using MaxaBackup.Core.Hashing;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Tests;

public class ExclusionTests
{
    private static ExclusionMatcher Matcher(params string[] patterns) =>
        new(new ExclusionSettings { UseDefaults = true, Patterns = patterns.ToList() });

    [Theory]
    [InlineData("~$Report.xlsx", true)]
    [InlineData("Report.xlsx", false)]
    [InlineData("sub/Thumbs.db", true)]
    [InlineData("THUMBS.DB", true)]
    [InlineData("a.TMP", true)]
    [InlineData("movie.iso", true)]
    [InlineData("Projects/App/build.log", true)]
    [InlineData("Other/build.log", false)]
    public void Files(string path, bool excluded) =>
        Assert.Equal(excluded, Matcher("*.iso", "Projects/*/build.log").IsExcludedFile(path, 10));

    [Theory]
    [InlineData("node_modules", true)]
    [InlineData("web/node_modules", true)]
    [InlineData("Temp", true)]
    [InlineData("Archive 2015", true)]
    [InlineData("Archive 2016", false)]
    public void Folders(string path, bool excluded) =>
        Assert.Equal(excluded, Matcher("Archive 2015/").IsExcludedDirectory(path));

    /// <summary>What the buttons write (0.9.0): only the chosen folder or file, not others with the same name.</summary>
    [Fact]
    public void AFullPathIsExactlyThatFolderOrFile()
    {
        string[] sources = [@"D:\Данни", @"\\nas\share"];
        var folder = ExclusionMatcher.RuleFor(@"D:\данни\Лични", true, sources)!;
        var file = ExclusionMatcher.RuleFor(@"\\nas\share\a\mail.pst", false, sources)!;
        Assert.Equal((@"D:\данни\Лични\", @"\\nas\share\a\mail.pst"), (folder, file));
        foreach (var outside in new[] { @"D:\Данни", @"D:\Данни 2\x", @"E:\x" }) Assert.Null(ExclusionMatcher.RuleFor(outside, true, sources));

        var m = new ExclusionMatcher(new ExclusionSettings { UseDefaults = false, Patterns = [folder, file] });
        Assert.True(m.IsExcludedDirectory("Лични", @"D:\Данни\Лични"));
        Assert.False(m.IsExcludedDirectory("Иван/Лични", @"D:\Данни\Иван\Лични"));
        Assert.False(m.IsExcludedFile("Лични", 1, @"D:\Данни\Лични"));
        Assert.True(m.IsExcludedFile("a/mail.pst", 1, @"\\nas\share\a\mail.pst"));
        Assert.False(m.IsExcludedFile("b/mail.pst", 1, @"\\nas\share\b\mail.pst"));
    }

    [Fact]
    public void FolderRuleDoesNotHitFiles() => Assert.False(Matcher().IsExcludedFile("Temp", 1));

    [Fact]
    public void DefaultsCanBeSwitchedOff() =>
        Assert.False(new ExclusionMatcher(new ExclusionSettings { UseDefaults = false }).IsExcludedFile("Thumbs.db", 1));

    [Fact]
    public void SizeLimit()
    {
        var m = new ExclusionMatcher(new ExclusionSettings { MaxFileSizeMb = 1 });
        Assert.True(m.IsExcludedFile("big.bin", 2 * 1024 * 1024));
        Assert.False(m.IsExcludedFile("small.bin", 1000));
    }
}

public class ScheduleTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 10, 0, 0); // Monday

    [Fact]
    public void Interval()
    {
        var s = new Schedule { Kind = ScheduleKind.Interval, IntervalMinutes = 60 };
        Assert.True(ScheduleCalculator.IsDue(s, Now.AddMinutes(-61), Now));
        Assert.False(ScheduleCalculator.IsDue(s, Now.AddMinutes(-30), Now));
    }

    [Fact]
    public void Daily_RunsOnceAfterTheTime_AndCatchesUpAMissedRun()
    {
        var s = new Schedule { Kind = ScheduleKind.Daily, Time = "02:00" };
        Assert.True(ScheduleCalculator.IsDue(s, Now.AddDays(-1), Now));            // missed 02:00 today
        Assert.False(ScheduleCalculator.IsDue(s, Now.Date.AddHours(2.5), Now));    // already ran today
        var at9 = new Schedule { Kind = ScheduleKind.Daily, Time = "11:00" };
        Assert.False(ScheduleCalculator.IsDue(at9, Now.Date.AddHours(-12), Now.Date.AddHours(-12).AddHours(1)));
    }

    [Fact]
    public void Weekly_OnlyOnChosenDays()
    {
        var s = new Schedule { Kind = ScheduleKind.Weekly, Time = "08:00", Days = { DayOfWeek.Saturday } };
        Assert.Equal(new DateTime(2026, 12, 5, 8, 0, 0), ScheduleCalculator.MostRecentOccurrence(s, Now));
        Assert.False(ScheduleCalculator.IsDue(s, new DateTime(2026, 12, 5, 9, 0, 0), Now));
        Assert.True(ScheduleCalculator.IsDue(s, new DateTime(2026, 12, 4, 9, 0, 0), Now));
        Assert.Equal(new DateTime(2026, 12, 12, 8, 0, 0), ScheduleCalculator.NextOccurrence(s, Now, Now));
    }

    [Fact]
    public void ManualIsNeverDue() =>
        Assert.False(ScheduleCalculator.IsDue(new Schedule(), DateTime.MinValue, Now));
}

public class MiscTests
{
    [Fact]
    public void Crc32MatchesKnownValue()
    {
        var crc = new Crc32();
        crc.Append("123456789"u8);
        Assert.Equal(0xCBF43926u, crc.Value);
    }

    [Fact]
    public void VersionNamesRoundTrip()
    {
        using var box = new Sandbox();
        var versions = Path.Combine(box.Root, "v");
        var when = new DateTime(2026, 12, 6, 13, 30, 0, DateTimeKind.Utc);
        var p1 = VersionStore.MakeVersionPath(versions, "Data/report.final.xlsx", when, deleted: false);
        Directory.CreateDirectory(Path.GetDirectoryName(p1)!);
        File.WriteAllText(p1, "x");
        var p2 = VersionStore.MakeVersionPath(versions, "Data/report.final.xlsx", when, deleted: true);
        File.WriteAllText(p2, "y");

        var all = VersionStore.Enumerate(versions).ToList();
        Assert.Equal(2, all.Count);
        Assert.All(all, v => Assert.Equal("Data/report.final.xlsx", v.RelativePath));
        Assert.Single(all, v => v.IsDeleted);
    }

    [Fact]
    public void DuplicateSourceNamesGetSuffix()
    {
        var roots = FileScanner.ResolveRoots(new[] { "/x/Data", "/y/Data" });
        Assert.Equal(new[] { "Data", "Data_2" }, roots.Select(r => r.Name));
    }

    [Fact]
    public void ShareRoot() =>
        Assert.Equal(@"\\nas\backup", DestinationResolver.ShareRoot(@"\\nas\backup\firm\daily"));

    [Fact]
    public void SecretsRoundTrip() =>
        Assert.Equal("s3cret", Infrastructure.SecretProtector.Unprotect(Infrastructure.SecretProtector.Protect("s3cret")));
}
