using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Restore;
using MaxaBackup.Core.Running;
using Microsoft.Win32;

namespace MaxaBackup.App;

/// <summary>
/// One task in its own window (0.2.7), opened from the start screen. Works on a copy of the task:
/// the computer's settings change only with "Save" (or "Run", which saves first).
/// </summary>
public partial class TaskWindow : Window
{
    private readonly ComputerView _computer;
    private BackupJob _job;
    private bool _isNew;
    private string _saved;

    private IControlChannel Channel => _computer.Channel;
    private AppSettings ComputerSettings => _computer.Settings ?? new AppSettings();

    /// <summary>True when the task was saved or deleted: the start screen reads the computer again.</summary>
    public bool Changed { get; private set; }

    public TaskWindow(Window owner, ComputerView computer, BackupJob job, bool isNew)
    {
        InitializeComponent();
        Owner = owner;
        _computer = computer;
        _job = Copy(job);
        _isNew = isNew;
        _saved = isNew ? "" : Json(_job);
        ComputerText.Text = Ui.F("TaskOn", computer.Title);
        DeleteButton.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        ShowJob();
        Loaded += (_, _) => { if (_isNew) { JobName.Focus(); JobName.SelectAll(); } };
    }

    private static BackupJob Copy(BackupJob job) =>
        JsonSerializer.Deserialize<BackupJob>(JsonSerializer.Serialize(job, JsonStore.Options), JsonStore.Options)!;

    private static string Json(BackupJob job) => JsonSerializer.Serialize(job, JsonStore.Options);

    private void ShowJob()
    {
        JobPanel.DataContext = _job;
        PatternsBox.Text = string.Join(Environment.NewLine, _job.Exclusions.Patterns);
        // The service of another computer lists only its folders; files are chosen only on this computer.
        if (Channel.IsRemote) ExcludeFile.Visibility = AddFile.Visibility = Visibility.Collapsed;
        ShowChecks();
        RefreshTargets(_job.Targets.FirstOrDefault());
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        var name = string.IsNullOrWhiteSpace(_job.Name) ? Loc.T("NewTaskName") : _job.Name;
        HeaderText.Text = name;
        Title = $"MaxaBackup – {name} ({_computer.Name})";
    }

    private void JobName_TextChanged(object sender, TextChangedEventArgs e) => UpdateHeader();

    private void ShowMessage(string text) => MessageText.Text = text;

    // ---------- checks of this task ----------

    private void ShowChecks()
    {
        var defaults = ComputerSettings;
        VerifyDefaultBox.Content = Ui.F("UseComputerDefault", defaults.VerifyOldCopiesEveryDays);
        RestoreDefaultBox.Content = Ui.F("UseComputerDefault", defaults.RestoreTestEveryDays);
        VerifyDefaultBox.IsChecked = _job.VerifyOldCopiesEveryDays is null;
        RestoreDefaultBox.IsChecked = _job.RestoreTestEveryDays is null;
        VerifyDaysBox.Text = defaults.VerifyDaysFor(_job).ToString(CultureInfo.InvariantCulture);
        RestoreDaysBox.Text = defaults.RestoreTestDaysFor(_job).ToString(CultureInfo.InvariantCulture);
        VerifyDaysBox.IsEnabled = VerifyDefaultBox.IsChecked != true;
        RestoreDaysBox.IsEnabled = RestoreDefaultBox.IsChecked != true;
    }

