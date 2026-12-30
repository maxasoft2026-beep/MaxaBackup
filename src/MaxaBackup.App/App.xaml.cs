using System.Windows;

namespace MaxaBackup.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Each window knows its language: Chinese, Japanese and Korean share characters and need their own font.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((w, _) => SetLanguageOf((Window)w)));
        Loc.I.PropertyChanged += (_, _) => { foreach (Window w in Windows) SetLanguageOf(w); };
        base.OnStartup(e);
    }

    private static void SetLanguageOf(Window w) => w.Language = System.Windows.Markup.XmlLanguage.GetLanguage(Loc.I.Culture.IetfLanguageTag);
}
