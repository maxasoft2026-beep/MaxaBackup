using System.Security.Cryptography;
using System.Text;

namespace MaxaBackup.Core.Engines;

/// <summary>
/// Shorter names for copies on a network place (0.5.1). A NAS usually allows 255 BYTES in a name, and a
/// Cyrillic letter takes two, so a name Windows accepts can be refused there. Only the copy gets the shorter
/// name; the index keeps it next to the real one, and a restore gives the real name back.
/// </summary>
public static class StoredNames
{
    /// <summary>Room is left for what we add ourselves: "~v20261206-153000-1~deleted" and ".mbpart".</summary>
    internal const int MaxBytes = 200;

    /// <summary>True when the names of this place have the limit: "\\nas\share" or a mapped network drive.</summary>
    public static bool IsLimited(string root)
    {
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) return !root.StartsWith(@"\\?\", StringComparison.Ordinal) || root.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase);
        try { return Path.GetPathRoot(root) is { Length: > 0 } r && new DriveInfo(r).DriveType == DriveType.Network; }
        catch (Exception) { return false; }
    }

    /// <summary>"Folder/Very long name….pdf" → "Folder/Very lo~1a2b3c4d.pdf". The same name always gives the same result.</summary>
    public static string Shorten(string relativePath)
    {
        if (Encoding.UTF8.GetByteCount(relativePath) <= MaxBytes) return relativePath;
        var parts = relativePath.Split('/');
        for (var i = 0; i < parts.Length; i++) parts[i] = ShortenName(parts[i], isFile: i == parts.Length - 1);
        return string.Join('/', parts);
    }

    private static string ShortenName(string name, bool isFile)
    {
        if (Encoding.UTF8.GetByteCount(name) <= MaxBytes) return name;
        // Only a real extension is kept, not the end of a sentence with a dot in it.
        var ext = isFile ? Path.GetExtension(name) : "";
        if (ext.Length > 12 || ext.Contains(' ')) ext = "";
        // Windows does not tell upper from lower case, so neither does the mark.
        var mark = "~" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToLowerInvariant())))[..8].ToLowerInvariant();
        var room = MaxBytes - Encoding.UTF8.GetByteCount(mark + ext);
        var text = new StringBuilder();
        foreach (var rune in name[..^ext.Length].EnumerateRunes())
        {
            room -= rune.Utf8SequenceLength;
            if (room < 0) break;
            text.Append(rune.ToString());
        }
        return text.ToString().TrimEnd(' ', '.') + mark + ext;
    }
}
