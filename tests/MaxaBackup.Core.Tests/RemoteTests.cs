using System.Net;
using System.Net.Sockets;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Remote;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Tests;

public class PairingCodeTests
{
    [Fact]
    public void CodeIsTwelveReadableCharactersInGroups()
    {
        var code = Pairing.NewCode();
        Assert.Matches("^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$", code);
        Assert.True(Pairing.IsWellFormed(code.ToLowerInvariant().Replace("-", " ")));
        Assert.False(Pairing.IsWellFormed("ABCD-EFGH-JKL0"));
    }

    [Fact]
    public void ProofDependsOnCodeRoleAndBothCertificates()
    {
        var p = Pairing.Proof("ABCD-EFGH-JKLM", "client", "AA", "BB");
        Assert.True(Pairing.ProofMatches(p, Pairing.Proof("abcdefghjklm", "client", "aa", "bb")));
        Assert.False(Pairing.ProofMatches(p, Pairing.Proof("ABCD-EFGH-JKLN", "client", "AA", "BB")));
        Assert.False(Pairing.ProofMatches(p, Pairing.Proof("ABCD-EFGH-JKLM", "server", "AA", "BB")));
        Assert.False(Pairing.ProofMatches(p, Pairing.Proof("ABCD-EFGH-JKLM", "client", "AC", "BB")));
        Assert.False(Pairing.ProofMatches(p, null));
    }

    [Theory]
    [InlineData("192.168.0.10", true)]
    [InlineData("10.8.0.6", true)]       // OpenVPN / WireGuard
    [InlineData("172.20.1.1", true)]
    [InlineData("100.101.5.7", true)]    // Tailscale
    [InlineData("127.0.0.1", true)]
    [InlineData("fd7a:115c:a1e0::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("2a00:1450:4017::200e", false)]
    public void OnlyLocalNetworkAndVpnAddresses(string address, bool allowed) =>
        Assert.Equal(allowed, NetworkRules.IsAllowed(IPAddress.Parse(address)));
}

public sealed class RemoteConnectionTests : IDisposable
{
    private readonly Sandbox _dir = new();
    private readonly RemoteHost _host;
    private readonly CancellationTokenSource _stop = new();
    private readonly int _port = FreePort();
    private readonly List<(ControlRequest Request, string Client)> _handled = new();

    public RemoteConnectionTests()
    {
        _host = new RemoteHost(Path.Combine(_dir.Root, "remote.json"), Path.Combine(_dir.Root, "server.bin"), machineScope: false);
        _host.Set(true, _port);
        var listener = new RemoteListener(_host, (request, client, _) =>
        {
            lock (_handled) _handled.Add((request, client));
            return Task.FromResult(new ControlResponse { Ok = true, Message = "handled " + request.Command });
        });
        _ = listener.RunAsync(_stop.Token);
        WaitUntil(() => _host.Listening);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _dir.Dispose();
    }

    private System.Security.Cryptography.X509Certificates.X509Certificate2 ClientCert(string name) =>
        Identity.LoadOrCreate(Path.Combine(_dir.Root, name + ".bin"), name, machineScope: false);

    [Fact]
    public async Task PairThenManage()
    {
        var code = _host.StartPairing();
        var cert = ClientCert("laptop");
        var computer = await RemoteChannel.PairAsync("127.0.0.1", _port, code, "Server", cert);

        Assert.Equal(Identity.Thumbprint(_host.Certificate), computer.ServerThumbprint);
        Assert.Single(_host.Snapshot().Clients);
        Assert.Null(_host.GetInfo().PairingCode); // one code, one computer

        var channel = new RemoteChannel(computer, cert);
        var response = await channel.SendAsync(new ControlRequest { Command = "status" });
        Assert.True(response.Ok);
        Assert.Equal("handled status", response.Message);
        Assert.Equal(Environment.MachineName, _handled.Single().Client);

        // Settings of remote management cannot be changed from another computer.
        var refused = await channel.SendAsync(new ControlRequest { Command = "remote-set", RemoteEnabled = false });
        Assert.False(refused.Ok);
        Assert.True(_host.Snapshot().Enabled);

        // Removed on the managed computer → no more access.
        _host.RemoveClient(Identity.Thumbprint(cert));
        var afterRemove = await channel.SendAsync(new ControlRequest { Command = "status" });
        Assert.False(afterRemove.Ok);
    }

    [Fact]
    public async Task WrongCodeIsRefusedAndClosesPairingAfterFiveTries()
    {
        var code = _host.StartPairing();
        var cert = ClientCert("intruder");
        var wrong = code[..^1] + (code[^1] == 'A' ? 'B' : 'A');
        for (var i = 0; i < Pairing.MaxWrongAttempts; i++)
            await Assert.ThrowsAsync<InvalidOperationException>(() => RemoteChannel.PairAsync("127.0.0.1", _port, wrong, "", cert));
        // Even the right code no longer works: pairing was closed.
        await Assert.ThrowsAsync<InvalidOperationException>(() => RemoteChannel.PairAsync("127.0.0.1", _port, code, "", cert));
        Assert.Empty(_host.Snapshot().Clients);
    }

    [Fact]
    public async Task UnpairedComputerGetsNothing()
    {
        var stranger = new RemoteChannel(new KnownComputer
        {
            Host = "127.0.0.1", Port = _port, ServerThumbprint = Identity.Thumbprint(_host.Certificate),
        }, ClientCert("stranger"));
        var response = await stranger.SendAsync(new ControlRequest { Command = "get-settings" });
        Assert.False(response.Ok);
        Assert.Empty(_handled);
    }

    [Fact]
    public async Task OtherServerCertificateIsRefused()
    {
        var code = _host.StartPairing();
        var cert = ClientCert("laptop2");
        var computer = await RemoteChannel.PairAsync("127.0.0.1", _port, code, "", cert);
        computer.ServerThumbprint = new string('A', 64); // e.g. someone else answers on that address
        await Assert.ThrowsAsync<IOException>(() => new RemoteChannel(computer, cert).SendAsync(new ControlRequest()));
        Assert.Empty(_handled);
    }

    [Fact]
    public void SwitchedOffStopsListening()
    {
        _host.Set(false, _port);
        WaitUntil(() => !_host.Listening);
        Assert.Throws<SocketException>(() => new TcpClient().Connect(IPAddress.Loopback, _port));
    }

    [Fact]
    public void NewPasswordsAreEncryptedAndCleared()
    {
        var settings = new AppSettings();
        var target = new BackupTarget { ArchivePasswordNew = "secret1", NetworkPasswordNew = "secret2" };
        settings.Jobs.Add(new BackupJob { Targets = { target } });
        Infrastructure.SecretProtector.ProtectNewSecrets(settings);
        Assert.Null(target.ArchivePasswordNew);
        Assert.Null(target.NetworkPasswordNew);
        Assert.Equal("secret1", Infrastructure.SecretProtector.Unprotect(target.ArchivePasswordProtected));
        Assert.Equal("secret2", Infrastructure.SecretProtector.Unprotect(target.NetworkPasswordProtected));
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static void WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) Thread.Sleep(50);
        Assert.True(condition());
    }
}