    private void ChecksDefault_Click(object sender, RoutedEventArgs e)
    {
        var defaults = ComputerSettings;
        VerifyDaysBox.IsEnabled = VerifyDefaultBox.IsChecked != true;
        RestoreDaysBox.IsEnabled = RestoreDefaultBox.IsChecked != true;
        if (VerifyDefaultBox.IsChecked == true) VerifyDaysBox.Text = defaults.VerifyOldCopiesEveryDays.ToString(CultureInfo.InvariantCulture);
        if (RestoreDefaultBox.IsChecked == true) RestoreDaysBox.Text = defaults.RestoreTestEveryDays.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Writes the checks and the exclusion rules into the copy. Returns an error text or null.</summary>
    private string? CommitControls()
    {
        _job.Exclusions.Patterns = PatternsBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (VerifyDefaultBox.IsChecked == true) _job.VerifyOldCopiesEveryDays = null;
        else if (TryDays(VerifyDaysBox.Text, out var v)) _job.VerifyOldCopiesEveryDays = v;
        else return Loc.T("ErrChecksDays");
        if (RestoreDefaultBox.IsChecked == true) _job.RestoreTestEveryDays = null;
        else if (TryDays(RestoreDaysBox.Text, out var r)) _job.RestoreTestEveryDays = r;
        else return Loc.T("ErrChecksDays");
        return null;
    }

    private static bool TryDays(string text, out int days) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out days) && days is >= 0 and <= 3650;

    private bool IsDirty => _isNew || CommitControls() is not null || Json(_job) != _saved;

    // ---------- save, run, delete, close ----------

