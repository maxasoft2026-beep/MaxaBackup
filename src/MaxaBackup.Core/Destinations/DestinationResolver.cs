using System.ComponentModel;
using System.Runtime.InteropServices;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Destinations;

/// <summary>An opened destination. Dispose to disconnect (network folders).</summary>
public sealed class OpenedDestination : IDisposable
{
    private readonly Action? _onDispose;

    public OpenedDestination(string root, Action? onDispose = null)
    {
        Root = root;
        LimitedNames = Engines.StoredNames.IsLimited(root);
        _onDispose = onDispose;
    }

    /// <summary>The folder the task folders are written into.</summary>
    public string Root { get; }

    /// <summary>Names there may have only 255 bytes (0.5.1).</summary>
    public bool LimitedNames { get; init; }

    public void Dispose() => _onDispose?.Invoke();
}

/// <summary>Thrown when a destination is temporarily not there (external disk not connected): a reminder, not an error.</summary>
public sealed class DestinationUnavailableException(string message) : Exception(message);

public interface IDestinationResolver
{
    OpenedDestination Open(BackupTarget target);

    /// <summary>True when the target's place is there now (used for "run when the disk is connected").</summary>
    bool IsAvailable(BackupTarget target);
}

public sealed class DestinationResolver : IDestinationResolver
{
    public bool IsAvailable(BackupTarget target)
    {
        try
        {
            return target.Kind switch
            {
                DestinationKind.ExternalDrive => FindExternalRoot(target) is not null,
                DestinationKind.NetworkShare => true, // checked when connecting
                _ => Directory.Exists(GetRootFolder(target.Path)),
            };
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// The path whose disk holds the copies, without connecting to anything (0.5.0): an external disk is found
    /// by its serial, because its letter can change. Null when that disk is not connected.
    /// </summary>
    public string? DiskPath(BackupTarget target) =>
        target.Kind == DestinationKind.ExternalDrive ? FindExternalRoot(target) : target.Path;

    public OpenedDestination Open(BackupTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Path) && target.Kind != DestinationKind.ExternalDrive)
            throw new InvalidOperationException("The destination folder is not set.");

        switch (target.Kind)
        {
            case DestinationKind.LocalFolder:
                Directory.CreateDirectory(target.Path);
                return new OpenedDestination(target.Path);

            case DestinationKind.GoogleDrive:
                // The folder of "Google Drive for desktop": if its drive is missing, the program is not running.
                if (!Directory.Exists(GetRootFolder(target.Path)))
                    throw new InvalidOperationException($"Google Drive folder not found ({target.Path}). Is Google Drive for desktop running and signed in?");
                Directory.CreateDirectory(target.Path);
                return new OpenedDestination(target.Path);

            case DestinationKind.ExternalDrive:
            {
                var root = FindExternalRoot(target)
                    ?? throw new DestinationUnavailableException("The external disk is not connected.");
                var relative = StripDrive(target.Path);
                var folder = Path.Combine(root, relative);
                Directory.CreateDirectory(folder);
                return new OpenedDestination(folder);
            }

            case DestinationKind.NetworkShare:
                return OpenNetworkShare(target);

            default:
                throw new NotSupportedException(target.Kind.ToString());
        }
    }

    private static string GetRootFolder(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        return string.IsNullOrEmpty(root) ? path : root;
    }

    private static string StripDrive(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "MaxaBackup";
        var root = Path.GetPathRoot(path);
        return string.IsNullOrEmpty(root) ? path : path[root.Length..];
    }

    /// <summary>Finds the disk by its volume serial (its letter can change); without a serial, uses the path.</summary>
    private static string? FindExternalRoot(BackupTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.VolumeSerial))
        {
            var root = GetRootFolder(target.Path);
            return Directory.Exists(root) ? root : null;
        }
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady) continue;
            var serial = VolumeInfo.GetSerial(drive.RootDirectory.FullName);
            if (serial is not null && string.Equals(serial, target.VolumeSerial, StringComparison.OrdinalIgnoreCase))
                return drive.RootDirectory.FullName;
        }
        return null;
    }

    /// <summary>How many use each share now: only the last one disconnects, so a look at the restore points does not break a running backup (0.8.0).</summary>
    private static readonly Dictionary<string, int> Shares = new(StringComparer.OrdinalIgnoreCase);

    internal static void Hold(string share) { lock (Shares) Shares[share] = Shares.GetValueOrDefault(share) + 1; }

    /// <returns>True when nobody uses the share any more.</returns>
    internal static bool Release(string share)
    {
        lock (Shares)
        {
            var left = Shares.GetValueOrDefault(share) - 1;
            if (left > 0) { Shares[share] = left; return false; }
            Shares.Remove(share);
            return true;
        }
    }

    private static OpenedDestination OpenNetworkShare(BackupTarget target)
    {
        var path = target.Path;
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(target.NetworkUser))
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            return new OpenedDestination(path);
        }

        // Connect to \\server\share with the NAS user, WITHOUT a drive letter: a virus that looks for
        // mapped drives (Z:) does not see the copies.
        var share = ShareRoot(path);
        var password = SecretProtector.Unprotect(target.NetworkPasswordProtected);
        var resource = new NativeMethods.NetResource { Type = NativeMethods.ResourceTypeDisk, RemoteName = share };
        void Leave() { lock (Shares) if (Release(share)) NativeMethods.WNetCancelConnection2(share, 0, true); }
        lock (Shares)
        {
            var code = NativeMethods.WNetAddConnection2(ref resource, password, target.NetworkUser, 0);
            if (code != 0 && code != NativeMethods.ErrorSessionCredentialConflict)
                throw new InvalidOperationException($"Cannot connect to {share}: {new Win32Exception(code).Message}");
            Hold(share);
        }
        try { Directory.CreateDirectory(path); }
        catch { Leave(); throw; }
        return new OpenedDestination(path, Leave);
    }

    /// <summary>\\server\share\a\b → \\server\share</summary>
    internal static string ShareRoot(string uncPath)
    {
        var parts = uncPath.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new ArgumentException($"Not a network path: {uncPath}");
        return $@"\\{parts[0]}\{parts[1]}";
    }

    private static class NativeMethods
    {
        public const int ResourceTypeDisk = 1;
        public const int ErrorSessionCredentialConflict = 1219;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct NetResource
        {
            public int Scope;
            public int Type;
            public int DisplayType;
            public int Usage;
            public string? LocalName;
            public string? RemoteName;
            public string? Comment;
            public string? Provider;
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        public static extern int WNetAddConnection2(ref NetResource netResource, string? password, string? username, int flags);

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        public static extern int WNetCancelConnection2(string name, int flags, bool force);
    }
}

public static class VolumeInfo
{
    /// <summary>Volume serial as Windows shows it ("1A2B-3C4D"), or null.</summary>
    public static string? GetSerial(string rootPath)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!GetVolumeInformation(rootPath, null, 0, out var serial, out _, out _, null, 0)) return null;
        return $"{serial >> 16:X4}-{serial & 0xFFFF:X4}";
    }

    /// <summary>True when both paths are on the same drive letter / root (copy does not protect against disk failure).</summary>
    public static bool SameRoot(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformation(string rootPathName, char[]? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags,
        char[]? fileSystemNameBuffer, int fileSystemNameSize);
}
