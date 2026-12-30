using System.Security.Cryptography;

namespace MaxaBackup.Core.Hashing;

/// <summary>Fingerprints of a file: SHA-256 (our own check) and CRC32 (what 7-Zip stores for every file).</summary>
public sealed record FileFingerprint(string Sha256, uint Crc32, long Length);

public static class FileHasher
{
    private const int BufferSize = 1 << 20;

    /// <param name="onRead">Optional: called after every block with the bytes read so far (progress in the window).</param>
    public static FileFingerprint Compute(string path, CancellationToken ct = default, Action<long>? onRead = null)
    {
        using var stream = OpenShared(path);
        return Compute(stream, ct, onRead);
    }

    public static FileFingerprint Compute(Stream stream, CancellationToken ct = default, Action<long>? onRead = null)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var crc = new Crc32();
        var buffer = new byte[BufferSize];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.AppendData(buffer, 0, read);
            crc.Append(buffer.AsSpan(0, read));
            total += read;
            onRead?.Invoke(total);
        }
        return new FileFingerprint(Convert.ToHexString(sha.GetHashAndReset()), crc.Value, total);
    }

    /// <summary>
    /// Copies a file and fingerprints the bytes that were read, in one pass.
    /// The caller then reads the copy again and compares (mandatory check).
    /// </summary>
    public static FileFingerprint CopyWithFingerprint(string source, string destination, CancellationToken ct = default, Action<long>? onRead = null)
    {
        using var input = OpenShared(source);
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var crc = new Crc32();
        var buffer = new byte[BufferSize];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
            sha.AppendData(buffer, 0, read);
            crc.Append(buffer.AsSpan(0, read));
            total += read;
            onRead?.Invoke(total);
        }
        output.Flush(flushToDisk: true);
        return new FileFingerprint(Convert.ToHexString(sha.GetHashAndReset()), crc.Value, total);
    }

    /// <summary>Opens a file for reading while other programs may still have it open.</summary>
    public static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.SequentialScan);
}

/// <summary>CRC-32 (IEEE 802.3), the same as 7-Zip and ZIP use.</summary>
public sealed class Crc32
{
    private static readonly uint[] Table = BuildTable();
    private uint _crc = 0xFFFFFFFFu;

    public uint Value => ~_crc;

    public void Append(ReadOnlySpan<byte> data)
    {
        var crc = _crc;
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        _crc = crc;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }
}
