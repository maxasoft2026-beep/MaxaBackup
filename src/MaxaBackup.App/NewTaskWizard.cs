using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;
using Microsoft.Win32;

namespace MaxaBackup.App;

/// <summary>
/// A new task step by step (0.4.0): name, folders (with their size), targets (with the size of
/// their disk), checks, summary. Nothing is saved before the last step. Later changes are made in
/// the task window, as before.
/// </summary>
public sealed class NewTaskWizard : Window
{
    private readonly ComputerView _computer;
    private readonly BackupJob _job = new();
    private int _step;
    private long? _sourceBytes;
    private int _measureRequest;

    private readonly Button[] _stepLabels;
    private readonly ContentControl _page = new();
    private readonly TextBlock _error = new() { Foreground = Brushes.DarkRed, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 330 };
    private readonly Button _back, _next, _save, _saveRun;

    // step 1
    private readonly TextBox _name = new() { FontSize = 15 };
    // step 2
    private readonly ListBox _sources = new() { Height = 180 };
    private readonly TextBlock _measure = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    // step 3
    private readonly ListBox _targets = new() { Height = 180 };
    // step 4
    private readonly CheckBox _verifyDefault = new() { Margin = new Thickness(0, 2, 0, 4) };
    private readonly CheckBox _restoreDefault = new() { Margin = new Thickness(0, 2, 0, 4) };
    private readonly TextBox _verifyDays = new() { Width = 80, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _restoreDays = new() { Width = 80, HorizontalAlignment = HorizontalAlignment.Left };
    // step 5
    private readonly StackPanel _summary = new();

    private readonly UIElement[] _pages;

    /// <summary>True when the task was saved: the start screen reads the computer again.</summary>
    public bool Changed { get; private set; }

    private IControlChannel Channel => _computer.Channel;

    public NewTaskWizard(Window owner, ComputerView computer)
    {
        _computer = computer;
        Owner = owner;
        Title = "MaxaBackup – " + Ui.F("WizardTitle", computer.Name);
        Width = 680;
        Height = 600;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 13;
        Background = Brushes.White;
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/maxabackup.ico")); } catch { /* no icon */ }
        _job.Name = "";

        // Steps along the top: where we are.
        var stepsRow = new StackPanel { Orientation = Orientation.Horizontal };
        _stepLabels = new[] { "WizStepName", "WizStepFolders", "WizStepTargets", "WizStepChecks", "WizStepSummary" }
            .Select((key, i) =>
            {
                var b = new Button { Content = Loc.T(key), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0), BorderBrush = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)) };
                var index = i;
                b.Click += (_, _) => GoTo(index);
                stepsRow.Children.Add(b);
                return b;
            }).ToArray();
        var top = new Border
        {
            Background = (Brush)Application.Current.FindResource("Panel"),
            Padding = new Thickness(16, 12, 16, 12),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = stepsRow,
        };

        _back = Ui.Button(Loc.T("Back"), (_, _) => GoTo(_step - 1));
        _next = Ui.Button(Loc.T("Next"), (_, _) => GoTo(_step + 1), primary: true);
        _save = Ui.Button(Loc.T("SaveTask"), async (_, _) => await SaveAsync(run: false), primary: true);
        _saveRun = Ui.Button(Loc.T("SaveAndRun"), async (_, _) => await SaveAsync(run: true));
        var cancel = Ui.Button(Loc.T("Cancel"), (_, _) => Close());
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in new[] { _back, _next, _saveRun, _save, cancel }) buttons.Children.Add(b);
        var bottomRow = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        bottomRow.Children.Add(buttons);
        bottomRow.Children.Add(_error);
        var bottom = new Border
        {
            Padding = new Thickness(16, 10, 16, 10),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = bottomRow,
        };

        _pages = new UIElement[] { NamePage(), FoldersPage(), TargetsPage(), ChecksPage(), _summary };

        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(top);
        dock.Children.Add(bottom);
        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(20, 14, 20, 14), Content = _page });
        Content = dock;

        ShowStep(0);
        Loaded += (_, _) => _name.Focus();
    }

    // ---------- pages ----------

    private static TextBlock Hint(string text) => new() { Text = text, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };

    private UIElement NamePage()
    {
        var p = new StackPanel();
        p.Children.Add(Ui.Header(Loc.T("WizNameTitle")));
        p.Children.Add(Hint(Loc.T("WizNameHint")));
        p.Children.Add(Ui.Text(Loc.T("TaskName")));
        p.Children.Add(_name);
        _name.KeyDown += (_, e) => { if (e.Key == Key.Enter) GoTo(1); };
        return p;
    }

    private UIElement FoldersPage()
    {
        var p = new StackPanel();
        p.Children.Add(Ui.Header(Loc.T("WizFoldersTitle")));
        p.Children.Add(Hint(Ui.F("WizFoldersHint", _computer.Name)));
        p.Children.Add(_sources);
        var add = Ui.Button(Loc.T("AddFolder"), (_, _) => AddFolders(), primary: true);
        var remove = Ui.Button(Loc.T("RemoveFolder"), (_, _) =>
        {
            if (_sources.SelectedItem is not string folder) return;
            _job.Sources.Remove(folder);
            RefreshSources();
        });
        var addFile = Ui.Button(Loc.T("AddFile"), (_, _) =>
        {
            var dialog = new OpenFileDialog { Multiselect = true };
            if (dialog.ShowDialog(this) != true) return;
            foreach (var file in dialog.FileNames)
                if (!_job.Sources.Contains(file, StringComparer.OrdinalIgnoreCase)) _job.Sources.Add(file);
            RefreshSources();
        });
        if (Channel.IsRemote) addFile.Visibility = Visibility.Collapsed;
        p.Children.Add(Ui.Row(add, addFile, remove));
        p.Children.Add(_measure);
        return p;
    }

    private UIElement TargetsPage()
    {
        var p = new StackPanel();
        p.Children.Add(Ui.Header(Loc.T("WizTargetsTitle")));
        p.Children.Add(Hint(Loc.T("WizTargetsHint")));
        p.Children.Add(_targets);
        _targets.MouseDoubleClick += (_, _) => EditTarget();
        p.Children.Add(Ui.Row(
            Ui.Button(Loc.T("AddTarget"), (_, _) => AddTarget(), primary: true),
            Ui.Button(Loc.T("EditTargetShort"), (_, _) => EditTarget()),
            Ui.Button(Loc.T("RemoveTargetShort"), (_, _) =>
            {
                if (_targets.SelectedItem is not TargetLine line) return;
                _job.Targets.Remove(line.Target);
                RefreshTargets();
            })));
        return p;
    }

    private UIElement ChecksPage()
    {
        var defaults = _computer.Settings ?? new AppSettings();
        var p = new StackPanel();
        p.Children.Add(Ui.Header(Loc.T("WizChecksTitle")));
        p.Children.Add(Hint(Loc.T("WizChecksHint")));
        p.Children.Add(Ui.Text(Loc.T("VerifyEvery")));
        _verifyDefault.Content = Ui.F("UseComputerDefault", defaults.VerifyOldCopiesEveryDays);
        _verifyDefault.IsChecked = true;
        _verifyDays.Text = defaults.VerifyOldCopiesEveryDays.ToString(CultureInfo.InvariantCulture);
        p.Children.Add(_verifyDefault);
        p.Children.Add(_verifyDays);
        p.Children.Add(Ui.Text(Loc.T("RestoreTestEvery"), 12));
        _restoreDefault.Content = Ui.F("UseComputerDefault", defaults.RestoreTestEveryDays);
        _restoreDefault.IsChecked = true;
        _restoreDays.Text = defaults.RestoreTestEveryDays.ToString(CultureInfo.InvariantCulture);
        p.Children.Add(_restoreDefault);
        p.Children.Add(_restoreDays);
        void Sync()
        {
            _verifyDays.IsEnabled = _verifyDefault.IsChecked != true;
            _restoreDays.IsEnabled = _restoreDefault.IsChecked != true;
            if (_verifyDefault.IsChecked == true) _verifyDays.Text = defaults.VerifyOldCopiesEveryDays.ToString(CultureInfo.InvariantCulture);
            if (_restoreDefault.IsChecked == true) _restoreDays.Text = defaults.RestoreTestEveryDays.ToString(CultureInfo.InvariantCulture);
        }
        _verifyDefault.Click += (_, _) => Sync();
        _restoreDefault.Click += (_, _) => Sync();
        Sync();
        return p;
    }

    private void BuildSummary()
    {
        var defaults = _computer.Settings ?? new AppSettings();
        _summary.Children.Clear();
        _summary.Children.Add(Ui.Header(Loc.T("WizSummaryTitle")));
        void Line(string label, string value)
        {
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            t.Inlines.Add(new System.Windows.Documents.Run(label + ": ") { FontWeight = FontWeights.SemiBold });
            t.Inlines.Add(new System.Windows.Documents.Run(value));
            _summary.Children.Add(t);
        }
        Line(Loc.T("SumName"), _job.Name);
        Line(Loc.T("SumFolders"), string.Join(Environment.NewLine, _job.Sources) + (_measure.Text.Length > 0 ? Environment.NewLine + _measure.Text : ""));
        Line(Loc.T("SumTargets"), string.Join(Environment.NewLine, _job.Targets.Select(t => new TargetLine(t).ToString())));
        Line(Loc.T("SumChecks"), Ui.F("SumChecksValue", _job.VerifyOldCopiesEveryDays ?? defaults.VerifyOldCopiesEveryDays, _job.RestoreTestEveryDays ?? defaults.RestoreTestEveryDays));
    }

    // ---------- moving between steps ----------

    private void ShowStep(int step)
    {
        _step = step;
        if (step == 4) BuildSummary();
        _page.Content = _pages[step];
        for (var i = 0; i < _stepLabels.Length; i++)
        {
            var current = i == step;
            _stepLabels[i].Background = current ? (Brush)Application.Current.FindResource("Accent") : Brushes.White;
            _stepLabels[i].Foreground = current ? Brushes.White : Brushes.DimGray;
            _stepLabels[i].FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _back.Visibility = step > 0 ? Visibility.Visible : Visibility.Collapsed;
        _next.Visibility = step < 4 ? Visibility.Visible : Visibility.Collapsed;
        _save.Visibility = _saveRun.Visibility = step == 4 ? Visibility.Visible : Visibility.Collapsed;
        _error.Text = "";
        if (step == 0) _name.Focus();
    }

    /// <summary>Forward only through checked steps; backwards always.</summary>
    private void GoTo(int to)
    {
        if (to < 0 || to > 4 || to == _step) return;
        for (var s = _step; s < to; s++)
        {
            if (Check(s) is not { } error) continue;
            ShowStep(s);
            _error.Text = error;
            return;
        }
        ShowStep(to);
    }

    /// <summary>Checks a step and writes it into the task. Returns an error text or null.</summary>
    private string? Check(int step)
    {
        switch (step)
        {
            case 0:
                _job.Name = _name.Text.Trim();
                return _job.Name.Length == 0 ? Loc.T("ErrTaskName") : null;
            case 1:
                return _job.Sources.Count == 0 ? Loc.T("ErrNoSources") : null;
            case 2:
                return _job.Targets.Count == 0 ? Loc.T("ErrNoTargets") : null;
            case 3:
                if (_verifyDefault.IsChecked == true) _job.VerifyOldCopiesEveryDays = null;
                else if (TryDays(_verifyDays.Text, out var v)) _job.VerifyOldCopiesEveryDays = v;
                else return Loc.T("ErrChecksDays");
                if (_restoreDefault.IsChecked == true) _job.RestoreTestEveryDays = null;
                else if (TryDays(_restoreDays.Text, out var r)) _job.RestoreTestEveryDays = r;
                else return Loc.T("ErrChecksDays");
                return null;
            default:
                return null;
        }
    }

    private static bool TryDays(string text, out int days) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out days) && days is >= 0 and <= 3650;

    // ---------- folders and their size ----------

    private void AddFolders()
    {
        IEnumerable<string> folders;
        if (Channel.IsRemote)
        {
            var picked = RemoteFolderDialog.Pick(this, Channel, _job.Sources.LastOrDefault());
            if (picked is null) return;
            folders = new[] { picked };
        }
        else
        {
            // This computer: the folder window of Windows itself.
            var dialog = new OpenFolderDialog { Multiselect = true };
            if (dialog.ShowDialog(this) != true) return;
            folders = dialog.FolderNames;
        }
        foreach (var folder in folders)
            if (!_job.Sources.Contains(folder, StringComparer.OrdinalIgnoreCase)) _job.Sources.Add(folder);
        RefreshSources();
    }

    private void RefreshSources()
    {
        _sources.ItemsSource = null;
        _sources.ItemsSource = _job.Sources;
        _ = MeasureAsync();
    }

    /// <summary>The service of the task's computer counts the files and their size (at most 45 seconds).</summary>
    private async Task MeasureAsync()
    {
        var request = ++_measureRequest;
        _sourceBytes = null;
        if (_job.Sources.Count == 0) { _measure.Text = ""; return; }
        _measure.Foreground = Brushes.Gray;
        _measure.Text = Loc.T("Measuring");
        string text;
        try
        {
            var r = await Channel.SendAsync(new ControlRequest { Command = "measure", Job = _job }, 60000);
            if (request != _measureRequest) return;
            if (!r.Ok || r.Measure is null)
            {
                text = r.Message.StartsWith("Unknown command", StringComparison.Ordinal) ? Ui.F("MeasureOld", _computer.Name) : r.Message;
            }
            else
            {
                var m = r.Measure;
                _sourceBytes = m.SourceBytes;
                text = Ui.F(r.MeasureIncomplete ? "MeasuredIncomplete" : "Measured", Fmt.Count(m.SourceFiles), Fmt.Size(m.SourceBytes));
                _measure.Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));
            }
        }
        catch (Exception ex)
        {
            if (request != _measureRequest) return;
            text = ex.Message;
        }
        _measure.Text = text;
    }

    // ---------- targets ----------

    /// <summary>A target as a line of the list.</summary>
    private sealed record TargetLine(BackupTarget Target)
    {
        public override string ToString() =>
            $"{Loc.T($"BackupMethod.{Target.Method}")} → {Target.Path}  ·  {Fmt.Schedule(Target.Schedule)}";
    }

    private void RefreshTargets(BackupTarget? select = null)
    {
        var lines = _job.Targets.Select(t => new TargetLine(t)).ToList();
        _targets.ItemsSource = lines;
        if (select is not null) _targets.SelectedItem = lines.FirstOrDefault(l => l.Target == select);
    }

    private void AddTarget()
    {
        var dialog = new TargetDialog(new BackupTarget { Schedule = new Schedule { Kind = ScheduleKind.Daily, Time = "02:00" } }, isNew: true, Channel)
        {
            Owner = this,
            TaskBytes = _sourceBytes,
        };
        if (dialog.ShowDialog() != true) return;
        _job.Targets.Add(dialog.Result);
        RefreshTargets(dialog.Result);
        _error.Text = "";
    }

    private void EditTarget()
    {
        if (_targets.SelectedItem is not TargetLine line) return;
        var dialog = new TargetDialog(line.Target, isNew: false, Channel) { Owner = this, TaskBytes = _sourceBytes };
        if (dialog.ShowDialog() != true) return;
        _job.Targets[_job.Targets.IndexOf(line.Target)] = dialog.Result;
        RefreshTargets(dialog.Result);
    }

    // ---------- save ----------

    private async Task SaveAsync(bool run)
    {
        for (var s = 0; s < 4; s++)
        {
            if (Check(s) is not { } error) continue;
            ShowStep(s);
            _error.Text = error;
            return;
        }
        foreach (var t in _job.Targets.Where(t => string.IsNullOrWhiteSpace(t.Name)))
            t.Name = Loc.T($"BackupMethod.{t.Method}");
        IsEnabled = false;
        try
        {
            var job = _job;
            var (ok, message) = await _computer.UpdateSettingsAsync(s => s.Jobs.Add(job));
            if (!ok)
            {
                MessageBox.Show(this, message, "MaxaBackup", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Changed = true;
            if (run)
            {
                try { await Channel.SendAsync(new ControlRequest { Command = "run", JobId = job.Id }); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "MaxaBackup", MessageBoxButton.OK, MessageBoxImage.Warning); }
            }
            Close();
        }
        finally
        {
            IsEnabled = true;
        }
    }
}
