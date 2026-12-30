using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MaxaBackup.Core.Infrastructure;

namespace MaxaBackup.Core.Update;

/// <summary>
/// Quiet automatic update (0.6.0). At its start and once a day the service reads the common file with the
/// versions of all Maxa Soft programs on maxasoft.app. A newer MaxaBackup is downloaded together with its .sig and
/// is accepted only with the Maxa Soft update key (<see cref="UpdatePackage"/>), whatever the site says. It is
/// installed when nothing runs. A helper script waits until the new version reports that it started; if it does
/// not, the previous version is installed again.
/// </summary>
public sealed class Updater
{
    public const string App = "MaxaBackup";

    public static string VersionsUrl => Environment.GetEnvironmentVariable("MAXABACKUP_VERSIONS_URL") is { Length: > 0 } u ? u : "https://maxasoft.app/versions.json";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private readonly string _folder, _keptSetups, _dataDir;
    private readonly Version _current;
    private readonly IEnumerable<string> _keys;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _one = new(1, 1);
    private (string File, Entry Entry)? _ready;

    /// <param name="dataDir">C:\ProgramData\MaxaBackup: only administrators may write there.</param>
    /// <param name="keptSetups">Where the installer keeps itself and its .sig (Program Files\MaxaBackup\update).</param>
    public Updater(string dataDir, string keptSetups, Version current, Action<string>? log = null, IEnumerable<string>? keys = null)
    {
        _dataDir = dataDir;
        _folder = Path.Combine(dataDir, "update-auto");
        _keptSetups = keptSetups;
        _current = current;
        _log = log ?? (_ => { });
        _keys = keys ?? UpdatePackage.TrustedKeys;
    }

    public sealed class Entry
    {
        public string Version { get; set; } = "";
        public string Url { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public long Size { get; set; }
    }

    /// <summary>Kept between two checks: the last answer of the site and the version tried last.</summary>
    public sealed class State
    {
        public string Url { get; set; } = "";
        public string ETag { get; set; } = "";
        public string Body { get; set; } = "";
        public string TriedVersion { get; set; } = "";
        public DateTime TriedUtc { get; set; }
    }

    private string StateFile => Path.Combine(_folder, "check.json");

    private State LoadState()
    {
        try { return JsonStore.LoadOrNew<State>(StateFile); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new State(); }
    }

    /// <summary>A day, a little earlier or later, so that the computers do not ask all at once.</summary>
    public static TimeSpan NextCheck() => TimeSpan.FromHours(24) + TimeSpan.FromMinutes(Random.Shared.Next(-120, 121));

    /// <summary>
    /// A version that was installed but is not the one running did not start and was taken back. It is not tried
    /// again by itself for a week (otherwise: install, go back, install… without end).
    /// </summary>
    public static bool TriedRecently(State state, string version, DateTime nowUtc) =>
        state.TriedVersion == version && nowUtc - state.TriedUtc < TimeSpan.FromDays(7);

    /// <summary>The entry of MaxaBackup when it is newer than <paramref name="current"/> and comes over https.</summary>
    public static Entry? Parse(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("apps", out var apps) || !apps.TryGetProperty(App, out var e)) return null;
        var entry = e.Deserialize<Entry>(JsonStore.Options);
        if (entry is null || UpdatePackage.ParseVersion(entry.Version) is not { } v || v <= current) return null;
        return Uri.TryCreate(entry.Url, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.IsLoopback) ? entry : null;
    }

