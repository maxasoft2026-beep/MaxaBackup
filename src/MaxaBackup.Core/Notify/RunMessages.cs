using System.Text.RegularExpressions;
using MaxaBackup.Core.Health;

namespace MaxaBackup.Core.Notify;

/// <summary>
/// The engines write in English; the usual texts are shown in the language of the program, in the window (0.5.1)
/// and in the mail (0.8.0). A text that is not known stays as it is.
/// </summary>
public static class RunMessages
{
    public static string Translate(string language, string line) => Find(line) is { } known ? Fill(HealthTexts.T(language, known.Key), known.Match) : line;

    /// <summary>What to look at, for the mail; null when there is no advice for this text.</summary>
    public static string? Advice(string language, string line) =>
        Find(line) is { } known && HealthTexts.Has(known.Key + ".do") ? Fill(HealthTexts.T(language, known.Key + ".do"), known.Match) : null;

    private static (string Key, Match Match)? Find(string line)
    {
        foreach (var (pattern, key) in Known)
            if (pattern.Match(line) is { Success: true } m) return (key, m);
        return null;
    }

    /// <summary>In one pass: a file may have {f} or {p} in its own name.</summary>
    private static string Fill(string text, Match m) =>
        Regex.Replace(text, @"\{([a-z])\}", place => m.Groups[place.Groups[1].Value] is { Success: true } g ? g.Value : place.Value);

    private static readonly (Regex, string)[] Known =
    {
        (R(@"^Cancelled\.$"), "Msg.Cancelled"),
        // The place for the copies itself: before the texts about one file, which begin with its name.
        (R(@"^Could not find a part of the path '(?<p>.+?)'\.?$"), "Msg.NoPlace"),
        (R(@"^The (?:network path was not found|network name cannot be found|specified network name is no longer available|device is not ready|network location cannot be reached.*?)\.?\s*:\s*'(?<p>.+?)'\.?$"), "Msg.NoPlace"),
        (R(@"^Access to the path '(?<p>.+?)' is denied\.?$"), "Msg.PlaceDenied"),
        (R(@"^There is not enough space on the disk\.?(?:\s*:\s*'(?<p>.+?)'\.?)?$"), "Msg.PlaceFull"),
        (R(@"^The external disk is not connected\.$"), "Msg.NoDisk"),
        (R(@"^Cannot connect to (?<p>\S+): (?<m>.*)$"), "Msg.NoServer"),
        (R(@"^Google Drive folder not found \((?<p>.+?)\)\..*$"), "Msg.NoGoogle"),
        (R(@"^Source folder not found: (?<p>.+)$"), "Msg.NoSource"),
        (R(@"^Cannot read folder (?<f>.+?): .*$"), "Msg.FolderUnread"),
        (R(@"^There is nothing to archive \(no readable files in the source folders\)\.$"), "Msg.NothingToArchive"),
        (R(@"^The task has no source folders\.$"), "Msg.NoSources"),
        (R(@"^The archive failed the 7-Zip test .*$"), "Msg.BadArchive"),
        (R(@"^(?<f>.+?): Access to the path '.*' is denied\.?$"), "Msg.Denied"),
        (R(@"^(?<f>.+?): Cannot create '.*' because a file or directory with the same name already exists\.?$"), "Msg.NoFolder"),
        (R(@"^(?<f>.+?): Could not find (?:file|a part of the path) '.*'\.?$"), "Msg.NotFound"),
        (R(@"^(?<f>.+?): The process cannot access the file '.*' because it is being used by another process\.?$"), "Msg.InUse"),
        (R(@"^(?<f>.+?): The filename, directory name, or volume label syntax is incorrect.*$"), "Msg.BadName"),
        (R(@"^(?<f>.+?): There is not enough space on the disk.*$"), "Msg.Full"),
        (R(@"^(?<f>.+?): the file changed while it was being (?:archived|copied); .*$"), "Msg.Changed"),
        (R(@"^(?<a>.+?\.7z): (?<f>.+) does not match$"), "Msg.NoMatch"),
        (R(@"^(?<f>.+?): the archived file does not match the source$"), "Msg.Differs"),
        (R(@"^(?<f>.+?): missing in the (?:copy|archive)$"), "Msg.Missing"),
        (R(@"^(?<f>.+?): the copy is damaged \(fingerprint differs\)$"), "Msg.Damaged"),
    };

    private static Regex R(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);
}
