using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace MaxaBackup.Core;

/// <summary>All texts of the window, the service and its mails: one file per language in this folder (0.8.0).</summary>
public static class Texts
{
    /// <summary>English first: it stands in for a language that is not here. Each name as its speakers write it.</summary>
    public static readonly IReadOnlyList<(string Code, string Name, string Culture)> Languages =
    [
        ("en", "English", "en-GB"), ("bg", "Български", "bg-BG"), ("de", "Deutsch", "de-DE"),
        ("fr", "Français", "fr-FR"), ("es", "Español", "es-ES"), ("it", "Italiano", "it-IT"),
        ("pt", "Português", "pt-PT"), ("pt-BR", "Português (Brasil)", "pt-BR"), ("nl", "Nederlands", "nl-NL"),
        ("pl", "Polski", "pl-PL"), ("cs", "Čeština", "cs-CZ"), ("hu", "Magyar", "hu-HU"),
        ("ro", "Română", "ro-RO"), ("ru", "Русский", "ru-RU"), ("el", "Ελληνικά", "el-GR"),
        ("tr", "Türkçe", "tr-TR"), ("sv", "Svenska", "sv-SE"), ("ja", "日本語", "ja-JP"),
        ("ko", "한국어", "ko-KR"), ("zh-CN", "简体中文", "zh-CN"), ("id", "Bahasa Indonesia", "id-ID"),
    ];

    private static readonly ConcurrentDictionary<string, Dictionary<string, string>> Loaded = new();

    public static bool Known(string? language) => Languages.Any(l => l.Code == language);

    public static bool Has(string key) => Of("en").ContainsKey(key);

    /// <summary>The text; in English when the language has none; the key itself when there is no such text.</summary>
    public static string Get(string? language, string key)
    {
        if (Known(language) && Of(language!).TryGetValue(key, out var text)) return text;
        return Of("en").GetValueOrDefault(key, key);
    }

    /// <summary>"\n" is a new line, but not in a network path such as \\nas.</summary>
    internal static string Unescape(string text) => Regex.Replace(text, @"(?<!\\)\\n", "\n");

    private static Dictionary<string, string> Of(string language) => Loaded.GetOrAdd(language, code =>
    {
        using var reader = new StreamReader(typeof(Texts).Assembly.GetManifestResourceStream($"Languages.{code}.txt")!);
        var map = new Dictionary<string, string>();
        while (reader.ReadLine() is { } line)
        {
            var at = line.IndexOf('¦');
            if (at > 0 && line[0] != '#') map[line[..at]] = Unescape(line[(at + 1)..]);
        }
        return map;
    });
}
