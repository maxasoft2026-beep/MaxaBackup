using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Data;
using System.Windows.Threading;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Remote;
using MaxaBackup.Core.Running;
using MaxaBackup.Core.Update;

namespace MaxaBackup.App;

/// <summary>
/// The start screen (0.2.7): every computer (this one and the paired ones) with all its tasks, their last and
/// next run and what runs now. A click on a task opens it in its own window; "Run" starts just that task.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ObservableCollection<ComputerView> _computers = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _languageSet;
    private bool _settingLanguage;
    private readonly bool _afterUpdate = Environment.GetCommandLineArgs().Contains("--after-update");

    public MainWindow()
    {
        InitializeComponent();
        // A small screen (1366×768): otherwise the title bar ends up above the top edge.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        DisksList.ItemsSource = _disks;
        Strip.Forget += async d => await ForgetDiskAsync(d);
        VersionText.Text = "v" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "");
        foreach (var (code, name, _) in MaxaBackup.Core.Texts.Languages) LanguageBox.Items.Add(new ComboBoxItem { Tag = code, Content = name });
        ComputersList.ItemsSource = _computers;
        _timer.Tick += (_, _) => Tick();
        InputManager.Current.PreProcessInput += (_, e) => { if (e.StagingItem.Input is MouseEventArgs or KeyEventArgs) _lastInput = Environment.TickCount64; };
        // Opened again by the service after an update (0.8.1): it does not take the keyboard from another program.
        ShowActivated = !_afterUpdate;
        Loaded += async (_, _) =>
        {
            await LoadComputersAsync();
            _timer.Start();
        };
    }

    private void ShowMessage(string text) => MessageText.Text = text;

    private long _lastInput = Environment.TickCount64;

    /// <summary>
    /// Somebody works here, so a quiet update waits (0.6.0): a dialog is open or the mouse or a key was used in
    /// the last 10 minutes. A window left open for days does not hold the update back.
    /// </summary>
    private bool InUse => Application.Current.Windows.OfType<Window>().Count(w => w.IsVisible) > 1 || Environment.TickCount64 - _lastInput < 10 * 60_000;

    private void Help_Click(object sender, RoutedEventArgs e) => new HelpWindow(this).ShowDialog();

    private void Disks_Click(object sender, RoutedEventArgs e)
    {
        if (ComputerOf(sender) is not { } view) return;
        new DisksWindow(this, view).ShowDialog();
        RefreshSoon(view, details: false);
    }

    private void Donate_Click(object sender, RoutedEventArgs e) => Links.Open(Links.Donate);

    private static ComputerView? ComputerOf(object sender) => (sender as FrameworkElement)?.DataContext as ComputerView;

    // ---------- computers ----------

    /// <summary>This computer first, then the paired ones by name.</summary>
    private async Task LoadComputersAsync()
    {
        Select(null);
        _computers.Clear();
        _computers.Add(new ComputerView(null, new PipeChannel()));
        try
        {
            var list = ClientStore.Load();
            if (list.Computers.Count > 0)
            {
                var certificate = await Task.Run(() => ClientStore.Certificate);
                foreach (var c in list.Computers.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
                    _computers.Add(new ComputerView(c, new RemoteChannel(c, certificate)));
            }
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
        Tick();
    }

    private void AddComputer_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AddComputerDialog(this);
        if (!dialog.ShowDialog() || dialog.Result is null) return;
        _ = LoadComputersAsync();
        ShowMessage(Ui.F("PairedWith", dialog.Result.Name));
    }

    private void RemoveComputer_Click(object sender, RoutedEventArgs e)
    {
        if (ComputerOf(sender) is not { Computer: { } computer } view) return;
        if (MessageBox.Show(this, Loc.T("ConfirmRemoveComputer") + "\n\n" + view.Title, "MaxaBackup",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var list = ClientStore.Load();
            list.Computers.RemoveAll(c => c.Id == computer.Id);
            if (list.LastSelected == computer.Id) list.LastSelected = null;
            ClientStore.Save(list);
            if (_selected?.Computer == view) Select(null);
            _computers.Remove(view);
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
    }

    private void RemoteManagement_Click(object sender, RoutedEventArgs e) => new RemoteAccessDialog(this).ShowDialog();

    /// <summary>The screen of a paired computer in its own window (0.3.0); several can be open.</summary>
    private void RemoteDesktop_Click(object sender, RoutedEventArgs e)
    {
        if (ComputerOf(sender) is not { Computer: { } computer }) return;
        try
        {
            new DesktopWindow(computer, ClientStore.Certificate).Show();
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
    }

    private void GeneralSettings_Click(object sender, RoutedEventArgs e)
    {
        if (ComputerOf(sender) is not { } view) return;
        if (view.Settings is null) { ShowMessage(Ui.F("RemoteDown", view.Name)); return; }
        if (GeneralSettingsDialog.Show(this, view)) ShowMessage(Loc.T("Saved"));
    }

    // ---------- refresh: status every 1–3 s, tasks and history every 20 s ----------

    private void Tick()
    {
        var now = DateTime.UtcNow;
        foreach (var c in _computers.ToList())
            if (!c.Busy && (now >= c.NextStatusUtc || now >= c.NextDetailsUtc))
                _ = RefreshAsync(c);
        ShowBottom();
    }

    /// <summary>Reads a computer again as soon as possible (after a save, a run, an update).</summary>
    private void RefreshSoon(ComputerView c, bool details)
    {
        c.NextStatusUtc = DateTime.MinValue;
        if (details) c.NextDetailsUtc = DateTime.MinValue;
        Tick();
    }

    private async Task RefreshAsync(ComputerView c)
    {
        c.Busy = true;
        try
        {
            var details = DateTime.UtcNow >= c.NextDetailsUtc;
            try
            {
                var r = await c.Channel.SendAsync(new ControlRequest { Command = "status", InUse = InUse }, c.IsRemote ? 4000 : 1000);
                if (!r.Ok) throw new InvalidOperationException(r.Message);
                var wasOffline = !c.Online;
                // A run has just ended or the computer came back: read its tasks and history again.
                if (c.ApplyStatus(r) || wasOffline) details = true;
                if (c.UpdatingTo is not null && UpdatePackage.ParseVersion(r.Version) >= c.UpdatingTo)
                {
                    ShowMessage(Ui.F("UpdateDone", c.Name, c.UpdatingTo));
                    c.UpdatingTo = null;
                }
                c.ShowUpdate(LocalPackage.Value);
                c.NextStatusUtc = DateTime.UtcNow + TimeSpan.FromSeconds(c.Progress is null ? 3 : 1);
            }
            catch (Exception ex)
            {
                c.SetOffline(ex.Message);
                c.NextStatusUtc = DateTime.UtcNow + TimeSpan.FromSeconds(c.IsRemote ? 15 : 5);
                // This computer without a running service: its tasks are read from the files.
                if (c.IsLocal && details) LoadLocalFromFiles(c);
                if (details) c.NextDetailsUtc = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                return;
            }
            if (details) await RefreshDetailsAsync(c);
        }
        finally
        {
            c.Busy = false;
        }
    }

    private async Task RefreshDetailsAsync(ComputerView c)
    {
        try
        {
            var s = await c.Channel.SendAsync(new ControlRequest { Command = "get-settings" }, 15000);
            var h = await c.Channel.SendAsync(new ControlRequest { Command = "get-history", Count = 500 }, 15000);
            c.SetDetails(s.Ok ? s.Settings ?? new AppSettings() : null, h.Ok ? h.History ?? new List<TargetRunResult>() : null);
            if (!s.Ok) ShowMessage($"{c.Name}: {s.Message}");
        }
        catch (Exception ex)
        {
            if (c.IsLocal) LoadLocalFromFiles(c);
            else ShowMessage($"{c.Name}: {ex.Message}");
        }
        c.NextDetailsUtc = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        if (c.IsLocal) ApplyLanguageOnce(c.Settings);
    }

    private void LoadLocalFromFiles(ComputerView c)
    {
        try
        {
            var settings = JsonStore.LoadOrNew<AppSettings>(AppPaths.SettingsFile);
            List<TargetRunResult> history;
            try { history = HistoryStore.ReadLast(500).ToList(); }
            catch { history = new List<TargetRunResult>(); }
            c.SetDetails(settings, history);
            ApplyLanguageOnce(settings);
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
    }

    // ---------- tasks ----------

    private void NewTask_Click(object sender, RoutedEventArgs e)
    {
        if (ComputerOf(sender) is not { } view) return;
        if (view.Settings is null) { ShowMessage(Ui.F("RemoteDown", view.Name)); return; }
        // Step by step (0.4.0); the task window is for changing it later.
        var wizard = new NewTaskWizard(this, view);
        wizard.ShowDialog();
        RefreshSoon(view, details: wizard.Changed);
    }

    /// <summary>Statistics of the last backup of a task (0.4.0).</summary>
    private void TaskStats_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TaskRow row) return;
        var history = row.Computer.History.Where(h => h.JobId == row.Job.Id).ToList();
        var last = history.Where(h => h.Operation == "backup").OrderByDescending(h => h.StartedUtc).FirstOrDefault();
        if (last is null) { ShowMessage(Loc.T("NoHistoryYet")); return; }
        new StatsWindow(this, last, history).ShowDialog();
    }

    // ---------- the bottom of the window: load, selected task, its disks (0.5.0) ----------

    private readonly LoadMeter _ownLoad = new();
    private readonly ObservableCollection<DiskView> _disks = new();
    private TaskRow? _selected;
    private string _disksOf = "";
    private DateTime _nextDisksUtc;
    private bool _readingDisks, _readingLoad;
    private MachineLoad? _localLoad;

    /// <summary>Each computer has its own list: a choice in one takes away the choice in the others.</summary>
    private void Tasks_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == sender && e.AddedItems.Count > 0 && e.AddedItems[0] is TaskRow row) Select(row);
    }

    private void Select(TaskRow? row)
    {
        if (_selected == row) return;
        _selected = row;
        foreach (var r in _computers.SelectMany(c => c.Rows)) r.IsSelected = r == row;
        ShowBottom();
    }

    private void ShowBottom()
    {
        // The selected task was deleted.
        if (_selected is not null && !_selected.Computer.Rows.Contains(_selected)) _selected = null;
        var computer = _selected?.Computer ?? _computers.FirstOrDefault(c => c.IsLocal);
        LoadTitle.Text = computer?.Title ?? "";
        // This computer is measured by the window itself, so it works without the service too.
        if (computer is { IsLocal: true }) _ = ReadOwnLoadAsync();
        var load = computer is { IsLocal: true } ? _localLoad : computer?.Load;
        CpuGauge.Value = load?.CpuPercent;
        MemoryGauge.Value = load?.MemoryPercent;
        MemoryInfo.Text = load is null ? "" : Ui.F("MemoryOf", Fmt.Size(load.MemoryUsedBytes), Fmt.Size(load.MemoryTotalBytes));
        CpuInfo.Text = load is null && computer is { IsRemote: true, Online: true } ? Loc.T("LoadOld") : "";

        ShowAllDisks(computer);

        SelectHint.Visibility = _selected is null ? Visibility.Visible : Visibility.Collapsed;
        TaskDetails.Visibility = _selected is null ? Visibility.Collapsed : Visibility.Visible;
        if (_selected is null) { _disks.Clear(); _disksOf = ""; return; }
        SelectedTitle.Text = _selected.Name;
        var key = _selected.Job.Id + Loc.I.Language + string.Join("|", _selected.Job.Targets.Select(t => t.Id + t.Path));
        if (key != _disksOf)
        {
            _disksOf = key;
            _disks.Clear();
            foreach (var t in _selected.Job.Targets) _disks.Add(new DiskView(t));
            _nextDisksUtc = DateTime.MinValue;
            _readingDisks = false; // a slow disk of the task before does not hold this one
        }
        ShowProblems(_selected);
        if (!_readingDisks && DateTime.UtcNow >= _nextDisksUtc) _ = ReadDisksAsync(_selected, _disks.ToList());
    }

    private ComputerView? _stripOf;
    private DateTime _nextStripUtc;

    /// <summary>All disks of the computer, asked every 10 seconds, so a new one appears by itself (0.8.0).</summary>
    private void ShowAllDisks(ComputerView? computer)
    {
        if (computer != _stripOf) { _stripOf = computer; _nextStripUtc = default; AllDisks.Visibility = Visibility.Collapsed; }
        if (computer is not { Online: true }) { AllDisks.Visibility = Visibility.Collapsed; return; }
        AllDisksTitle.Text = Loc.T("Disks") + " – " + computer.Title;
        if (DateTime.UtcNow >= _nextStripUtc) _ = ReadAllDisksAsync(computer, new ControlRequest { Command = "disks" });
    }

    private async Task ReadAllDisksAsync(ComputerView computer, ControlRequest request)
    {
        _nextStripUtc = DateTime.UtcNow.AddSeconds(10);
        try
        {
            var r = await computer.Channel.SendAsync(request, 15000);
            if (_stripOf != computer) return;
            if (r.KnownDisks is { } disks)
            {
                // The space of a NAS with its own user is known only from the last backup there.
                foreach (var d in disks.Where(d => d.TotalBytes == 0 && d.Kind == StorageKind.Network && d.Share is null))
                    if (LastSpace(computer, d.Root) is { } space) (d.TotalBytes, d.FreeBytes) = (space.TotalBytes, space.FreeBytes);
                Strip.Show(disks);
                AllDisks.Visibility = Visibility.Visible;
            }
            else if (!r.Ok) AllDisks.Visibility = Visibility.Collapsed; // an older service
        }
        catch (Exception) when (request.Command == "disks") { /* asked again in 10 seconds */ }
        catch (Exception ex) { ShowMessage(ex.Message); }
    }

    private static DiskSpace? LastSpace(ComputerView computer, string root) =>
        computer.History.OrderByDescending(h => h.StartedUtc).Select(h => h.Stats?.DestinationAfter)
            .FirstOrDefault(s => s is { TotalBytes: > 0 } && s.Root.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    private async Task ForgetDiskAsync(KnownDisk disk)
    {
        if (_stripOf is not { } computer) return;
        if (MessageBox.Show(this, Ui.F("DiskForgetAsk", disk.Root.TrimEnd('\\') + (disk.Label is null ? "" : " " + disk.Label)), "MaxaBackup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await ReadAllDisksAsync(computer, new ControlRequest { Command = "disk-forget", DiskKey = disk.Key });
    }

    private void ShowProblems(TaskRow row)
    {
        var problems = Problems.Of(row);
        // Without errors the places of the task may use most of the box (0.8.0).
        TargetsScroll.MaxWidth = problems is not null ? 400 : Math.Max(400, TaskDetails.ActualWidth - 230);
        var any = row.Computer.History.Any(h => h.JobId == row.Job.Id);
        ProblemsTitle.Text = problems is not null ? Loc.T("ProblemsTitle") : Loc.T(any ? "ProblemsNone" : "NoHistoryYet");
        ProblemsTitle.Foreground = problems is { } p ? (p.IsError ? Brushes.DarkRed : Brushes.DarkGoldenrod) : any ? Brushes.DarkGreen : Brushes.Gray;
        ProblemsText.Visibility = problems is null ? Visibility.Collapsed : Visibility.Visible;
        // Only when it changed: the place where the user is reading stays.
        var text = problems?.Text ?? "";
        if (ProblemsText.Text != text) { ProblemsText.Text = text; ProblemsText.ScrollToHome(); }
    }

    private async Task ReadOwnLoadAsync()
    {
        if (_readingLoad) return;
        _readingLoad = true;
        try { _localLoad = await Task.Run(_ownLoad.Read); }
        finally { _readingLoad = false; }
    }

    /// <summary>
    /// How full the disks are now. A disk that cannot be asked (a NAS with its own user, a disk that is not
    /// connected) shows what the last backup saw, with its time.
    /// </summary>
    private async Task ReadDisksAsync(TaskRow row, List<DiskView> disks)
    {
        _readingDisks = true;
        _nextDisksUtc = DateTime.UtcNow + TimeSpan.FromSeconds(row.Computer.Progress is null ? 30 : 10);
        try
        {
            await Task.WhenAll(disks.Select(async view =>
            {
                DiskSpace? disk = null;
                var channel = row.Computer.Channel;
                try
                {
                    var r = await channel.SendAsync(new ControlRequest { Command = "disk-info", Path = view.Path, JobId = row.Job.Id, TargetId = view.Target.Id }, 10000)
                        .WaitAsync(TimeSpan.FromSeconds(10)); // a NAS that is switched off answers after a long time
                    if (r.Ok) disk = r.Disks?.FirstOrDefault();
                }
                catch (TimeoutException) when (row.Computer.Online) { /* the last known below */ }
                catch (Exception) when (!channel.IsRemote)
                {
                    disk = await Task.Run(() => DiskSpaceReader.For(view.Path)); // this computer without its service
                }
                catch (Exception) { /* offline: the last known below */ }
                DateTime? asOf = null;
                if (disk is null)
                {
                    var last = row.Computer.History.Where(h => h.TargetId == view.Target.Id && (h.Stats?.DestinationAfter ?? h.Stats?.DestinationBefore) is not null)
                        .MaxBy(h => h.StartedUtc);
                    disk = last?.Stats!.DestinationAfter ?? last?.Stats!.DestinationBefore;
                    asOf = last?.FinishedUtc;
                }
                view.Show(disk, asOf);
            }));
        }
        finally { if (_disks.SequenceEqual(disks)) _readingDisks = false; }
    }

    private void EditTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TaskRow row) return;
        Select(row);
        OpenTask(row.Computer, row.Job, isNew: false);
    }

    private void EditSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is { } row) OpenTask(row.Computer, row.Job, isNew: false);
    }

    private void Duplicates_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is { } row) new DuplicatesWindow(this, row.Computer, row.Job).ShowDialog();
    }

    private async void PauseTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TaskRow row) return;
        var view = row.Computer;
        var resume = row.IsPaused;
        try
        {
            var r = await view.Channel.SendAsync(new ControlRequest { Command = resume ? "resume" : "pause", JobId = row.Job.Id });
            ShowMessage(r.Ok ? Ui.F(resume ? "ResumeDone" : "PauseDone", row.Job.Name)
                : r.Message.StartsWith("Unknown command", StringComparison.Ordinal) ? Ui.F("NeedsUpdate", view.Name) : r.Message);
        }
        catch (Exception ex)
        {
            ShowMessage((view.IsRemote ? Ui.F("RemoteDown", view.Name) : Loc.T("ServiceDown")) + " – " + ex.Message);
        }
        RefreshSoon(view, details: false);
    }

    private void TaskRow_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // The buttons in the row have their own actions.
        if (e.OriginalSource is DependencyObject d && FindParent<ButtonBase>(d) is not null) return;
        if ((sender as FrameworkElement)?.DataContext is not TaskRow row) return;
        OpenTask(row.Computer, row.Job, isNew: false);
    }

    private void OpenTask(ComputerView view, BackupJob job, bool isNew)
    {
        var window = new TaskWindow(this, view, job, isNew);
        window.ShowDialog();
        // The start screen keeps going meanwhile; after the window, read the computer again.
        RefreshSoon(view, details: window.Changed);
    }

    private async void RunTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TaskRow row) return;
        var view = row.Computer;
        try
        {
            var r = await view.Channel.SendAsync(new ControlRequest { Command = "run", JobId = row.Job.Id });
            ShowMessage(r.Ok ? $"{row.Job.Name}: {Loc.T("Queued")}" : r.Message);
        }
        catch (Exception ex)
        {
            ShowMessage((view.IsRemote ? Ui.F("RemoteDown", view.Name) : Loc.T("ServiceDown")) + " – " + ex.Message);
        }
        RefreshSoon(view, details: false);
    }

    /// <summary>The lists of tasks do not scroll on their own: the wheel scrolls the whole screen.</summary>
    private void Tasks_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - e.Delta / 3.0);
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var cur = d; cur is not null; cur = cur is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur))
            if (cur is T t) return t;
        return null;
    }

    // ---------- update of another computer (0.2.4) ----------

    /// <summary>The signed installer this installation keeps (Program Files\MaxaBackup\update), if any.</summary>
    private static readonly Lazy<(string Setup, UpdateSignature Signature, Version Version)?> LocalPackage =
        new(() => UpdatePackage.FindNewest(Path.Combine(AppContext.BaseDirectory, "update")));

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (ComputerOf(sender) is not { IsRemote: true } view || LocalPackage.Value is not { } package) return;
        var button = sender as Button;
        if (button is not null) button.IsEnabled = false;
        try
        {
            var status = await view.Channel.SendAsync(new ControlRequest { Command = "status" }, 4000);
            if (MessageBox.Show(this, Ui.F("ConfirmUpdate", view.Name, status.Version, package.Version),
                    "MaxaBackup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ShowMessage(Ui.F("UpdateSending", view.Name));
            var bytes = await File.ReadAllBytesAsync(package.Setup);
            var r = await view.Channel.SendAsync(new ControlRequest { Command = "update", UpdateFile = bytes, UpdateSignature = package.Signature }, 120_000);
            if (!r.Ok) { ShowMessage(r.Message); return; }
            view.UpdatingTo = package.Version;
            view.UpdateVisible = false;
            ShowMessage(Ui.F("UpdateStarted", view.Name, package.Version));
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
        finally
        {
            if (button is not null) button.IsEnabled = true;
        }
    }

    // ---------- language ----------

    /// <summary>The language of the window comes from this computer's settings, once.</summary>
    private void ApplyLanguageOnce(AppSettings? settings)
    {
        if (_languageSet || settings is null) return;
        _languageSet = true;
        _settingLanguage = true;
        LanguageBox.SelectedIndex = Math.Max(0, LanguageBox.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (string)i.Tag == settings.Language));
        _settingLanguage = false;
        // Only now the language of the program is known.
        if (_afterUpdate) ShowMessage(Ui.F("UpdateDone", "MaxaBackup", VersionText.Text.TrimStart('v')));
    }

    private async void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageBox.SelectedItem is not ComboBoxItem { Tag: string lang }) return;
        Loc.I.SetLanguage(lang);
        foreach (var c in _computers) { c.RebuildRows(); c.NextStatusUtc = default; } // the line of the service in the new language
        _nextStripUtc = default; // the disks too, in the new language
        ShowBottom();
        if (_settingLanguage) return;
        _languageSet = true;
        // A choice by hand is kept in this computer's settings.
        var local = _computers.FirstOrDefault(c => c.IsLocal);
        if (local?.Settings is null || local.Settings.Language == lang) return;
        var (ok, message) = await local.UpdateSettingsAsync(s => s.Language = lang);
        if (!ok) ShowMessage(message);
    }
}

