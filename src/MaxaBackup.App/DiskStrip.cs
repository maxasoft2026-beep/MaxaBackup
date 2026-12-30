using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaxaBackup.Core.Running;

namespace MaxaBackup.App;

/// <summary>All disks of the computer in a row at the bottom of the window (0.8.0): a new one appears by itself, a remembered one that is gone stays in red.</summary>
public sealed class DiskStrip : WrapPanel
{
    private string _shown = "";

    /// <summary>The user wants to delete a missing disk from the list.</summary>
    public event Action<KnownDisk>? Forget;

    public void Show(IReadOnlyCollection<KnownDisk> disks)
    {
        // Redrawn only when something changed, so a button is not replaced under the mouse.
        var now = Loc.I.Language + string.Join("\n", disks.Select(d => $"{d.Key}|{d.Root}|{d.Label}|{d.Presence}|{Fmt.Size(d.FreeBytes)}|{d.TotalBytes}"));
        if (now == _shown) return;
        _shown = now;
        Children.Clear();
        foreach (var d in disks) Children.Add(Chip(d));
    }

    private Border Chip(KnownDisk d)
    {
        var missing = d.Presence == DiskPresence.Missing;
        var used = d.TotalBytes > 0 ? 1 - (double)d.FreeBytes / d.TotalBytes : 0;
        var light = missing ? DisksWindow.Red : d.Presence == DiskPresence.Unknown ? Brushes.Gray : DisksWindow.Green;
        var name = d.Root.TrimEnd('\\') + (string.IsNullOrEmpty(d.Label) ? "" : " " + d.Label);
        var state = missing ? Loc.T("DiskGone") : d.Presence == DiskPresence.Unknown ? Loc.T("DiskNobody")
            : d.TotalBytes > 0 ? Ui.F("DiskFreeOf", Fmt.Size(d.FreeBytes), Fmt.Size(d.TotalBytes)) : Loc.T("DiskReachable");

        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = light, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, MaxWidth = 210, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        if (!missing && d.TotalBytes > 0)
            line.Children.Add(new ProgressBar { Width = 46, Height = 7, Maximum = 1, Value = used, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Foreground = used > 0.9 ? Brushes.Firebrick : used > 0.75 ? Brushes.DarkOrange : (Brush)Application.Current.FindResource("Accent") });
        line.Children.Add(new TextBlock { Text = state, Margin = new Thickness(8, 0, 0, 0), Foreground = missing ? DisksWindow.Red : Brushes.DimGray, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        if (d.Presence != DiskPresence.Here)
        {
            var forget = new Button { Content = "✕", MinWidth = 0, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(8, 0, 0, 0), FontSize = 11, ToolTip = Loc.T("DiskForget") };
            System.Windows.Automation.AutomationProperties.SetName(forget, Loc.T("DiskForget"));
            forget.Click += (_, _) => Forget?.Invoke(d);
            line.Children.Add(forget);
        }
        var kind = d.Share ?? Loc.T($"Storage.{d.Kind}");
        return new Border
        {
            Child = line, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = missing ? DisksWindow.Red : new SolidColorBrush(Color.FromRgb(0xD5, 0xDC, 0xE3)),
            Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 4),
            ToolTip = kind + (missing && d.SeenUtc > DateTime.UnixEpoch ? "\n" + Ui.F("DiskSeen", d.SeenUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm")) : ""),
        };
    }
}
