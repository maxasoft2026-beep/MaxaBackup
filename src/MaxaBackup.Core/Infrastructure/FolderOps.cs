namespace MaxaBackup.Core.Infrastructure;

/// <summary>"New folder" in the folder picker (0.2.5): done by the service of the managed computer.</summary>
public static class FolderOps
{
    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Null when the name can be a folder name on Windows, otherwise the reason (English, for the window).</summary>
    public static string? CheckName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Type a name for the new folder.";
        if (name != name.Trim() || name.EndsWith('.')) return "A folder name cannot start or end with a space or end with a dot.";
        if (name is "." or "..") return "This name cannot be used.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
            return "A folder name cannot contain \\ / : * ? \" < > |";
        if (name.Length > 200) return "The name is too long.";
        var stem = name.Split('.')[0];
        if (ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase)) return "Windows does not allow this name.";
        return null;
    }

    /// <summary>Creates &lt;parent&gt;\&lt;name&gt;. Returns the new folder, or throws with a message for the window.</summary>
    public static string CreateChild(string? parent, string? name)
    {
        if (string.IsNullOrWhiteSpace(parent) || !Path.IsPathFullyQualified(parent))
            throw new InvalidOperationException("Open a folder first (a full path, e.g. D:\\Backup).");
        if (CheckName(name) is { } error) throw new InvalidOperationException(error);
        if (!Directory.Exists(parent)) throw new InvalidOperationException("The folder does not exist: " + parent);
        var path = Path.Combine(parent, name!);
        if (Directory.Exists(path) || File.Exists(path)) throw new InvalidOperationException("There is already a folder or file with this name.");
        Directory.CreateDirectory(path);
        return Path.GetFullPath(path);
    }
}