/// <summary>The settings of a computer that are not per task: default check intervals and 7-Zip (0.2.7).</summary>
internal static class GeneralSettingsDialog
{
    public static bool Show(Window owner, ComputerView view)
    {
        var settings = view.Settings!;
        var window = Ui.Dialog(owner, Ui.F("GeneralTitle", view.Name), 480);
        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        panel.Children.Add(Ui.Header(Ui.F("GeneralTitle", view.Title)));
        panel.Children.Add(Ui.Text(Loc.T("GeneralIntro"), 0, true, Brushes.DimGray));

        var verify = new TextBox { Width = 80, HorizontalAlignment = HorizontalAlignment.Left, Text = settings.VerifyOldCopiesEveryDays.ToString(CultureInfo.InvariantCulture) };
        var restore = new TextBox { Width = 80, HorizontalAlignment = HorizontalAlignment.Left, Text = settings.RestoreTestEveryDays.ToString(CultureInfo.InvariantCulture) };
        var sevenZip = new TextBox { Text = settings.SevenZipPath ?? "" };
        var message = Ui.Text("", 4, true, Brushes.DarkRed);
        panel.Children.Add(Ui.Text(Loc.T("VerifyEvery"), 10));
        panel.Children.Add(verify);
        panel.Children.Add(Ui.Text(Loc.T("RestoreTestEvery")));
        panel.Children.Add(restore);
        panel.Children.Add(Ui.Text(Loc.T("ChecksZero"), 0, true, Brushes.Gray));
        panel.Children.Add(Ui.Text(Loc.T("SevenZip"), 8));
        panel.Children.Add(sevenZip);
        var mail = Ui.Button(Loc.T("MailButton"), (_, _) => MailDialog.Show(window, view));
        mail.HorizontalAlignment = HorizontalAlignment.Left;
        mail.Margin = new Thickness(0, 6, 0, 4);
        panel.Children.Add(mail);
        panel.Children.Add(message);

        var saved = false;
        Button? save = null;
        save = Ui.Button(Loc.T("SaveTask"), async (_, _) =>
        {
            if (!TryDays(verify.Text, out var v) || !TryDays(restore.Text, out var r))
            {
                message.Text = Loc.T("ErrChecksDays");
                return;
            }
            var path = sevenZip.Text.Trim();
            save!.IsEnabled = false;
            var (ok, text) = await view.UpdateSettingsAsync(s =>
            {
                s.VerifyOldCopiesEveryDays = v;
                s.RestoreTestEveryDays = r;
                s.SevenZipPath = path.Length == 0 ? null : path;
            });
            save.IsEnabled = true;
            if (!ok) { message.Text = text; return; }
            saved = true;
            window.Close();
        }, primary: true);
        var row = Ui.Row(save, Ui.Button(Loc.T("Cancel"), (_, _) => window.Close()));
        row.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(row);
        window.Content = panel;
        window.ShowDialog();
        return saved;
    }

    private static bool TryDays(string text, out int days) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out days) && days is >= 0 and <= 3650;
}

/// <summary>UTC from the files → local time on screen.</summary>
public sealed class LocalTimeConverter : IValueConverter
{
    public static LocalTimeConverter I { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DateTime d ? d.ToLocalTime() : value ?? "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
