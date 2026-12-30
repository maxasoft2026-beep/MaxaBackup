using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using MaxaBackup.Core;

namespace MaxaBackup.App;

/// <summary>The texts in the chosen language (MaxaBackup.Core, Languages). XAML: {Binding [Key], Source={x:Static local:Loc.I}}.</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc I { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Language { get; private set; } = "en";

    /// <summary>Numbers, dates and names of days in the language of the window, whatever Windows uses.</summary>
    public CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-GB");

    public void SetLanguage(string language)
    {
        Language = Texts.Known(language) ? language : "en";
        Culture = CultureInfo.GetCultureInfo(Texts.Languages.First(l => l.Code == Language).Culture);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public string this[string key] => Texts.Get(Language, key);

    public static string T(string key) => I[key];

    public static bool Has(string key) => Texts.Has(key);
}

/// <summary>Shows an enum value in the chosen language.</summary>
public sealed class EnumTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Enum e ? Loc.T($"{e.GetType().Name}.{e}") : value?.ToString() ?? "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
