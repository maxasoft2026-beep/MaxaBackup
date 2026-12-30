using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaxaBackup.Core.Health;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;

namespace MaxaBackup.App;

/// <summary>The disks and the RAID of a computer (0.7.0): what is wrong, what to do, and what cannot be seen from here.</summary>
public sealed class DisksWindow : Window
{
    private readonly ComputerView _computer;
    private readonly StackPanel _body = new() { Margin = new Thickness(20, 14, 20, 14) };
    private readonly TextBlock _status = Ui.Text("", 0);
    private readonly Button _check;

    public static readonly Brush Green = Frozen(0x2E, 0x9E, 0x4F), Yellow = Frozen(0xE0, 0x9A, 0x10), Red = Frozen(0xC8, 0x38, 0x2F), Blue = Frozen(0x3F, 0x7F, 0xC0);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public static Brush Light(HealthLevel level) => level switch { HealthLevel.Problem => Red, HealthLevel.Warning => Yellow, _ => Green };

    public DisksWindow(Window owner, ComputerView computer)
    {
        _computer = computer;
        Owner = owner;
        Icon = owner.Icon;
        Title = "MaxaBackup – " + Ui.F("DisksTitle", computer.Name);
        Width = 760;
        Height = Math.Min(620, SystemParameters.WorkArea.Height);
        MinWidth = 520;
        MinHeight = 320;
        FontSize = 13;
        Background = Brushes.White;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _check = Ui.Button(Loc.T("DisksCheckNow"), async (_, _) => await AskAsync(new ControlRequest { Command = "health-check" }), primary: true);
        var close = Ui.Button(Loc.T("Close"), (_, _) => Close());
        close.IsCancel = true;
        var bottom = new DockPanel { Margin = new Thickness(20, 8, 20, 12) };
        var buttons = Ui.Row(_check, close);
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        _status.VerticalAlignment = VerticalAlignment.Center;
        bottom.Children.Add(_status);
        var root = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        Loaded += async (_, _) => await AskAsync(new ControlRequest { Command = "health" });
    }

    private async Task AskAsync(ControlRequest request)
    {
        _check.IsEnabled = false;
        _status.Text = request.Command == "health-check" ? Loc.T("UpdateChecking") : "";
        try
        {
            var r = await _computer.Channel.SendAsync(request, 120000);
            _status.Text = r.Ok ? "" : r.Message.StartsWith("Unknown command", StringComparison.Ordinal) ? Ui.F("NeedsUpdate", _computer.Name) : r.Message;
            if (r.Ok) Show(r.Health, r.MailError);
        }
        catch (Exception ex) { _status.Text = Ui.F("RemoteDown", _computer.Name) + " – " + ex.Message; }
        finally { _check.IsEnabled = true; }
    }

    private void Show(HealthReport? report, string? mailError)
    {
        _body.Children.Clear();
        if (report is null) { _body.Children.Add(Ui.Text(Loc.T("DisksNotYet"))); return; }
        _status.Text = Ui.F("DisksChecked", Fmt.When(report.CheckedUtc.ToLocalTime()));

        if (report.Findings.Count == 0) _body.Children.Add(Line(Green, Loc.T("DisksGood"), true));
        foreach (var f in report.Findings) _body.Children.Add(Card(f));

        _body.Children.Add(Ui.Header(Loc.T("Disks"), 14));
        foreach (var d in report.Disks.OrderBy(d => d.Index))
        {
            var mine = report.Findings.Where(f => (f.Key + "|").StartsWith($"{f.Code}|{d.Key}|", StringComparison.Ordinal)).Select(f => f.Level).DefaultIfEmpty(HealthLevel.Good).Max();
            var state = !d.Readable ? Loc.T("DiskNoData") : Loc.T(mine == HealthLevel.Good ? "DiskOk" : "DiskAttention");
            _body.Children.Add(Line(d.Readable ? Light(mine) : Brushes.Gray, $"{d.Shown}, {Fmt.Size(d.SizeBytes)} – {state}", false));
            if (d.Reallocated is not null || d.Pending is not null || d.CableErrors is not null)
            {
                static string N(long? n) => n?.ToString(Loc.I.Culture) ?? "–";
                var text = Ui.Text(Ui.F("DiskCounters", N(d.Reallocated), N(d.Pending), N(d.CableErrors)), 0, color: Brushes.DimGray);
                text.Margin = new Thickness(20, 0, 0, 4);
                _body.Children.Add(text);
            }
        }

        _body.Children.Add(Ui.Header(Loc.T("DisksRaid"), 14));
        // "No RAID" is said only when Windows could be asked; otherwise it is under "not visible".
        if (report.Arrays.Count == 0 && report.NotVisible.All(n => n.Code != "note.arrays")) _body.Children.Add(Ui.Text(Loc.T("DisksNoRaid")));
        foreach (var a in report.Arrays)
            _body.Children.Add(Line(a.State switch { ArrayState.Good => Green, ArrayState.Rebuilding => Yellow, ArrayState.Unknown => Brushes.Gray, _ => Red }, $"{a.Name}, {a.Kind} – {Loc.T($"ArrayState.{a.State}")}", false));

        if (report.NotVisible.Count > 0)
        {
            _body.Children.Add(Ui.Header(Loc.T("DisksNotVisible"), 14));
            foreach (var n in report.NotVisible) _body.Children.Add(Line(Brushes.Gray, HealthTexts.What(Loc.I.Language, n), false));
        }
        if (mailError is not null) _body.Children.Add(Ui.Text(Ui.F("MailLastError", mailError), 12, color: Brushes.DarkRed));
    }

