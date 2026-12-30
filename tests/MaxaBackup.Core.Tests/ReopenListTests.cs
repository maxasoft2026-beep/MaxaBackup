using MaxaBackup.Core.Update;

namespace MaxaBackup.Core.Tests;

/// <summary>The window that a quiet setup closed is opened again once, and only right after it (0.8.1).</summary>
public class ReopenListTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mb-reopen").FullName;
    private string ListFile => Path.Combine(_dir, ReopenList.FileName);

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Each_session_once_and_the_list_is_gone()
    {
        File.WriteAllText(ListFile, "1\r\n3\r\n1\r\n");
        Assert.Equal([1u, 3u], ReopenList.Take(_dir, DateTime.UtcNow));
        Assert.False(File.Exists(ListFile));
        Assert.Empty(ReopenList.Take(_dir, DateTime.UtcNow));
    }

    [Fact]
    public void The_session_of_the_services_and_other_text_are_skipped()
    {
        File.WriteAllText(ListFile, "0\r\n-1\r\nabc\r\n\r\n2\r\n");
        Assert.Equal([2u], ReopenList.Take(_dir, DateTime.UtcNow));
    }

    [Fact]
    public void An_old_list_opens_nothing_and_is_deleted()
    {
        File.WriteAllText(ListFile, "1\r\n");
        Assert.Empty(ReopenList.Take(_dir, DateTime.UtcNow + ReopenList.MaxAge + TimeSpan.FromMinutes(1)));
        Assert.False(File.Exists(ListFile));
    }

    [Fact]
    public void No_list_no_window() => Assert.Empty(ReopenList.Take(_dir, DateTime.UtcNow));
}
