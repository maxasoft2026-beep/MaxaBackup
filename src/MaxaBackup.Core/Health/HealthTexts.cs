namespace MaxaBackup.Core.Health;

/// <summary>The findings and the mails with their values, for the window and for the service.</summary>
public static class HealthTexts
{
    public static bool Has(string key) => Texts.Has(key);

    /// <summary>Values go in as they are: a disk or a folder may have { or } in its name.</summary>
    public static string T(string language, string key, params string[] values)
    {
        if (!Texts.Has(key)) return key + (values.Length > 0 ? ": " + string.Join(", ", values) : "");
        var text = Texts.Get(language, key);
        return System.Text.RegularExpressions.Regex.Replace(text, @"\{(\d)\}", m => int.Parse(m.Groups[1].Value) is var i && i < values.Length ? values[i] : m.Value);
    }

    public static string What(string language, HealthFinding f) => T(language, f.Code, f.Values.ToArray());
    public static string Do(string language, HealthFinding f) => Texts.Has(f.Code + ".do") ? T(language, f.Code + ".do", f.Values.ToArray()) : "";
}
