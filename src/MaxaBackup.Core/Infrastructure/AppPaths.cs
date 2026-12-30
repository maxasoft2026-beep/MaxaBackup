namespace MaxaBackup.Core.Infrastructure;

/// <summary>Where MaxaBackup keeps its own files on this machine.</summary>
public static class AppPaths
{
    /// <summary>Overridable for tests.</summary>
    public static string DataDirectory { get; set; } = DefaultDataDirectory();

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string StateFile => Path.Combine(DataDirectory, "state.json");
    public static string HistoryFile => Path.Combine(DataDirectory, "history.jsonl");
    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Remote management: on/off, port, paired computers (written only by the service).</summary>
    public static string RemoteFile => Path.Combine(DataDirectory, "remote.json");

    /// <summary>The service's own certificate for remote management, encrypted with DPAPI (machine).</summary>
    public static string RemoteIdentityFile => Path.Combine(DataDirectory, "remote-identity.bin");

    /// <summary>Name of the control pipe between the window and the service (another name in test mode).</summary>
    public static string PipeName { get; set; } = "MaxaBackup.Control";

    /// <summary>
    /// Test mode of the service started by hand with --test-data (never as a Windows service):
    /// own data folder and pipe, remote management only on 127.0.0.1, no firewall changes.
    /// </summary>
    public static bool TestMode { get; set; }

    private static string DefaultDataDirectory()
    {
        // C:\ProgramData\MaxaBackup on Windows: shared by the service (SYSTEM) and the window.
        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrEmpty(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(root, "MaxaBackup");
    }
}

public static class NameUtil
{
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars()
        .Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).Distinct().ToArray();

    /// <summary>A name that is safe as a folder or file name on Windows and on a NAS.</summary>
    public static string SafeFileName(string name)
    {
        var chars = name.Trim().Select(c => Invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        var s = new string(chars).Trim(' ', '.');
        return string.IsNullOrEmpty(s) ? "Backup" : s;
    }

    public static string Timestamp(DateTime utc) => utc.ToLocalTime().ToString("yyyyMMdd-HHmmss");
}