    private async Task<bool> SaveAsync()
    {
        if (CommitControls() is { } error) { ShowMessage(error); Tabs.SelectedIndex = 2; return false; }
        _job.Name = _job.Name.Trim();
        if (_job.Name.Length == 0) { ShowMessage(Loc.T("ErrTaskName")); JobName.Focus(); return false; }
        foreach (var t in _job.Targets.Where(t => string.IsNullOrWhiteSpace(t.Name)))
            t.Name = Loc.T($"BackupMethod.{t.Method}");

        var job = Copy(_job);
        IsEnabled = false;
        try
        {
            var (ok, message) = await _computer.UpdateSettingsAsync(s =>
            {
                var at = s.Jobs.FindIndex(j => j.Id == job.Id);
                if (at >= 0) s.Jobs[at] = job;
                else s.Jobs.Add(job);
            });
            ShowMessage(message);
            if (!ok)
            {
                MessageBox.Show(this, message, "MaxaBackup", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            // The service's copy: passwords are now encrypted there and gone from the window.
            var fresh = _computer.Settings?.Jobs.FirstOrDefault(j => j.Id == job.Id);
            var selected = (TargetsGrid.SelectedItem as BackupTarget)?.Id;
            if (fresh is not null) _job = Copy(fresh);
            _isNew = false;
            _saved = Json(_job);
            Changed = true;
            DeleteButton.Visibility = Visibility.Visible;
            ShowJob();
            TargetsGrid.SelectedItem = _job.Targets.FirstOrDefault(t => t.Id == selected) ?? TargetsGrid.SelectedItem;
            return true;
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async void RunTask_Click(object sender, RoutedEventArgs e) => await RunAsync("run", null);

    private async void RunTarget_Click(object sender, RoutedEventArgs e)
    {
        if (TargetsGrid.SelectedItem is not BackupTarget t) { ShowMessage(Loc.T("SelectTarget")); return; }
        await RunAsync("run", t.Id);
    }

    private async void VerifyTarget_Click(object sender, RoutedEventArgs e)
    {
        if (TargetsGrid.SelectedItem is not BackupTarget t) { ShowMessage(Loc.T("SelectTarget")); return; }
        await RunAsync("verify", t.Id);
    }

    /// <summary>Runs this task (or one target) on its computer; unsaved changes are saved first.</summary>
    private async Task RunAsync(string command, Guid? targetId)
    {
        if (IsDirty && !await SaveAsync()) return;
        try
        {
            var r = await Channel.SendAsync(new ControlRequest { Command = command, JobId = _job.Id, TargetId = targetId });
            ShowMessage(r.Ok ? Loc.T("QueuedTask") : r.Message);
            Changed = true;
        }
        catch (Exception ex)
        {
            ShowMessage((Channel.IsRemote ? Ui.F("RemoteDown", _computer.Name) : Loc.T("ServiceDown")) + " – " + ex.Message);
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_isNew) return;
        if (MessageBox.Show(this, Loc.T("ConfirmDelete"), "MaxaBackup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var id = _job.Id;
        var (ok, message) = await _computer.UpdateSettingsAsync(s => s.Jobs.RemoveAll(j => j.Id == id));
        if (!ok) { MessageBox.Show(this, message, "MaxaBackup", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        Changed = true;
        _saved = Json(_job);
        _isNew = false;
        _closingChecked = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private bool _closingChecked;

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closingChecked || !IsDirty) return;
        // Ask once; the window stays open while the answer is saved.
        e.Cancel = true;
        var answer = MessageBox.Show(this, Loc.T("ConfirmSaveChanges"), "MaxaBackup", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return;
        if (answer == MessageBoxResult.Yes && !await SaveAsync()) return;
        _closingChecked = true;
        Close();
    }

    // ---------- folders ----------

    private void AddSource_Click(object sender, RoutedEventArgs e)
    {
        IEnumerable<string> folders;
        if (Channel.IsRemote)
        {
            // The folders of the managed computer, listed by its service.
            var picked = RemoteFolderDialog.Pick(this, Channel, _job.Sources.LastOrDefault());
            if (picked is null) return;
            folders = new[] { picked };
        }
        else
        {
            var dialog = new OpenFolderDialog { Multiselect = true };
            if (dialog.ShowDialog(this) != true) return;
            folders = dialog.FolderNames;
        }
        foreach (var folder in folders)
            if (!_job.Sources.Contains(folder, StringComparer.OrdinalIgnoreCase)) _job.Sources.Add(folder);
        SourcesList.Items.Refresh();
    }

    private void AddFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var file in dialog.FileNames)
            if (!_job.Sources.Contains(file, StringComparer.OrdinalIgnoreCase)) _job.Sources.Add(file);
        SourcesList.Items.Refresh();
    }

    private void RemoveSource_Click(object sender, RoutedEventArgs e)
    {
        if (SourcesList.SelectedItem is not string folder) return;
        _job.Sources.Remove(folder);
        SourcesList.Items.Refresh();
    }

    private void ExcludeFolder_Click(object sender, RoutedEventArgs e)
    {
        var start = _job.Sources.Contains(SourcesList.SelectedItem as string ?? "") ? (string)SourcesList.SelectedItem : _job.Sources.FirstOrDefault();
        if (RemoteFolderDialog.Pick(this, Channel, start) is { } folder) Exclude([folder], isFolder: true);
    }

    private void ExcludeFile_Click(object sender, RoutedEventArgs e)
    {
        var start = SourcesList.SelectedItem as string ?? _job.Sources.FirstOrDefault();
        var dialog = new OpenFileDialog { Multiselect = true, DereferenceLinks = false };
        if (System.IO.Directory.Exists(start)) dialog.InitialDirectory = start;
        if (dialog.ShowDialog(this) == true) Exclude(dialog.FileNames, isFolder: false);
    }

    /// <summary>Adds the chosen ones to the rules, each on its own line; they are saved with the task.</summary>
    private void Exclude(IEnumerable<string> paths, bool isFolder)
    {
        var lines = PatternsBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        foreach (var path in paths)
        {
            if (Core.Scanning.ExclusionMatcher.RuleFor(path, isFolder, _job.Sources) is not { } rule) { ShowMessage(Loc.T("ErrExcludeOutside")); continue; }
            if (!lines.Contains(rule, StringComparer.OrdinalIgnoreCase)) lines.Add(rule);
        }
        PatternsBox.Text = string.Join(Environment.NewLine, lines);
        PatternsBox.ScrollToEnd();
    }

    // ---------- targets ----------

    private void RefreshTargets(BackupTarget? select)
    {
        TargetsGrid.ItemsSource = null;
        TargetsGrid.ItemsSource = _job.Targets;
        if (select is not null) TargetsGrid.SelectedItem = select;
        NoTargetsText.Visibility = _job.Targets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var restoreSelected = (RestoreTargetBox.SelectedItem as BackupTarget)?.Id;
        RestoreTargetBox.ItemsSource = null;
        RestoreTargetBox.ItemsSource = _job.Targets;
        if (_job.Targets.Count > 0)
            RestoreTargetBox.SelectedItem = _job.Targets.FirstOrDefault(t => t.Id == restoreSelected) ?? _job.Targets[0];
    }

    private void AddTarget_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new TargetDialog(new BackupTarget { Schedule = new Schedule { Kind = ScheduleKind.Daily, Time = "02:00" } }, isNew: true, Channel) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _job.Targets.Add(dialog.Result);
        RefreshTargets(dialog.Result);
        ShowMessage(Loc.T("NeedSaveTask"));
    }

    private void EditTarget_Click(object sender, RoutedEventArgs e) => EditSelectedTarget();

    private void TargetsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<DataGridRow>(d) is not null) EditSelectedTarget();
    }

    private void EditSelectedTarget()
    {
        if (TargetsGrid.SelectedItem is not BackupTarget target) { ShowMessage(Loc.T("SelectTarget")); return; }
        var dialog = new TargetDialog(target, isNew: false, Channel) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _job.Targets[_job.Targets.IndexOf(target)] = dialog.Result;
        RefreshTargets(dialog.Result);
        ShowMessage(Loc.T("NeedSaveTask"));
    }

    private void RemoveTarget_Click(object sender, RoutedEventArgs e)
    {
        if (TargetsGrid.SelectedItem is not BackupTarget target) return;
        _job.Targets.Remove(target);
        RefreshTargets(null);
        ShowMessage(Loc.T("NeedSaveTask"));
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var cur = d; cur is not null; cur = System.Windows.Media.VisualTreeHelper.GetParent(cur))
            if (cur is T t) return t;
        return null;
    }

    // ---------- tabs ----------

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Inner lists raise this event too: react only to a change of tab.
        if (e.OriginalSource != Tabs) return;
        if (Tabs.SelectedItem == RestoreTab) _ = ShowPointsAsync(RestoreTargetBox.SelectedItem as BackupTarget);
        if (Tabs.SelectedItem == HistoryTab) _ = RefreshHistoryAsync();
    }

    // ---------- restore ----------

    private BackupTarget? RestoreTarget => RestoreTargetBox.SelectedItem as BackupTarget;

    private void RefreshPoints_Click(object sender, RoutedEventArgs e) => _ = ShowPointsAsync(RestoreTarget);

    private void RestoreTargetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem == RestoreTab) _ = ShowPointsAsync(RestoreTarget);
    }

    private int _pointsRequest;

    /// <summary>The service of the task's computer lists the points (it reaches the NAS and the disks there).</summary>
    private async Task ShowPointsAsync(BackupTarget? target)
    {
        var request = ++_pointsRequest;
        PointsList.ItemsSource = null;
        PointsInfo.Text = "";
        if (target is null) { PointsInfo.Text = _job.Targets.Count == 0 ? Loc.T("NoTargets") : ""; return; }
        if (_isNew) { PointsInfo.Text = Loc.T("NeedSaveTask"); return; }
        try
        {
            List<RestorePoint> points;
            try
            {
                var r = await Channel.SendAsync(new ControlRequest { Command = "list-points", JobId = _job.Id, TargetId = target.Id }, 30000);
                if (!r.Ok) throw new InvalidOperationException(r.Message);
                points = r.Points ?? new List<RestorePoint>();
            }
            catch (Exception ex) when (!Channel.IsRemote && ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                // This computer without a running service: the window reads the copies itself.
                var job = _job;
                var settings = ComputerSettings;
                points = await Task.Run(() =>
                {
                    using var dest = new DestinationResolver().Open(target);
                    return new RestoreService(settings).ListPoints(target, JobRunner.JobFolder(dest.Root, job))
                        .Where(p => p.CreatedUtc > DateTime.MinValue.AddYears(1)).ToList();
                });
            }
            if (request != _pointsRequest) return;
            PointsList.ItemsSource = points;
            if (points.Count == 0) PointsInfo.Text = Loc.T("NoPoints");
            else PointsList.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            if (request == _pointsRequest) PointsInfo.Text = ex.Message;
        }
    }

    private async Task<bool> LocalServiceRunsAsync()
    {
        try { return (await new PipeChannel().SendAsync(new ControlRequest { Command = "ping" }, 1000)).Ok; }
        catch { return false; }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (RestoreTarget is not { } target) { ShowMessage(Loc.T("SelectTarget")); return; }
        if (PointsList.SelectedItem is not RestorePoint point) { ShowMessage(Loc.T("SelectPoint")); return; }
        var output = RemoteFolderDialog.Pick(this, Channel, null);
        if (output is null) return;
        var filter = RestoreFilterBox.Text.Trim();
        var job = _job;
        IsEnabled = false;
        ShowMessage(Loc.T("Restoring"));
        try
        {
            TargetRunResult result;
            if (Channel.IsRemote || await LocalServiceRunsAsync())
            {
                // The service restores on the task's computer and writes the restore to its history.
                var r = await Channel.SendAsync(new ControlRequest
                {
                    Command = "restore", JobId = job.Id, TargetId = target.Id, Point = point, OutputFolder = output,
                    Filter = string.IsNullOrEmpty(filter) ? null : filter,
                }, (int)TimeSpan.FromHours(12).TotalMilliseconds);
                if (!r.Ok || r.Result is null) throw new InvalidOperationException(r.Message);
                result = r.Result;
            }
            else
            {
                var settings = ComputerSettings;
                result = await Task.Run(() =>
                {
                    using var dest = new DestinationResolver().Open(target);
                    return new RestoreService(settings).Restore(job, target, JobRunner.JobFolder(dest.Root, job), point, output,
                        string.IsNullOrEmpty(filter) ? null : filter, CancellationToken.None);
                });
            }
            ShowMessage("");
            MessageBox.Show(this,
                $"{Loc.T("RestoreDone")}: {Loc.T($"RunStatus.{result.Status}")}\n{result.FilesCopied} → {output}" +
                (result.Errors.Count > 0 ? "\n\n" + string.Join("\n", result.Errors.Take(20)) : ""),
                "MaxaBackup", MessageBoxButton.OK,
                result.Status == RunStatus.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "MaxaBackup", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    // ---------- history of this task ----------

    private async void RefreshHistory_Click(object sender, RoutedEventArgs e) => await RefreshHistoryAsync();

    private async Task RefreshHistoryAsync()
    {
        try
        {
            List<TargetRunResult> all;
            try
            {
                var r = await Channel.SendAsync(new ControlRequest { Command = "get-history", Count = 2000 }, 15000);
                if (!r.Ok) { ShowMessage(r.Message); return; }
                all = r.History ?? new List<TargetRunResult>();
            }
            catch (Exception) when (!Channel.IsRemote)
            {
                all = HistoryStore.ReadLast(2000).ToList();
            }
            HistoryGrid.ItemsSource = all.Where(h => h.JobId == _job.Id).OrderByDescending(h => h.StartedUtc).ToList();
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
    }

    private void HistoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is not TargetRunResult r) { HistoryDetails.Text = ""; return; }
        var lines = new List<string>
        {
            $"{r.JobName} / {r.TargetName} – {Loc.T($"RunStatus.{r.Status}")}",
            $"{r.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} – {r.FinishedUtc.ToLocalTime():HH:mm:ss}",
            $"scanned {r.FilesScanned}, copied {r.FilesCopied}, unchanged {r.FilesUnchanged}, removed {r.FilesRemoved}, {r.BytesCopied / 1048576.0:0.0} MB",
        };
        if (r.ArchiveFile is not null) lines.Add(r.ArchiveFile);
        lines.AddRange(r.Messages);
        lines.AddRange(r.Errors.Select(x => "✖ " + x));
        lines.AddRange(r.Warnings.Select(x => "⚠ " + x));
        lines.AddRange(r.SkippedFiles.Select(x => "skipped: " + x));
        HistoryDetails.Text = string.Join(Environment.NewLine, lines);
    }

    private void HistoryStats_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is not TargetRunResult r) { ShowMessage(Loc.T("StNoRun")); return; }
        var all = (HistoryGrid.ItemsSource as IEnumerable<TargetRunResult>) ?? Enumerable.Empty<TargetRunResult>();
        new StatsWindow(this, r, all).ShowDialog();
    }
}
