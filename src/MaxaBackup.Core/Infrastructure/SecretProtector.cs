using System.Security.Cryptography;
using System.Text;

namespace MaxaBackup.Core.Infrastructure;

/// <summary>
/// Encrypts passwords (NAS, e-mail, archive) with Windows DPAPI, machine scope,
/// so the service (SYSTEM) and the window on the same machine can read them,
/// and a copy of settings.json on another machine is useless.
/// </summary>
public static class SecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MaxaBackup/secret/v1");
    private const string Prefix = "dpapi:";
    private const string PlainPrefix = "plain:"; // only off Windows, for tests

    public static string? Protect(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return null;
        var bytes = Encoding.UTF8.GetBytes(secret);
        if (OperatingSystem.IsWindows())
        {
            var data = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.LocalMachine);
            return Prefix + Convert.ToBase64String(data);
        }
        return PlainPrefix + Convert.ToBase64String(bytes);
    }

    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        if (stored.StartsWith(Prefix, StringComparison.Ordinal))
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("DPAPI secrets can only be read on Windows.");
            var data = ProtectedData.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]), Entropy, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(data);
        }
        if (stored.StartsWith(PlainPrefix, StringComparison.Ordinal))
            return Encoding.UTF8.GetString(Convert.FromBase64String(stored[PlainPrefix.Length..]));
        throw new FormatException("Unknown secret format.");
    }

    /// <summary>
    /// Encrypts the new passwords that came from a window (…New fields) on this computer and clears them,
    /// so they are never written to disk in plain text. Called by the service before every save.
    /// </summary>
    public static void ProtectNewSecrets(Model.AppSettings settings)
    {
        foreach (var target in settings.Jobs.SelectMany(j => j.Targets))
        {
            if (!string.IsNullOrEmpty(target.ArchivePasswordNew)) target.ArchivePasswordProtected = Protect(target.ArchivePasswordNew);
            if (!string.IsNullOrEmpty(target.NetworkPasswordNew)) target.NetworkPasswordProtected = Protect(target.NetworkPasswordNew);
            target.ArchivePasswordNew = null;
            target.NetworkPasswordNew = null;
        }
        if (!string.IsNullOrEmpty(settings.Email.PasswordNew)) settings.Email.PasswordProtected = Protect(settings.Email.PasswordNew);
        settings.Email.PasswordNew = null;
    }
}
