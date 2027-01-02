using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MaxaBackup.Core.Tests;

/// <summary>The texts of the window in every language, read from the source files.</summary>
public class LanguageTests
{
    private static string App([CallerFilePath] string me = "") => Path.Combine(Path.GetDirectoryName(me)!, "..", "..", "src", "MaxaBackup.App");

    private static string[] Codes => Texts.Languages.Select(l => l.Code).ToArray();

    private static List<(string Key, string Text)> Lines(string language) =>
        File.ReadAllLines(Path.Combine(App(), "..", "MaxaBackup.Core", "Languages", language + ".txt"))
            .Where(l => l.Length > 0 && l[0] != '#').Select(l => (l[..l.IndexOf('¦')], l[(l.IndexOf('¦') + 1)..])).ToList();

    private static string Places(string text) => string.Join(" ", Regex.Matches(text, @"\{[^}]+\}").Select(m => m.Value).Distinct().Order());

    [Fact]
    public void EveryText_IsInEveryLanguage_WithTheSamePlacesForValues()
    {
        var english = Lines("en");
        Assert.True(english.Count > 500);
        Assert.Equal(english.Count, english.Select(l => l.Key).Distinct().Count());
        var files = Directory.GetFiles(Path.Combine(App(), "..", "MaxaBackup.Core", "Languages"), "*.txt").Select(f => Path.GetFileNameWithoutExtension(f)!);
        Assert.Equal(Codes.Order(), files.Order());
        foreach (var language in Codes)
        {
            var lines = Lines(language);
            Assert.Equal(english.Select(l => l.Key), lines.Select(l => l.Key));
            foreach (var ((key, en), (_, text)) in english.Zip(lines))
            {
                var where = $"{language} {key}: {text}";
                Assert.False(string.IsNullOrWhiteSpace(text) || text.Contains('¦'), where);
                Assert.True(Places(en) == Places(text), where);
                // The same paragraphs everywhere: nothing was left out in a translation.
                Assert.True(Texts.Unescape(en).Count(c => c == '\n') == Texts.Unescape(text).Count(c => c == '\n'), where);
            }
        }
    }

    /// <summary>Until 0.8.0 the \n of \\nas became a new line in four languages.</summary>
    [Fact]
    public void ANetworkPathIsNotANewLine()
    {
        foreach (var language in Codes) Assert.Contains(@"\\nas\backup", Texts.Get(language, "ErrNasPath"));
        Assert.Contains("\n\n", Texts.Get("bg", "ConfirmUpdate"));
        Assert.Equal(Texts.Get("en", "Save"), Texts.Get("xx", "Save"));
    }

    [Fact]
    public void EveryKeyUsedInTheWindow_Exists()
    {
        var known = Lines("en").Select(l => l.Key).ToHashSet();
        foreach (var file in Directory.GetFiles(App(), "*.cs").Concat(Directory.GetFiles(App(), "*.xaml")).Where(f => Path.GetFileName(f) != "Loc.cs"))
        {
            var text = File.ReadAllText(file);
            var used = Regex.Matches(text, """(?:Loc\.T|Ui\.F)\("(?<k>[^"]+)"\s*[,)]""").Concat(Regex.Matches(text, @"\{Binding \[(?<k>[^\]]+)\]"));
            Assert.All(used, m => Assert.True(known.Contains(m.Groups["k"].Value), $"{Path.GetFileName(file)}: {m.Groups["k"].Value}"));
        }
    }

    /// <summary>The help names buttons and tabs: they are called so in the window.</summary>
    [Fact]
    public void TheHelpNamesTheButtonsAsTheyAre()
    {
        var named = new[]
        {
            ("H2_B", "NewTask"), ("H2_B", "AddFile"), ("H2_B", "SaveAndRun"), ("H2_B", "Edit"), ("H5_B", "TabFolders"), ("H5_B", "ExcludeFolder"), ("H5_B", "ExcludeFile"), ("H6_B", "Run"), ("H6_B", "Pause"), ("H6_B", "Resume"),
            ("H7_B", "GeneralSettings"), ("H7_B", "TabChecks"), ("H8_B", "TabRestore"), ("H8_B", "RestoreTo"), ("H9_B", "TabHistory"), ("H9_B", "Statistics"), ("H9_B", "Duplicates"),
            ("H10_B", "RemoteManagement"), ("H10_B", "ShowCode"), ("H10_B", "AddComputer"), ("H10_B", "RemoteDesktop"), ("H11_B", "CheckUpdates"),
        };
        foreach (var (section, key) in named)
            foreach (var language in Codes)
                Assert.True(Texts.Get(language, section).Contains(Texts.Get(language, key), StringComparison.Ordinal), $"{section}, {language}: {Texts.Get(language, key)}");
    }
}
