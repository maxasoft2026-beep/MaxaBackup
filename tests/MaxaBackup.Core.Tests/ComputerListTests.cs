using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Remote;

namespace MaxaBackup.Core.Tests;

/// <summary>The window opens on the computer chosen last (0.2.6).</summary>
public class ComputerListTests
{
    [Fact]
    public void LastChosenComputerIsKept()
    {
        using var box = new Sandbox();
        var file = Path.Combine(box.Root, "computers.json");
        var server = new KnownComputer { Name = "Server", Host = "192.168.0.10", ServerThumbprint = "AB" };
        JsonStore.Save(file, new KnownComputerList { Computers = { server }, LastSelected = server.Id });

        var loaded = JsonStore.LoadOrNew<KnownComputerList>(file);
        Assert.Equal(server.Id, loaded.LastSelected);
        Assert.Equal("Server", loaded.Computers.Single().Name);
    }

    [Fact]
    public void ListFromVersion025OpensOnThisComputer()
    {
        using var box = new Sandbox();
        var file = Path.Combine(box.Root, "computers.json");
        // computers.json as 0.2.5 wrote it: no LastSelected; the pairing must stay as it is.
        File.WriteAllText(file, """
            { "Computers": [ { "Id": "55ec108a-90ad-4863-af86-80f398e34d70", "Name": "Server", "Host": "192.168.0.10",
              "Port": 47811, "ServerThumbprint": "EB40", "PairedUtc": "2026-12-07T13:24:45Z" } ] }
            """);
        var loaded = JsonStore.LoadOrNew<KnownComputerList>(file);
        Assert.Null(loaded.LastSelected);
        Assert.Equal("EB40", loaded.Computers.Single().ServerThumbprint);
    }
}
