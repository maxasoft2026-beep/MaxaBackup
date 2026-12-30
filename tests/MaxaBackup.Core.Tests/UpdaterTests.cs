using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Update;

namespace MaxaBackup.Core.Tests;

/// <summary>The quiet update (0.6.0) against a small site on this computer. Not parallel: the address is a variable of the process.</summary>
[Collection("updater")]
public class UpdaterTests
{
    private sealed class Site : IDisposable
    {
        private readonly HttpListener _http = new();
        public Dictionary<string, byte[]> Files { get; } = new();
        public List<string> Asked { get; } = new();
        public string Root { get; }

        public Site()
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Root = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
            probe.Stop();
            _http.Prefixes.Add(Root);
            _http.Start();
            Environment.SetEnvironmentVariable("MAXABACKUP_VERSIONS_URL", Root + "versions.json");
            _ = Task.Run(async () =>
            {
                while (_http.IsListening)
                {
                    try
                    {
                        var c = await _http.GetContextAsync();
                        lock (Asked) Asked.Add($"{c.Request.Url!.AbsolutePath} {c.Request.UserAgent}");
                        if (Files.TryGetValue(c.Request.Url.AbsolutePath, out var bytes)) await c.Response.OutputStream.WriteAsync(bytes);
                        else c.Response.StatusCode = 404;
                        c.Response.Close();
                    }
                    catch (Exception) { return; }
                }
            });
        }

        public void Dispose() { Environment.SetEnvironmentVariable("MAXABACKUP_VERSIONS_URL", null); _http.Close(); }
    }

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _setup = Encoding.UTF8.GetBytes("a new installer");

    private void Publish(Site site, string version, byte[]? file = null, ECDsa? key = null, string? signedVersion = null)
    {
        var name = $"MaxaBackup-Setup-{version}.exe";
        site.Files["/" + name] = file ?? _setup;
        site.Files["/" + name + ".sig"] = JsonSerializer.SerializeToUtf8Bytes(UpdatePackage.Sign(_setup, signedVersion ?? version, key ?? _key), JsonStore.Options);
        site.Files["/versions.json"] = Encoding.UTF8.GetBytes(
            $$"""{"apps":{"Other":{"version":"9.0.0"},"MaxaBackup":{"version":"{{version}}","url":"{{site.Root}}{{name}}","sha256":"{{Convert.ToHexString(SHA256.HashData(_setup))}}","size":{{_setup.Length}} } } }""");
    }

    private Updater Make(Sandbox box, List<string>? log = null) => new(Path.Combine(box.Root, "data"), Path.Combine(box.Root, "kept"), new Version(0, 6, 0), log is null ? null : log.Add,
        new[] { Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()) });

    [Fact]
    public async Task ANewerSignedVersion_IsInstalled_WhenNothingRuns()
    {
        using var box = new Sandbox();
        using var site = new Site();
        Publish(site, "0.6.1");
        var installed = new List<string>();
        var updater = Make(box);

        Assert.Equal("waiting 0.6.1", await updater.CheckAsync(() => true, (_, v) => installed.Add(v), false, default));
        Assert.Empty(installed);
        Assert.False(await updater.InstallReadyAsync(() => true, (_, v) => installed.Add(v), default));
        Assert.True(await updater.InstallReadyAsync(() => false, (f, v) => { Assert.Equal(_setup, File.ReadAllBytes(f)); installed.Add(v); }, default));
        Assert.Equal(new[] { "0.6.1" }, installed);

        // It is still 0.6.0 that runs, so 0.6.1 did not start: not again by itself, only by hand.
        Assert.Equal("tried 0.6.1", await updater.CheckAsync(() => false, (_, v) => installed.Add(v), false, default));
        Assert.Equal("installing 0.6.1", await updater.CheckAsync(() => false, (_, v) => installed.Add(v), true, default));
        Assert.All(site.Asked.Where(a => a.StartsWith("/versions.json", StringComparison.Ordinal)), a => Assert.Equal("/versions.json MaxaBackup/0.6.0", a));
    }

    [Theory]
    [InlineData("other key")]
    [InlineData("changed file")]
    [InlineData("other version")]
    [InlineData("no signature")]
    public async Task ABadInstaller_IsNeverInstalled(string what)
    {
        using var box = new Sandbox();
        using var site = new Site();
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Publish(site, "0.6.1", what == "changed file" ? Encoding.UTF8.GetBytes("a bad installer") : null, what == "other key" ? stranger : null, what == "other version" ? "0.7.0" : null);
        if (what == "no signature") site.Files.Remove("/MaxaBackup-Setup-0.6.1.exe.sig");
        Assert.Equal("failed", await Make(box).CheckAsync(() => false, (_, _) => Assert.Fail("installed"), true, default));
        Assert.Empty(Directory.GetFiles(Path.Combine(box.Root, "data", "update-auto"), "*.exe"));
    }

    [Fact]
    public async Task TheSameVersionOrNoSite_DoesNothing()
    {
        using var box = new Sandbox();
        using (var site = new Site())
        {
            Publish(site, "0.6.0");
            Assert.Equal("up-to-date", await Make(box).CheckAsync(() => false, (_, _) => Assert.Fail("installed"), true, default));
            site.Files.Remove("/versions.json");
            Assert.Equal("failed", await Make(box).CheckAsync(() => false, (_, _) => Assert.Fail("installed"), true, default));
        }
    }

    [Fact]
    public void OnlyHttps()
    {
        const string json = """{"apps":{"MaxaBackup":{"version":"1.0.0","url":"URL","sha256":"","size":1}}}""";
        Assert.Null(Updater.Parse(json.Replace("URL", "http://maxasoft.app/x.exe"), new Version(0, 6, 0)));
        Assert.NotNull(Updater.Parse(json.Replace("URL", "https://maxasoft.app/x.exe"), new Version(0, 6, 0)));
        Assert.Null(Updater.Parse(json.Replace("URL", "https://maxasoft.app/x.exe"), new Version(1, 0, 0)));
    }

    /// <summary>The real script with small stand-ins for the installers: the version that does not start is taken back.</summary>
    [Fact]
    public void TheScript_IsValidPowerShell_AndHasTheWayBack()
    {
        using var box = new Sandbox();
        var script = Make(box).Script(@"C:\it's\new.exe", "0.6.1", @"C:\old.exe");
        Assert.Contains(@"'C:\it''s\new.exe'", script);
        Assert.True(script.IndexOf("0.6.1 started", StringComparison.Ordinal) < script.IndexOf(@"C:\old.exe", StringComparison.Ordinal));
        Assert.EndsWith("Start-Service MaxaBackup -ErrorAction SilentlyContinue" + Environment.NewLine, script);
        var file = Path.Combine(box.Root, "s.ps1");
        File.WriteAllText(file, script, new UTF8Encoding(true));
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
            $"-NoProfile -Command \"$e=$null; [void][Management.Automation.Language.Parser]::ParseFile('{file}',[ref]$null,[ref]$e); exit $e.Count\"") { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}
