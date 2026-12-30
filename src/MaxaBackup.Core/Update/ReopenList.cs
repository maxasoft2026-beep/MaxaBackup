namespace MaxaBackup.Core.Update;

/// <summary>
/// The sessions where the window was open when a quiet setup closed it (0.8.1). The setup writes the list, the
/// new service takes it once. It lies in C:\ProgramData\MaxaBackup, where only administrators may write.
/// </summary>
public static class ReopenList
{
    public const string FileName = "reopen-window.txt";

    /// <summary>Longer than an installation with going back; an older list belongs to something else.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);

    /// <summary>Reads the list and deletes it, so a window is never opened twice.</summary>
    public static IReadOnlyList<uint> Take(string dataDir, DateTime nowUtc)
    {
        var file = Path.Combine(dataDir, FileName);
        try
        {
            if (!File.Exists(file)) return [];
            var age = nowUtc - File.GetLastWriteTimeUtc(file);
            var lines = File.ReadAllLines(file);
            File.Delete(file);
            if (age > MaxAge || age < -MaxAge) return [];
            // Session 0 belongs to the services: there is no screen in it.
            return lines.Select(l => uint.TryParse(l.Trim(), out var s) ? s : 0).Where(s => s != 0).Distinct().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
