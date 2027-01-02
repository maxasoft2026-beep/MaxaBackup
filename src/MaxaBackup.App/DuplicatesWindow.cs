using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;

namespace MaxaBackup.App;

/// <summary>The duplicate files of a task (0.9.0), by its last backup. It only shows them; what to delete is for a person to decide.</summary>
public sealed class DuplicatesWindow : Window
{
    private readonly ComputerView _computer;
    private readonly BackupJob _job;
    private readonly TextBlock _hint = Ui.Text("");
    private readonly TextBlock _sum = Ui.Header("", 4);
    private readonly TextBlock _status = Ui.Text("", 0);
    private readonly CheckBox _small = new() { Content = Loc.T("DupSmall"), Margin = new Thickness(0, 4, 0, 6) };
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0, 1, 0, 1), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button _save, _open;
    private DuplicateReport? _report;

    public DuplicatesWindow(Window owner, ComputerView computer, BackupJob job)
    {
        _computer = computer;
        _job = job;
        Owner = owner;
        Icon = owner.Icon;
        Title = "MaxaBackup – " + Ui.F("DupTitle", job.Name);
        Width = 860;
        Height = Math.Min(680, SystemParameters.WorkArea.Height);
        MinWidth = 560;
        MinHeight = 360;
        FontSize = 13;
        Background = Brushes.White;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _open = Ui.Button(Loc.T("DupOpen"), (_, _) => OpenFolder());
        _open.IsEnabled = false;
        // The files of another computer are not reachable from here.
        if (computer.IsRemote) _open.Visibility = Visibility.Collapsed;
        _save = Ui.Button(Loc.T("DupSave"), (_, _) => SaveList());
        _save.IsEnabled = false;
        var close = Ui.Button(Loc.T("Close"), (_, _) => Close());
        close.IsCancel = true;
        var buttons = Ui.Row(_open, _save, close);
        DockPanel.SetDock(buttons, Dock.Right);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(0, 0, 12, 0);
        var bottom = new DockPanel { Margin = new Thickness(20, 8, 20, 12) };
        bottom.Children.Add(buttons);
        bottom.Children.Add(_status);

        var top = new StackPanel { Margin = new Thickness(20, 12, 20, 4) };
        top.Children.Add(_sum);
        top.Children.Add(_hint);
        top.Children.Add(_small);
        _small.Click += async (_, _) => await LoadAsync();

        // Thousands of rows: only the visible ones are built.
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += (_, _) => _open.IsEnabled = _list.SelectedItem is FileRow;
        _list.MouseDoubleClick += (_, _) => OpenFolder();
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text"));
        text.SetBinding(TextBlock.FontWeightProperty, new System.Windows.Data.Binding("Weight"));
        text.SetBinding(MarginProperty, new System.Windows.Data.Binding("Space"));
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        _list.ItemTemplate = new DataTemplate { VisualTree = text };

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(_list);
        Content = root;
        Loaded += async (_, _) => await LoadAsync();
    }

    private abstract record Row(string Text, FontWeight Weight, Thickness Space);
    private sealed record GroupRow(string Text) : Row(Text, FontWeights.SemiBold, new Thickness(14, 8, 14, 1));
    private sealed record FileRow(string Text) : Row(Text, FontWeights.Normal, new Thickness(30, 0, 14, 0));
    private sealed record MoreRow(string Text) : Row(Text, FontWeights.Normal, new Thickness(30, 0, 14, 0));

    private async Task LoadAsync()
    {
        _small.IsEnabled = _save.IsEnabled = false;
        _status.Text = Loc.T("UpdateChecking");
        try
        {
            var r = await _computer.Channel.SendAsync(new ControlRequest { Command = "duplicates", JobId = _job.Id, Small = _small.IsChecked == true }, 300000);
            _status.Text = r.Ok ? "" : r.Message.StartsWith("Unknown command", StringComparison.Ordinal) ? Ui.F("NeedsUpdate", _computer.Name) : r.Message;
            if (r.Ok) Show(r.Duplicates);
        }
        catch (Exception ex) { _status.Text = (_computer.IsRemote ? Ui.F("RemoteDown", _computer.Name) : Loc.T("ServiceDown")) + " – " + ex.Message; }
        finally { _small.IsEnabled = true; }
    }

    private void Show(DuplicateReport? report)
    {
        _report = report;
        _list.ItemsSource = null;
        if (report is null)
        {
            _sum.Text = "";
            _hint.Text = Loc.T("DupNoBackup");
            return;
        }
        _hint.Text = Ui.F("DupHint", report.UpdatedUtc.ToLocalTime().ToString("g", Loc.I.Culture), report.TargetName);
        _sum.Text = report.GroupCount == 0 ? Loc.T("DupNone") : Ui.F("DupSum", Fmt.Count(report.GroupCount), Fmt.Count(report.FileCount), Fmt.Size(report.ExtraBytes));
        if (report.GroupCount > report.Groups.Count) _status.Text = Ui.F("DupFirst", Fmt.Count(report.Groups.Count));
        var rows = new List<Row>();
        foreach (var g in report.Groups)
        {
            rows.Add(new GroupRow(Ui.F("DupGroup", Fmt.Count(g.Files), Fmt.Size(g.Bytes), Fmt.Size(g.Extra))));
            rows.AddRange(g.Paths.Select(p => new FileRow(p)));
            if (g.Files > g.Paths.Count) rows.Add(new MoreRow($"… + {Fmt.Count(g.Files - g.Paths.Count)}"));
        }
        _list.ItemsSource = rows;
        _save.IsEnabled = rows.Count > 0;
    }

    private void OpenFolder()
    {
        if (_computer.IsRemote || _list.SelectedItem is not FileRow row) return;
        if (!File.Exists(row.Text)) { _status.Text = Loc.T("DupGone"); return; }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{row.Text}\"") { UseShellExecute = false })?.Dispose(); }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private void SaveList()
    {
        if (_report is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = string.Join("_", (Ui.F("DupTitle", _job.Name) + ".csv").Split(Path.GetInvalidFileNameChars())), Filter = "CSV (Excel)|*.csv", DefaultExt = ".csv",
        };
        if (dialog.ShowDialog(this) != true) return;
        // The separator Excel expects in this Windows.
        var s = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        static string Q(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
        var csv = new StringBuilder().AppendLine(string.Join(s, "#", Q(Loc.T("StColSize") + " (B)"), Q(Loc.T("StColFiles")), Q(Loc.T("DupFile"))));
        var number = 0;
        foreach (var g in _report.Groups)
        {
            number++;
            foreach (var p in g.Paths) csv.AppendLine(string.Join(s, number, g.Bytes, g.Files, Q(p)));
        }
        try
        {
            File.WriteAllText(dialog.FileName, csv.ToString(), new UTF8Encoding(true));
            _status.Text = Ui.F("DupSaved", dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = ex.Message; }
    }
}
