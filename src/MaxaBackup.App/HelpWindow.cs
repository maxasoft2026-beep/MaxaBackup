using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using MaxaBackup.Core.Running;

namespace MaxaBackup.App;

/// <summary>Addresses the window opens in the browser.</summary>
internal static class Links
{
    /// <summary>The site is in Bulgarian, English, French and Spanish; the other languages open the English page.</summary>
    /// <summary>The site has the same 21 languages; Bulgarian is at its root.</summary>
    private static string SitePath(string language) => language == "bg" ? "" : "/" + language.ToLowerInvariant();

    public static string Site => "https://maxasoft.app" + SitePath(Loc.I.Language) + "/windows/maxabackup/";

    public static string Donate => Site + "#donate";

    public static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

    /// <summary>
    /// Through Explorer: this window runs as administrator, and a browser started from it would too.
    /// </summary>
    public static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{url}\"") { UseShellExecute = false }); }
        catch (Exception) { /* no browser */ }
    }
}

/// <summary>"Help" (0.6.0): everything the program does, then "About" with the site, the support and the updates.</summary>
public sealed class HelpWindow : Window
{
    private const int Sections = 13;

    public HelpWindow(Window owner)
    {
        Owner = owner;
        Icon = owner.Icon;
        Title = "MaxaBackup – " + Loc.T("Help");
        Width = 760;
        Height = Math.Min(680, SystemParameters.WorkArea.Height);
        MinWidth = 520;
        MinHeight = 360;
        FontSize = 13;
        Background = Brushes.White;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var body = new StackPanel { Margin = new Thickness(22, 16, 22, 16) };
        var headings = new List<TextBlock>();
        var contents = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        for (var i = 1; i <= Sections; i++)
        {
            var heading = Ui.Header($"{i}. {Loc.T($"H{i}_T")}", 12);
            headings.Add(heading);
            contents.Children.Add(new TextBlock(Link(heading.Text, () => heading.BringIntoView(new Rect(0, 0, 1, 500)))) { Margin = new Thickness(0, 1, 0, 1) });
        }
        body.Children.Add(contents);
        for (var i = 1; i <= Sections; i++)
        {
            body.Children.Add(headings[i - 1]);
            foreach (var paragraph in Loc.T($"H{i}_B").Split('\n')) body.Children.Add(Ui.Text(paragraph, 2));
        }

        body.Children.Add(Ui.Header(Loc.T("About"), 18));
        var about = Ui.Text(Ui.F("AboutText", Links.Version));
        about.VerticalAlignment = VerticalAlignment.Center;
        var maker = new DockPanel();
        var logo = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/maxasoft-logo.png")), Width = 48, Height = 48, Margin = new Thickness(0, 2, 12, 2) };
        System.Windows.Automation.AutomationProperties.SetName(logo, "MaxaSoft");
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        maker.Children.Add(logo);
        maker.Children.Add(about);
        body.Children.Add(maker);
        body.Children.Add(new TextBlock(Link(Loc.T("Website"), () => Links.Open(Links.Site))) { Margin = new Thickness(0, 4, 0, 4) });
        body.Children.Add(Ui.Text(Loc.T("DonateText"), 4));
        var result = Ui.Text("", 4);
        Button? check = null;
        check = Ui.Button(Loc.T("CheckUpdates"), async (_, _) =>
        {
            check!.IsEnabled = false;
            result.Text = Loc.T("UpdateChecking");
            result.Text = await CheckAsync();
            check.IsEnabled = true;
        });
        body.Children.Add(Ui.Row(Ui.Button("❤ " + Loc.T("Donate"), (_, _) => Links.Open(Links.Donate)), check));
        body.Children.Add(result);

        var close = Ui.Button(Loc.T("Close"), (_, _) => Close());
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 8, 22, 12);
        var root = new DockPanel();
        DockPanel.SetDock(close, Dock.Bottom);
        root.Children.Add(close);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
    }

    private static Hyperlink Link(string text, Action open)
    {
        var link = new Hyperlink(new Run(text)) { TextDecorations = null };
        link.Click += (_, _) => open();
        return link;
    }

    /// <summary>The service of this computer checks and installs; the window only asks it.</summary>
    private static async Task<string> CheckAsync()
    {
        try
        {
            var r = await new PipeChannel().SendAsync(new ControlRequest { Command = "update-check" }, 60000);
            return r.Message.Split(' ')[0] switch
            {
                "up-to-date" => Ui.F("UpToDate", Links.Version),
                "installing" => Loc.T("UpdateInstalling"),
                "waiting" => Loc.T("UpdateWaits"),
                _ => Loc.T("UpdateFailed"),
            };
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return Loc.T("ServiceDown");
        }
    }
}
