using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MaxaBackup.Core.Health;
using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Tests;

/// <summary>Disks and RAID (0.7.0): what counts as a problem, and what is remembered.</summary>
public class HealthTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
    private const long Tb2 = 2000396321280;

    private static DiskStatus Disk(string key, int index = 0) => new() { Key = key, Index = index, Name = "Disk " + key, SizeBytes = Tb2, WindowsHealth = 0, PredictsFailure = false, Reallocated = 0, Pending = 0, Uncorrectable = 0, CableErrors = 5 };
    private static VolumeStatus Volume(string letter, uint serial, params int[] disks) => new() { Key = "v" + letter + string.Join("", disks), Letter = letter, Serial = serial, SizeBytes = Tb2, Disks = disks.ToList() };
    private static ArrayStatus Mirror(ArrayState state = ArrayState.Good) => new() { Key = "m", Name = "E: (2000 GB)", Kind = "Mirror", State = state };
    private static DiskProbe Probe(params DiskStatus[] disks) => new() { Disks = disks.ToList(), DisksRead = true, ArraysRead = true, VolumesRead = true };

    private static HealthReport Check(DiskProbe probe, HealthMemory memory, AppSettings? settings = null)
    {
        var report = HealthJudge.Judge(probe, memory, settings ?? new AppSettings(), Now);
        HealthJudge.Remember(probe, report, memory);
        return report;
    }

    private static string Codes(HealthReport r) => string.Join(" ", r.Findings.Select(f => f.Code));

    [Fact]
    public void AGoodComputer_IsGreen_AndOldCableErrorsAreNoNews()
    {
        var memory = new HealthMemory();
        Assert.Equal(HealthLevel.Good, Check(Probe(Disk("a")), memory).Level);
        Assert.Equal("", Codes(Check(Probe(Disk("a")), memory)));
    }

    [Fact]
    public void TheDiskTellsWhatIsWrong()
    {
        HealthReport With(Action<DiskStatus> change) { var d = Disk("a"); change(d); return Check(Probe(d), new HealthMemory()); }
        Assert.Equal((HealthLevel.Problem, "disk.failing"), (With(d => d.PredictsFailure = true).Level, Codes(With(d => d.PredictsFailure = true))));
        Assert.Equal("disk.failing", Codes(With(d => d.WindowsHealth = 2)));
        Assert.Equal((HealthLevel.Warning, "disk.warning"), (With(d => d.WindowsHealth = 1).Level, Codes(With(d => d.WindowsHealth = 1))));
        Assert.Equal((HealthLevel.Problem, "disk.bad"), (With(d => d.Pending = 8).Level, Codes(With(d => d.Pending = 8))));
        Assert.Equal((HealthLevel.Warning, "disk.realloc"), (With(d => d.Reallocated = 3).Level, Codes(With(d => d.Reallocated = 3))));
    }

    [Fact]
    public void NewCableErrors_AreToldUntilTheUserKnows()
    {
        var memory = new HealthMemory();
        Check(Probe(Disk("a")), memory);
        var worse = Disk("a"); worse.CableErrors = 9;
        var finding = Assert.Single(Check(Probe(worse), memory).Findings);
        Assert.Equal(("disk.cable", "4"), (finding.Code, finding.Values[1]));
        Assert.Equal("disk.cable", Codes(Check(Probe(worse), memory)));
        Assert.True(HealthJudge.MarkKnown(memory, finding.Key));
        Assert.Equal("", Codes(Check(Probe(worse), memory)));
        worse.CableErrors = 10;
        Assert.Equal("1", Assert.Single(Check(Probe(worse), memory).Findings).Values[1]);
    }

    [Fact]
    public void AMissingDisk_IsAProblem_ButNotAUsbDiskOrAFailedQuestion()
    {
        var memory = new HealthMemory();
        var usb = Disk("usb", 2); usb.Removable = true;
        Check(Probe(Disk("a"), Disk("b", 1), usb), memory);
        var unread = Probe(); unread.DisksRead = false;
        Assert.Equal("", Codes(Check(unread, memory)));
        var gone = Assert.Single(Check(Probe(Disk("a")), memory).Findings);
        Assert.Equal((HealthLevel.Problem, "disk.missing"), (gone.Level, gone.Code));
        HealthJudge.MarkKnown(memory, gone.Key);
        Assert.Equal("", Codes(Check(Probe(Disk("a")), memory)));
    }

    [Theory]
    [InlineData(ArrayState.Good, HealthLevel.Good, "")]
    [InlineData(ArrayState.Rebuilding, HealthLevel.Warning, "raid.rebuilding")]
    [InlineData(ArrayState.Degraded, HealthLevel.Problem, "raid.degraded")]
    [InlineData(ArrayState.Failed, HealthLevel.Problem, "raid.failed")]
    public void TheStateOfARaid(ArrayState state, HealthLevel level, string code)
    {
        var probe = Probe(Disk("a"), Disk("b", 1));
        probe.Arrays.Add(Mirror(state));
        var report = Check(probe, new HealthMemory());
        Assert.Equal((level, code), (report.Level, Codes(report)));
    }

    [Fact]
    public void AMirrorThatNoLongerExists_IsMissed()
    {
        var memory = new HealthMemory();
        var probe = Probe(Disk("a"), Disk("b", 1));
        probe.Arrays.Add(Mirror());
        Check(probe, memory);
        probe.Arrays.Clear();
        probe.ArraysRead = false;
        Assert.Equal("", Codes(Check(probe, memory)));
        probe.ArraysRead = true;
        Assert.Equal("raid.gone", Codes(Check(probe, memory)));
    }

    /// <summary>The case this was made for: two good disks, no RAID for Windows, and nobody noticed for three years.</summary>
    [Fact]
    public void ASplitMirror_IsFoundWithoutAnyMemory()
    {
        var probe = Probe(Disk("a"), Disk("b", 1));
        probe.Volumes.Add(Volume("E:", 0xEAFB3763, 0));
        probe.Volumes.Add(Volume("", 0xEAFB3763, 1));
        var memory = new HealthMemory();
        var report = Check(probe, memory);
        Assert.Equal(HealthLevel.Warning, report.Level);
        Assert.Equal("raid.split disk.unused", Codes(report));
        Assert.Contains("E:", report.Findings[0].Values[0]);
        // "I know about this" turns the light green again, but it stays in the list.
        Assert.True(HealthJudge.MarkKnown(memory, report.Findings[0].Key));
        var next = Check(probe, memory);
        Assert.Equal("raid.split disk.unused", Codes(next));
        Assert.True(next.Level < HealthLevel.Warning);
    }

    [Fact]
    public void TheOnlyCopyOnTheSameDisk_IsAHint()
    {
        BackupJob Job(params BackupTarget[] targets) { var j = new BackupJob { Name = "Work", Sources = { @"E:\Work" } }; j.Targets.AddRange(targets); return j; }
        var probe = Probe(Disk("a"), Disk("b", 1));
        probe.Volumes.Add(Volume("E:", 1, 0));
        probe.Volumes.Add(Volume("F:", 2, 1));
        var same = new BackupTarget { Path = @"E:\Arhivi" };
        string With(params BackupTarget[] t) => Codes(Check(probe, new HealthMemory(), new AppSettings { Jobs = { Job(t) } }));
        Assert.Equal("copy.samedisk", With(same));
        Assert.Equal("", With(new BackupTarget { Path = @"F:\Arhivi" }));
        Assert.Equal("", With(same, new BackupTarget { Kind = DestinationKind.NetworkShare, Path = @"\\nas\x" }));
        // A mirror survives one disk.
        probe.Volumes[0].Disks.Add(1);
        Assert.Equal("", With(same));
    }

    [Fact]
    public void WhatIsNotVisible_IsSaid()
    {
        var blind = Disk("a"); blind.WindowsHealth = null; blind.PredictsFailure = null; blind.BehindController = true;
        var probe = Probe(blind); probe.ArraysRead = false;
        var settings = new AppSettings { Jobs = { new BackupJob { Targets = { new BackupTarget { Kind = DestinationKind.NetworkShare, Path = @"\\192.168.1.5\copies\x" } } } } };
        var report = Check(probe, new HealthMemory(), settings);
        Assert.Equal("note.arrays note.smart note.controller note.nas", string.Join(" ", report.NotVisible.Select(n => n.Code)));
        Assert.Equal("192.168.1.5", report.NotVisible[^1].Values[0]);
    }

    [Fact]
    public void TheTableOfAnAtaDisk()
    {
        var data = new byte[512];
        void Put(int at, byte id, uint raw) { data[2 + 12 * at] = id; BitConverter.GetBytes(raw).CopyTo(data, 2 + 12 * at + 5); }
        Put(0, 5, 2); Put(1, 9, 34176); Put(2, 12, 34); Put(3, 197, 1); Put(4, 199, 7);
        var disk = new DiskStatus();
        DiskReader.ApplyCounters(disk, data);
        Assert.Equal((2L, 1L, (long?)null, 7L), (disk.Reallocated, disk.Pending, disk.Uncorrectable, disk.CableErrors));
        // Something else (NVMe): nothing is guessed from it.
        var other = new DiskStatus();
        DiskReader.ApplyCounters(other, Enumerable.Repeat((byte)5, 512).ToArray());
        Assert.Null(other.Reallocated);
    }

    [Theory]
    [InlineData(1, 1, ArrayState.Good)]
    [InlineData(1, 2, ArrayState.Rebuilding)]
    [InlineData(1, 6, ArrayState.Degraded)]
    [InlineData(5, 8, ArrayState.Failed)]
    [InlineData(1, 0, ArrayState.Unknown)]
    public void TheNumbersOfTheVirtualDiskService(int status, int health, ArrayState state) => Assert.Equal(state, VirtualDiskService.State(status, health));

    /// <summary>The real disks of the computer that runs the tests: at least the system disk with its letter.</summary>
    [Fact]
    public void ThisComputer_IsRead()
    {
        var log = new List<string>();
        var probe = DiskReader.Read(log.Add);
        Assert.True(probe.DisksRead, string.Join("\n", log));
        Assert.True(probe.VolumesRead, string.Join("\n", log));
        var system = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        Assert.Contains(probe.Disks, d => d.Letters.Contains(system));
        Assert.Equal(probe.Disks.Count, probe.Disks.Select(d => d.Key).Distinct().Count());
    }

    private static string Here([CallerFilePath] string me = "") => Path.GetDirectoryName(me)!;

    [Fact]
    public void EveryFinding_HasItsText()
    {
        var judge = File.ReadAllText(Path.Combine(Here(), "..", "..", "src", "MaxaBackup.Core", "Health", "HealthJudge.cs"));
        var codes = Regex.Matches(judge, "\"((?:disk|raid|copy|note)\\.[a-z]+)\"").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(codes.Count > 12);
        Assert.All(codes, c => { Assert.True(Texts.Has(c), c); if (!c.StartsWith("note.", StringComparison.Ordinal)) Assert.True(Texts.Has(c + ".do"), c); });
        Assert.Equal("Диск X{0} вече го няма.", HealthTexts.T("bg", "disk.missing", "X{0}"));
    }
}
