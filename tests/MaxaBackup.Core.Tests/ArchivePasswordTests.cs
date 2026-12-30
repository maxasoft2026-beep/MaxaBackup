using System.Diagnostics;
using MaxaBackup.Core.Engines;

namespace MaxaBackup.Core.Tests;

/// <summary>The password goes to 7-Zip through its input (0.8.0), and archives made before still open.</summary>
public sealed class ArchivePasswordTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mb-pw-").FullName;
    private readonly SevenZip _zip = SevenZip.Locate(null);

    public ArchivePasswordTests() => File.WriteAllText(Path.Combine(_dir, "a.txt"), "hello");

    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData("abc")]
    [InlineData("парола №1 ü€")]
    [InlineData("has\"quote")]
    [InlineData("two \"q\" x")]
    [InlineData(" lead")]
    [InlineData("sp end\\")]
    [InlineData("-dash")]
    [InlineData("日本語")]
    public void New_archive_has_exactly_the_typed_password(string password)
    {
        var archive = Path.Combine(_dir, "new.7z");
        Assert.True(_zip.Add(archive, new(_dir, ["a.txt"]), 1, password, default).Ok);
        Assert.True(_zip.Test(archive, password, default).Ok);
        Assert.Contains("a.txt", _zip.ListCrc(archive, password, default).Keys);
        Assert.False(_zip.Test(archive, password + "x", default).Ok);
        Assert.False(_zip.Test(archive, null, default).Ok);
        var target = Path.Combine(_dir, "out");
        Assert.True(_zip.Extract(archive, target, password, null, default).Ok);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(target, "a.txt")));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("парола 1")]
    [InlineData("\"quoted\"")]
    [InlineData("two \"q\" x")]
    [InlineData("back\\\"q\"")]
    [InlineData("sp end\\")]
    public void Archive_made_before_0_8_still_opens(string password)
    {
        var archive = Path.Combine(_dir, "old.7z");
        var start = new ProcessStartInfo(_zip.ExecutablePath) { WorkingDirectory = _dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "a", "-t7z", archive, "a.txt", "-y", "-p" + password, "-mhe=on" }) start.ArgumentList.Add(a);
        using (var p = Process.Start(start)!) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); Assert.Equal(0, p.ExitCode); }
        Assert.True(_zip.Test(archive, password, default).Ok);
        Assert.Contains("a.txt", _zip.ListCrc(archive, password, default).Keys);
        Assert.True(_zip.Extract(archive, Path.Combine(_dir, "out"), password, null, default).Ok);
    }

    [Fact]
    public void Archive_without_a_password_opens_also_when_one_is_set()
    {
        var archive = Path.Combine(_dir, "open.7z");
        Assert.True(_zip.Add(archive, new(_dir, ["a.txt"]), 1, null, default).Ok);
        Assert.True(_zip.Test(archive, "later", default).Ok);
        Assert.True(_zip.Test(archive, null, default).Ok);
    }

    [Fact]
    public void Password_is_never_in_the_command_line() =>
        Assert.DoesNotContain("\"-p\" + password", File.ReadAllText(Path.Combine(Root(), "src", "MaxaBackup.Core", "Engines", "SevenZip.cs")));

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "MaxaBackup.slnx"))) d = d.Parent;
        return d!.FullName;
    }
}
