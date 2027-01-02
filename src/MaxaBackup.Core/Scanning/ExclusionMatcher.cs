using System.Text;
using System.Text.RegularExpressions;
using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Scanning;

/// <summary>
/// Decides which files and folders are left out.
/// Rules:
///  - "Thumbs.db", "*.tmp", "~$*"  : a file or folder name anywhere;
///  - "Temp/"                       : a folder name anywhere (trailing slash = folders only);
///  - "Projects/*/bin/", "A/b.txt"  : a path relative to the backed-up folder (contains a slash inside);
///  - "D:\Data\Private\", "D:\Data\a.pst" : exactly this folder or file (0.9.0), what the buttons of the window write.
/// Matching ignores letter case, like Windows.
/// </summary>
public sealed class ExclusionMatcher
{
    /// <summary>The built-in list: files and folders that are temporary or rebuilt by themselves.</summary>
    public static readonly IReadOnlyList<string> DefaultPatterns = new[]
    {
        "~$*",                       // Office lock/temp files next to an open document
        "*.tmp",
        "Thumbs.db",
        "desktop.ini",
        ".DS_Store",
        "$RECYCLE.BIN/",
        "System Volume Information/",
        "Temp/",
        "Cache/",
        "node_modules/",
        "bin/",
        "obj/",
        "*.mbpart",                  // our own unfinished copies
    };

    private readonly List<Rule> _rules = new();
    private readonly long? _maxBytes;

    public ExclusionMatcher(ExclusionSettings settings)
    {
        if (settings.UseDefaults)
            foreach (var p in DefaultPatterns) Add(p);
        foreach (var p in settings.Patterns)
            if (!string.IsNullOrWhiteSpace(p)) Add(p.Trim());
        _maxBytes = settings.MaxFileSizeMb is > 0 ? settings.MaxFileSizeMb * 1024 * 1024 : null;
    }

    private void Add(string pattern)
    {
        var p = pattern.Replace('\\', '/');
        var dirOnly = p.EndsWith('/');
        if (p.StartsWith("//", StringComparison.Ordinal) || (p.Length > 2 && p[1] == ':' && p[2] == '/'))
        {
            _rules.Add(new Rule(GlobToRegex(p.TrimEnd('/')), dirOnly, IsPath: true, IsFull: true));
            return;
        }
        p = p.Trim('/');
        if (p.Length == 0) return;
        var isPath = p.Contains('/');
        _rules.Add(new Rule(GlobToRegex(p), dirOnly, isPath, IsFull: false));
    }

    /// <param name="relativePath">Path inside the backed-up folder, with '/' separators.</param>
    /// <param name="fullPath">The real path, for the rules with a full path.</param>
    public bool IsExcludedDirectory(string relativePath, string? fullPath = null) => Matches(relativePath, fullPath, isDirectory: true);

    public bool IsExcludedFile(string relativePath, long length, string? fullPath = null)
    {
        if (_maxBytes is long max && length > max) return true;
        return Matches(relativePath, fullPath, isDirectory: false);
    }

    private bool Matches(string relativePath, string? fullPath, bool isDirectory)
    {
        var name = relativePath[(relativePath.LastIndexOf('/') + 1)..];
        foreach (var r in _rules)
        {
            if (r.DirectoryOnly && !isDirectory) continue;
            if (r.IsFull)
            {
                if (fullPath is not null && r.Regex.IsMatch(fullPath.Replace('\\', '/'))) return true;
                continue;
            }
            if (r.Regex.IsMatch(r.IsPath ? relativePath : name)) return true;
        }
        return false;
    }

    /// <summary>The rule for exactly this folder or file (0.9.0); null when it is not inside a folder of the task.</summary>
    public static string? RuleFor(string path, bool isFolder, IEnumerable<string> sources)
    {
        static string Plain(string p) => p.Trim().Replace('/', '\\').TrimEnd('\\');
        var plain = Plain(path);
        return sources.Any(s => plain.StartsWith(Plain(s) + "\\", StringComparison.OrdinalIgnoreCase)) ? plain + (isFolder ? "\\" : "") : null;
    }

    private static Regex GlobToRegex(string glob)
    {
        var sb = new StringBuilder("^");
        foreach (var c in glob)
        {
            sb.Append(c switch
            {
                '*' => "[^/]*",
                '?' => "[^/]",
                _ => Regex.Escape(c.ToString()),
            });
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    private sealed record Rule(Regex Regex, bool DirectoryOnly, bool IsPath, bool IsFull);
}