    private static DockPanel Line(Brush light, string text, bool bold)
    {
        var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var dot = new System.Windows.Shapes.Ellipse { Width = 11, Height = 11, Fill = light, Margin = new Thickness(0, 4, 9, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(dot, Dock.Left);
        line.Children.Add(dot);
        line.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal });
        return line;
    }

    private Border Card(HealthFinding f)
    {
        var color = f.Known ? Brushes.Gray : f.Level == HealthLevel.Hint ? Blue : Light(f.Level);
        var inside = new StackPanel();
        inside.Children.Add(Line(color, HealthTexts.What(Loc.I.Language, f) + (f.Known ? " " + Loc.T("DisksKnownMark") : ""), true));
        var advice = Ui.Text(HealthTexts.Do(Loc.I.Language, f), 0);
        advice.Margin = new Thickness(20, 0, 0, 4);
        inside.Children.Add(advice);
        if (!f.Known)
        {
            var known = Ui.Button(Loc.T("DisksKnown"), async (_, _) => await AskAsync(new ControlRequest { Command = "health-known", FindingKey = f.Key }));
            known.HorizontalAlignment = HorizontalAlignment.Left;
            known.Margin = new Thickness(20, 2, 0, 2);
            known.Padding = new Thickness(10, 3, 10, 3);
            inside.Children.Add(known);
        }
        return new Border { Child = inside, BorderBrush = color, BorderThickness = new Thickness(3, 0, 0, 0), Background = (Brush)Application.Current.FindResource("Panel"), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 8) };
    }
}