    /// <summary>One small request with only the name and the version; the file comes back only when it has changed.</summary>
    private async Task<(bool Ok, Entry? Entry)> ReadAsync(CancellationToken ct)
    {
        try
        {
            var state = LoadState();
            var known = state.Url == VersionsUrl && state.Body.Length > 0 && state.ETag.Length > 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, VersionsUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", $"{App}/{_current}");
            if (known) request.Headers.TryAddWithoutValidation("If-None-Match", state.ETag);
            using var response = await Http.SendAsync(request, ct);
            string body;
            if (known && response.StatusCode == System.Net.HttpStatusCode.NotModified) body = state.Body;
            else
            {
                response.EnsureSuccessStatusCode();
                body = await response.Content.ReadAsStringAsync(ct);
            }
            var entry = Parse(body, _current);
            if (body != state.Body || state.Url != VersionsUrl)
            {
                state.Url = VersionsUrl;
                state.ETag = response.Headers.TryGetValues("ETag", out var tags) ? tags.FirstOrDefault() ?? "" : "";
                state.Body = body;
                JsonStore.Save(StateFile, state);
            }
            return (true, entry);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or IOException or UnauthorizedAccessException
                                   || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log("Update check: " + ex.Message);
            return (false, null);
        }
    }

    /// <summary>
    /// Checks, downloads and, when <paramref name="inUse"/> is false, installs through <paramref name="install"/>.
    /// </summary>
    /// <param name="byHand">"Check for updates" was pressed: also a version that failed lately is tried.</param>
    /// <returns>"up-to-date", "waiting x", "installing x", "tried x", "failed" or "busy".</returns>
    public async Task<string> CheckAsync(Func<bool> inUse, Action<string, string> install, bool byHand, CancellationToken ct)
    {
        if (!await _one.WaitAsync(0, ct)) return "busy";
        try
        {
            var (ok, entry) = await ReadAsync(ct);
            if (!ok) return "failed";
            if (entry is null) return "up-to-date";
            if (!byHand && TriedRecently(LoadState(), entry.Version, DateTime.UtcNow)) return "tried " + entry.Version;
            var file = await DownloadAsync(entry, ct);
            if (file is null) return "failed";
            _ready = (file, entry);
            return Install(inUse, install) ? "installing " + entry.Version : "waiting " + entry.Version;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log("Update: " + ex.Message);
            return "failed";
        }
        finally { _one.Release(); }
    }

    /// <summary>Installs a version that waited until nothing runs. Asks nothing on the network.</summary>
    public async Task<bool> InstallReadyAsync(Func<bool> inUse, Action<string, string> install, CancellationToken ct)
    {
        if (_ready is null || !await _one.WaitAsync(0, ct)) return false;
        try { return Install(inUse, install); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log("Update: " + ex.Message); return false; }
        finally { _one.Release(); }
    }

    private bool Install(Func<bool> inUse, Action<string, string> install)
    {
        if (_ready is not { } ready || inUse()) return false;
        _ready = null;
        // The last look right before it runs: an antivirus may have emptied the file meanwhile.
        if (Refused(ready.File, ready.Entry) is { } why) { _log($"Update {ready.Entry.Version} not installed: {why}"); Forget(ready.File); return false; }
        var state = LoadState();
        state.TriedVersion = ready.Entry.Version;
        state.TriedUtc = DateTime.UtcNow;
        JsonStore.Save(StateFile, state);
        _log($"Update {_current} -> {ready.Entry.Version} is being installed");
        install(ready.File, ready.Entry.Version);
        return true;
    }

