using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MaxaBackup.Core.Infrastructure;

namespace MaxaBackup.Core.Update;

/// <summary>
/// The signature that goes with an installer (file "MaxaBackup-Setup-x.y.z.exe.sig").
/// Made by tools\MaxaSign with the Maxa Soft update key when the version is built.
/// </summary>
public sealed class UpdateSignature
{
    public int Format { get; set; } = 1;
    public string Product { get; set; } = "MaxaBackup";
    public string Version { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>Which key signed (first 16 hex characters of the SHA-256 of its public key).</summary>
    public string KeyId { get; set; } = "";
    /// <summary>ECDSA P-256 / SHA-256 signature, base64.</summary>
    public string Signature { get; set; } = "";
}

/// <summary>
/// Updating a MaxaBackup on another computer: the service runs an installer only if it is signed with a
/// Maxa Soft update key that the program knows (public keys below) and only if it is a newer version.
/// The private key never ships with the program.
/// </summary>
public static class UpdatePackage
{
    /// <summary>Public keys (SubjectPublicKeyInfo, base64) whose signatures are accepted.</summary>
    public static readonly IReadOnlyList<string> TrustedKeys = new[]
    {
        // Maxa Soft update key 1, made on 07.12.2026.
        // Key id CC787FB4746DEE26.
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEW4Xeio5FPPZLJlbm/5oeNPabLevGM0hJkuTBl536+KSx1tBUUkDMvkQspKuNY71MHemkViNfpHngSqCnFBWYbA==",
    };

    public const string SetupPattern = "MaxaBackup-Setup-*.exe";
    public const string SignatureExtension = ".sig";

    public static string KeyId(byte[] publicKey) => Convert.ToHexString(SHA256.HashData(publicKey))[..16];

    private static byte[] Payload(string version, long size, string sha256) =>
        Encoding.UTF8.GetBytes($"MaxaBackup/update/v1\n{version}\n{size}\n{sha256.ToUpperInvariant()}");

    public static UpdateSignature Sign(byte[] file, string version, ECDsa key)
    {
        var sha = Convert.ToHexString(SHA256.HashData(file));
        var pub = key.ExportSubjectPublicKeyInfo();
        return new UpdateSignature
        {
            Version = version,
            Size = file.LongLength,
            Sha256 = sha,
            KeyId = KeyId(pub),
            Signature = Convert.ToBase64String(key.SignData(Payload(version, file.LongLength, sha), HashAlgorithmName.SHA256)),
        };
    }

    /// <summary>"0.2.4" or "0.2.4+abc" → 0.2.4; null if it is not a version.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var plain = text.Split('+', '-')[0].Trim().TrimStart('v', 'V');
        return System.Version.TryParse(plain, out var v) ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : null;
    }

    /// <summary>Checks an installer before it is run. Returns null if it may be installed, otherwise why not.</summary>
    public static string? Check(byte[]? file, UpdateSignature? sig, Version current, IEnumerable<string> trustedKeys, out Version? newVersion)
    {
        newVersion = null;
        if (file is null || file.Length == 0) return "No installer was sent.";
        if (sig is null || sig.Format != 1 || sig.Product != "MaxaBackup") return "The installer has no valid Maxa Soft signature.";
        newVersion = ParseVersion(sig.Version);
        if (newVersion is null) return "The signature has no valid version.";
        if (sig.Size != file.LongLength) return "The installer was changed or not fully received (size).";
        var sha = Convert.ToHexString(SHA256.HashData(file));
        if (!string.Equals(sha, sig.Sha256, StringComparison.OrdinalIgnoreCase)) return "The installer was changed or not fully received (checksum).";

        byte[] signature;
        try { signature = Convert.FromBase64String(sig.Signature); }
        catch (FormatException) { return "The installer has no valid Maxa Soft signature."; }

        var payload = Payload(sig.Version, sig.Size, sha);
        var valid = false;
        foreach (var keyText in trustedKeys)
        {
            try
            {
                using var key = ECDsa.Create();
                key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(keyText), out _);
                if (key.VerifyData(payload, signature, HashAlgorithmName.SHA256)) { valid = true; break; }
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException) { }
        }
        if (!valid) return "The installer is not signed by Maxa Soft. It was not run.";
        if (newVersion <= current) return $"Version {newVersion} is not newer than the installed {current}.";
        return null;
    }

    public static UpdateSignature? LoadSignature(string sigFile)
    {
        try { return JsonStore.Load<UpdateSignature>(sigFile); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The newest signed installer in a folder (installer + its .sig), or null.</summary>
    public static (string Setup, UpdateSignature Signature, Version Version)? FindNewest(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        (string, UpdateSignature, Version)? best = null;
        foreach (var setup in Directory.EnumerateFiles(folder, SetupPattern))
        {
            var sig = LoadSignature(setup + SignatureExtension);
            var v = ParseVersion(sig?.Version);
            if (sig is null || v is null) continue;
            if (best is null || v > best.Value.Item3) best = (setup, sig, v);
        }
        return best;
    }
}