/// <summary>The mail account and when a mail is sent (0.7.0). The password goes encrypted to disk, by the service.</summary>
internal static class MailDialog
{
    public static void Show(Window owner, ComputerView view)
    {
        var saved = view.Settings!.Email;
        var window = Ui.Dialog(owner, Ui.F("MailTitle", view.Name), 540);
        window.MaxHeight = SystemParameters.WorkArea.Height;
        var panel = new StackPanel { Margin = new Thickness(18, 12, 18, 14) };
        panel.Children.Add(Ui.Text(Loc.T("MailIntro")));
        var enabled = new CheckBox { Content = Loc.T("MailEnabled"), IsChecked = saved.Enabled, Margin = new Thickness(0, 6, 0, 8), FontWeight = FontWeights.SemiBold };
        var host = new TextBox { Text = saved.SmtpHost };
        var port = new TextBox { Text = saved.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        var tls = new CheckBox { Content = Wrapped("MailTls"), IsChecked = saved.UseSsl, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        var user = new TextBox { Text = saved.UserName };
        var password = new PasswordBox();
        var from = new TextBox { Text = saved.From };
        var to = new TextBox { Text = saved.To };
        var when = new ComboBox { ItemsSource = Enum.GetValues<NotifyLevel>().Select(l => Loc.T($"NotifyLevel.{l}")).ToList(), SelectedIndex = (int)saved.Level };
        panel.Children.Add(enabled);
        panel.Children.Add(Two(Field("MailServer", host), Field("MailPort", port), 2.2));
        panel.Children.Add(Two(Field("MailUser", user), Field("MailPassword", password, saved.PasswordProtected is null ? "" : " " + Loc.T("PasswordSaved")), 1));
        panel.Children.Add(Two(Field("MailTo", to), Field("MailFrom", from), 1));
        panel.Children.Add(Two(Field("MailWhen", when), tls, 1.4));
        var daily = new CheckBox { Content = Wrapped("MailDaily"), IsChecked = saved.DailySummary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        var dailyTime = new TextBox { Text = saved.DailySummaryTime };
        var late = new TextBox { Text = saved.AlertIfNoSuccessHours.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        panel.Children.Add(Two(daily, Field("MailDailyTime", dailyTime), 2.2));
        panel.Children.Add(Field("MailLate", late));
        var message = Ui.Text("", 2);
        panel.Children.Add(message);

        EmailSettings Typed() => new()
        {
            Enabled = enabled.IsChecked == true, SmtpHost = host.Text.Trim(), Port = int.TryParse(port.Text.Trim(), out var p) ? p : 0, UseSsl = tls.IsChecked == true,
            UserName = user.Text.Trim(), PasswordNew = password.Password.Length > 0 ? password.Password : null, From = from.Text.Trim(), To = to.Text.Trim(), Level = (NotifyLevel)when.SelectedIndex,
            DailySummary = daily.IsChecked == true, DailySummaryTime = dailyTime.Text.Trim(), AlertIfNoSuccessHours = int.TryParse(late.Text.Trim(), out var h) ? h : -1,
        };
        void Say(string text, bool good) { message.Text = Loc.Has(text) ? Loc.T(text) : text; message.Foreground = good ? Brushes.DarkGreen : Brushes.DarkRed; }

        Button? test = null, save = null;
        test = Ui.Button(Loc.T("MailTest"), async (_, _) =>
        {
            test!.IsEnabled = false;
            Say("MailTesting", true);
            try
            {
                var r = await view.Channel.SendAsync(new ControlRequest { Command = "mail-test", Settings = new AppSettings { Email = Typed() } }, 60000);
                Say(r.Ok ? "MailTestOk" : r.Message.StartsWith("Unknown command", StringComparison.Ordinal) ? Ui.F("NeedsUpdate", view.Name) : r.Message, r.Ok);
            }
            catch (Exception ex) { Say(ex.Message, false); }
            test.IsEnabled = true;
        });
        save = Ui.Button(Loc.T("SaveTask"), async (_, _) =>
        {
            var typed = Typed();
            if (typed.Enabled && MaxaBackup.Core.Notify.Mailer.Missing(typed) is { } missing) { Say(missing, false); return; }
            if (!TimeSpan.TryParseExact(typed.DailySummaryTime, @"h\:mm", System.Globalization.CultureInfo.InvariantCulture, out _)) { Say("ErrTime", false); return; }
            if (typed.AlertIfNoSuccessHours is < 0 or > 8760) { Say("MailBadHours", false); return; }
            var other = !typed.SmtpHost.Equals(saved.SmtpHost, StringComparison.OrdinalIgnoreCase);
            if (typed.Enabled && other && typed.UserName.Length > 0 && typed.PasswordNew is null) { Say("MailPasswordAgain", false); return; }
            save!.IsEnabled = false;
            var (ok, text) = await view.UpdateSettingsAsync(s =>
            {
                typed.PasswordProtected = other ? null : s.Email.PasswordProtected;
                s.Email = typed;
            });
            save.IsEnabled = true;
            if (ok) window.Close(); else Say(text, false);
        }, primary: true);
        var row = Ui.Row(save, test, Ui.Button(Loc.T("Cancel"), (_, _) => window.Close()));
        row.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(row);
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        window.ShowDialog();
    }

    /// <summary>The text of a check box that continues on a second line in the longer languages.</summary>
    private static TextBlock Wrapped(string key) => new() { Text = Loc.T(key), TextWrapping = TextWrapping.Wrap };

    private static StackPanel Field(string label, Control control, string after = "")
    {
        var p = new StackPanel();
        p.Children.Add(Ui.Text(Loc.T(label) + after, 2, wrap: true));
        p.Children.Add(control);
        return p;
    }

    private static Grid Two(UIElement left, UIElement right, double share)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 2);
        g.Children.Add(left);
        g.Children.Add(right);
        return g;
    }
}
