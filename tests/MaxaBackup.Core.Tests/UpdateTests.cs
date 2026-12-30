using System.Security.Cryptography;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Update;

namespace MaxaBackup.Core.Tests;

public class UpdateTests
{
    private static readonly byte[] File = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
    private static readonly Version Installed = new(0, 2, 3);

    private static (ECDsa Key, string[] Trusted) NewKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key, new[] { Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) });
    }

    [Fact]
    public void SignedNewerInstallerIsAccepted()
    {
        var (key, trusted) = NewKey();
        var sig = UpdatePackage.Sign(File, "0.2.4", key);
        Assert.Null(UpdatePackage.Check(File, sig, Installed, trusted, out var v));
        Assert.Equal(new Version(0, 2, 4), v);
    }

    [Fact]
    public void ChangedInstallerIsRefused()
    {
        var (key, trusted) = NewKey();
        var sig = UpdatePackage.Sign(File, "0.2.4", key);
        var changed = (byte[])File.Clone();
        changed[100] ^= 1;
        Assert.NotNull(UpdatePackage.Check(changed, sig, Installed, trusted, out _));
        Assert.NotNull(UpdatePackage.Check(File[..^1], sig, Installed, trusted, out _));
    }

    [Fact]
    public void ChangedSignatureFieldsAreRefused()
    {
        var (key, trusted) = NewKey();
        var sig = UpdatePackage.Sign(File, "0.2.4", key);
        sig.Version = "9.9.9"; // a newer version claimed without a new signature
        Assert.NotNull(UpdatePackage.Check(File, sig, Installed, trusted, out _));
        Assert.NotNull(UpdatePackage.Check(File, null, Installed, trusted, out _));
        Assert.NotNull(UpdatePackage.Check(null, UpdatePackage.Sign(File, "0.2.4", key), Installed, trusted, out _));
    }

    [Fact]
    public void ForeignKeyIsRefused()
    {
        var (_, trusted) = NewKey();
        var (other, _) = NewKey();
        var sig = UpdatePackage.Sign(File, "0.2.4", other);
        Assert.Contains("not signed", UpdatePackage.Check(File, sig, Installed, trusted, out _));
    }

    [Fact]
    public void SameOrOlderVersionIsRefused()
    {
        var (key, trusted) = NewKey();
        Assert.NotNull(UpdatePackage.Check(File, UpdatePackage.Sign(File, "0.2.3", key), Installed, trusted, out _));
        Assert.NotNull(UpdatePackage.Check(File, UpdatePackage.Sign(File, "0.1.9", key), Installed, trusted, out _));
    }

    [Fact]
    public void ProgramKnowsTheMaxaSoftKey()
    {
        Assert.NotEmpty(UpdatePackage.TrustedKeys);
        foreach (var k in UpdatePackage.TrustedKeys)
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(k), out _);
            Assert.Equal(256, key.KeySize);
        }
    }

    [Fact]
    public void VersionsAreRead()
    {
        Assert.Equal(new Version(0, 2, 4), UpdatePackage.ParseVersion("0.2.4+c76ef2e"));
        Assert.Equal(new Version(1, 0, 0), UpdatePackage.ParseVersion("v1.0"));
        Assert.Null(UpdatePackage.ParseVersion("abc"));
        Assert.Null(UpdatePackage.ParseVersion(null));
    }

    [Fact]
    public void NewestSignedInstallerInFolderIsFound()
    {
        var (key, _) = NewKey();
        var dir = Directory.CreateTempSubdirectory("mbupd").FullName;
        try
        {
            foreach (var v in new[] { "0.2.4", "0.2.10" })
            {
                var path = Path.Combine(dir, $"MaxaBackup-Setup-{v}.exe");
                System.IO.File.WriteAllBytes(path, File);
                JsonStore.Save(path + UpdatePackage.SignatureExtension, UpdatePackage.Sign(File, v, key));
            }
            System.IO.File.WriteAllBytes(Path.Combine(dir, "MaxaBackup-Setup-9.0.0.exe"), File); // no signature: ignored
            var found = UpdatePackage.FindNewest(dir);
            Assert.NotNull(found);
            Assert.Equal(new Version(0, 2, 10), found!.Value.Version);
        }
        finally { Directory.Delete(dir, true); }
    }
}
