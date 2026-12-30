using System.Text;
using System.Text.RegularExpressions;
using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Scanning;

/// <summary>
/// Decides which files and folders are left out.
/// Rules:
///  - "Thumbs.db", "*.tmp", "~$*"  : a file or folder name anywhere;
///  - "Temp/"                       : a folder name anywhere (trailing slash = folders only);
///  - "Projects/*/bin/", "A/b.txt"  : a path relative to the backed-up folder (contains a slash inside).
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
        p = p.Trim('/');
        if (p.Length == 0) return;
        var isPath = p.Contains('/');
        _rules.Add(new Rule(GlobToRegex(p), dirOnly, isPath));
    }

    /// <param name="relativePath">Path inside the backed-up folder, with '/' separators.</param>
    public bool IsExcludedDirectory(string relativePath) => Matches(relativePath, isDirectory: true);

    public bool IsExcludedFile(string relativePath, long length)
    {
        if (_maxBytes is long max && length > max) return true;
        return Matches(relativePath, isDirectory: false);
    }

    private bool Matches(string relativePath, bool isDirectory)
    {
        var name = relativePath[(relativePath.LastIndexOf('/') + 1)..];
        foreach (var r in _rules)
        {
            if (r.DirectoryOnly && !isDirectory) continue;
            if (r.Regex.IsMatch(r.IsPath ? relativePath : name)) return true;
        }
        return false;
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

    private sealed record Rule(Regex Regex, bool DirectoryOnly, bool IsPath);
}