    private async Task<string?> DownloadAsync(Entry entry, CancellationToken ct)
    {
        Directory.CreateDirectory(_folder);
        var version = UpdatePackage.ParseVersion(entry.Version)!; // never a path from the site
        var file = Path.Combine(_folder, $"{App}-Setup-{version}.exe");
        if (File.Exists(file) && Refused(file, entry) is null) return file;
        foreach (var old in Directory.EnumerateFiles(_folder, $"{App}-Setup-*")) Forget(old);
        foreach (var (url, target) in new[] { (entry.Url + UpdatePackage.SignatureExtension, file + UpdatePackage.SignatureExtension), (entry.Url, file) })
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var from = await response.Content.ReadAsStreamAsync(ct);
            await using var to = File.Create(target);
            await from.CopyToAsync(to, ct);
        }
        if (Refused(file, entry) is not { } why) { _log($"Update {version} downloaded and checked"); return file; }
        _log($"Update {version} refused: {why}");
        Forget(file);
        return null;
    }

    private static void Forget(string file)
    {
        foreach (var f in new[] { file, file + UpdatePackage.SignatureExtension })
            try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Null when the file is the one the site names and Maxa Soft signed it for a newer version.</summary>
    private string? Refused(string file, Entry entry)
    {
        if (!File.Exists(file)) return "the file is gone";
        var bytes = File.ReadAllBytes(file);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), entry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase)) return "empty, cut or changed file";
        var error = UpdatePackage.Check(bytes, UpdatePackage.LoadSignature(file + UpdatePackage.SignatureExtension), _current, _keys, out var version);
        return error ?? (version == UpdatePackage.ParseVersion(entry.Version) ? null : "the signature is for another version");
    }

    private string Mark(string version) => Path.Combine(_folder, $"started-{version}.ok");

    /// <summary>This version runs: the script that installed it may stop waiting.</summary>
    public void MarkStarted()
    {
        try
        {
            Directory.CreateDirectory(_folder);
            foreach (var old in Directory.EnumerateFiles(_folder, "started-*.ok")) File.Delete(old);
            File.WriteAllText(Mark(_current.ToString()), DateTime.UtcNow.ToString("o"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Update mark: " + ex.Message); }
    }

    /// <summary>The script that outlives the service: install, wait up to 3 minutes for the mark, otherwise go back.</summary>
    internal string Script(string setup, string version, string? previous)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        const string silent = "'/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOCANCEL'";
        var s = new StringBuilder();
        s.AppendLine("$ErrorActionPreference = 'Continue'");
        s.AppendLine($"function Write-Step($m) {{ Add-Content -LiteralPath {Q(Path.Combine(_folder, "update.log"))} -Encoding UTF8 -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $m) }}");
        s.AppendLine($"Remove-Item -LiteralPath {Q(Mark(version))} -ErrorAction SilentlyContinue");
        s.AppendLine($"Write-Step 'Installing {version}'");
        s.AppendLine($"$p = Start-Process -FilePath {Q(setup)} -ArgumentList {silent} -Wait -PassThru");
        s.AppendLine("Write-Step ('Installer exit code ' + $p.ExitCode)");
        s.AppendLine($"for ($i = 0; $i -lt 36 -and -not (Test-Path -LiteralPath {Q(Mark(version))}); $i++) {{ Start-Sleep -Seconds 5 }}");
        s.AppendLine($"if (Test-Path -LiteralPath {Q(Mark(version))}) {{ Write-Step '{version} started'; exit }}");
        if (previous is null) s.AppendLine($"Write-Step '{version} did not start; there is no previous installer to go back to'");
        else
        {
            s.AppendLine($"Write-Step '{version} did not start, going back'");
            s.AppendLine($"$p = Start-Process -FilePath {Q(previous)} -ArgumentList {silent} -Wait -PassThru");
            s.AppendLine("Write-Step ('Previous version installed, exit code ' + $p.ExitCode)");
        }
        // Whatever happened, the backups go on.
        s.AppendLine("Start-Service MaxaBackup -ErrorAction SilentlyContinue");
        return s.ToString();
    }

    /// <summary>Starts the script. The installer replaces the kept setup, so the present one is set aside first.</summary>
    public void Apply(string setup, string version)
    {
        string? previous = null;
        if (UpdatePackage.FindNewest(_keptSetups) is { } kept)
        {
            var back = Path.Combine(_folder, "previous");
            Directory.CreateDirectory(back);
            foreach (var old in Directory.EnumerateFiles(back)) File.Delete(old);
            previous = Path.Combine(back, Path.GetFileName(kept.Setup));
            File.Copy(kept.Setup, previous, true);
            File.Copy(kept.Setup + UpdatePackage.SignatureExtension, previous + UpdatePackage.SignatureExtension, true);
        }
        var script = Path.Combine(_folder, "install-update.ps1");
        File.WriteAllText(script, Script(setup, version, previous), new UTF8Encoding(true));
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"") { UseShellExecute = false, CreateNoWindow = true });
    }
}
