using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MaxaBackup.Core.Destinations;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;
using Microsoft.Win32;

namespace MaxaBackup.App;

/// <summary>
/// Adds or changes one target in three steps: where, how, when.
/// Works on a copy: the task changes only when the user presses the last button.
/// </summary>
public partial class TargetDialog : Window
{
    private readonly BackupTarget _t;
    private readonly bool _isNew;
    private readonly IControlChannel _channel;
    private int _step;

    /// <summary>The edited copy; valid when ShowDialog() returned true.</summary>
    public BackupTarget Result => _t;

    /// <param name="channel">The managed computer: folders and disk serials are read there.</param>
    public TargetDialog(BackupTarget target, bool isNew, IControlChannel channel)
    {
        InitializeComponent();
        _t = JsonSerializer.Deserialize<BackupTarget>(JsonSerializer.Serialize(target, JsonStore.Options), JsonStore.Options)!;
        _isNew = isNew;
        _channel = channel;
        Title = "MaxaBackup – " + Loc.T(isNew ? "AddTarget" : "EditTarget");
        ScheduleBox.ItemsSource = Enum.GetValues<ScheduleKind>();
        BuildDayBoxes();
        Load();
        ShowStep(0);
    }

    // ---------- copy between the target and the controls ----------

    private void Load()
    {
        (_t.Kind switch
        {
            DestinationKind.ExternalDrive => KindExternal,
            DestinationKind.NetworkShare => KindNas,
            DestinationKind.GoogleDrive => KindGoogle,
            _ => KindLocal,
        }).IsChecked = true;
        PathBox.Text = _t.Path;
        NasUserBox.Text = _t.NetworkUser ?? "";
        SerialBox.Text = _t.VolumeSerial ?? "";
        NasPasswordHint.Visibility = Show(!string.IsNullOrEmpty(_t.NetworkPasswordProtected) || !string.IsNullOrEmpty(_t.NetworkPasswordNew));

        (_t.Method switch
        {
            BackupMethod.FullArchive => MethodFull,
            BackupMethod.IncrementalArchive => MethodIncr,
            BackupMethod.DifferentialArchive => MethodDiff,
            _ => MethodMirror,
        }).IsChecked = true;
        VersionsBox.Text = _t.VersionsToKeep.ToString(CultureInfo.InvariantCulture);
        DeletedDaysBox.Text = _t.DeletedRetentionDays.ToString(CultureInfo.InvariantCulture);
        FullEveryBox.Text = _t.FullEveryDays.ToString(CultureInfo.InvariantCulture);
        CompressionBox.Text = _t.CompressionLevel.ToString(CultureInfo.InvariantCulture);
        ArchivePasswordHint.Visibility = Show(!string.IsNullOrEmpty(_t.ArchivePasswordProtected) || !string.IsNullOrEmpty(_t.ArchivePasswordNew));
        SnapshotBox.IsChecked = _t.UseSnapshot;

        ScheduleBox.SelectedItem = _t.Schedule.Kind;
        IntervalBox.Text = _t.Schedule.IntervalMinutes.ToString(CultureInfo.InvariantCulture);
        TimeBox.Text = _t.Schedule.Time;
        foreach (var box in DaysBoxes.Children.OfType<CheckBox>())
            box.IsChecked = _t.Schedule.Days.Contains((DayOfWeek)box.Tag);
        NameBox.Text = _isNew ? "" : _t.Name;
        UpdateVisibility();
    }

    private DestinationKind Kind =>
        KindExternal.IsChecked == true ? DestinationKind.ExternalDrive
        : KindNas.IsChecked == true ? DestinationKind.NetworkShare
        : KindGoogle.IsChecked == true ? DestinationKind.GoogleDrive
        : DestinationKind.LocalFolder;

    private BackupMethod Method =>
        MethodFull.IsChecked == true ? BackupMethod.FullArchive
        : MethodIncr.IsChecked == true ? BackupMethod.IncrementalArchive
        : MethodDiff.IsChecked == true ? BackupMethod.DifferentialArchive
        : BackupMethod.Mirror;

    private ScheduleKind ScheduleKind => ScheduleBox.SelectedItem is ScheduleKind k ? k : ScheduleKind.Manual;

    /// <summary>Checks one step and writes it to the copy. Returns an error text or null.</summary>
    private string? Commit(int step)
    {
        switch (step)
        {
            case 0:
            {
                var path = PathBox.Text.Trim();
                if (path.Length == 0) return Loc.T("ErrNoFolder");
                if (Kind == DestinationKind.NetworkShare && !path.StartsWith(@"\\", StringComparison.Ordinal)) return Loc.T("ErrNasPath");
                if (Kind != DestinationKind.NetworkShare && !Path.IsPathFullyQualified(path)) return Loc.T("ErrFullPath");
                _t.Kind = Kind;
                _t.Path = path;
                _t.NetworkUser = Kind == DestinationKind.NetworkShare && NasUserBox.Text.Trim().Length > 0 ? NasUserBox.Text.Trim() : null;
                // Encrypted by the service of the managed computer (DPAPI keys belong to that computer).
                if (NasPasswordBox.Password.Length > 0) _t.NetworkPasswordNew = NasPasswordBox.Password;
                _t.VolumeSerial = Kind == DestinationKind.ExternalDrive && SerialBox.Text.Trim().Length > 0 ? SerialBox.Text.Trim() : null;
                return null;
            }
            case 1:
            {
                if (!TryInt(VersionsBox.Text, 1, 1000, out var versions)) return Loc.T("ErrVersions");
                if (!TryInt(DeletedDaysBox.Text, 0, 3650, out var deleted)) return Loc.T("ErrDays");
                if (!TryInt(FullEveryBox.Text, 1, 365, out var fullEvery)) return Loc.T("ErrDays");
                if (!TryInt(CompressionBox.Text, 0, 9, out var level)) return Loc.T("ErrCompression");
                _t.Method = Method;
                _t.VersionsToKeep = versions;
                _t.DeletedRetentionDays = deleted;
                _t.FullEveryDays = fullEvery;
                _t.CompressionLevel = level;
                if (ArchivePasswordBox.Password.Length > 0) _t.ArchivePasswordNew = ArchivePasswordBox.Password;
                _t.UseSnapshot = SnapshotBox.IsChecked == true;
                return null;
            }
            default:
            {
                var kind = ScheduleKind;
                if (kind == ScheduleKind.Interval && !TryInt(IntervalBox.Text, 1, 100000, out _)) return Loc.T("ErrInterval");
                if (kind is ScheduleKind.Daily or ScheduleKind.Weekly &&
                    !TimeSpan.TryParseExact(TimeBox.Text.Trim(), @"h\:mm", CultureInfo.InvariantCulture, out _)) return Loc.T("ErrTime");
                var days = DaysBoxes.Children.OfType<CheckBox>().Where(b => b.IsChecked == true).Select(b => (DayOfWeek)b.Tag).ToList();
                if (kind == ScheduleKind.Weekly && days.Count == 0) return Loc.T("ErrDaysOfWeek");
                _t.Schedule.Kind = kind;
                if (TryInt(IntervalBox.Text, 1, 100000, out var minutes)) _t.Schedule.IntervalMinutes = minutes;
                if (kind is ScheduleKind.Daily or ScheduleKind.Weekly) _t.Schedule.Time = TimeBox.Text.Trim();
                _t.Schedule.Days = days;
                var name = NameBox.Text.Trim();
                _t.Name = name.Length > 0 ? name : $"{Loc.T($"BackupMethod.{_t.Method}")} → {_t.Path}";
                return null;
            }
        }
    }

    private static bool TryInt(string text, int min, int max, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;

    // ---------- steps ----------

    private void ShowStep(int step)
    {
        _step = step;
        PageWhere.Visibility = Show(step == 0);
        PageHow.Visibility = Show(step == 1);
        PageWhen.Visibility = Show(step == 2);
        var buttons = new[] { Step1Button, Step2Button, Step3Button };
        for (var i = 0; i < buttons.Length; i++)
        {
            var current = i == step;
            buttons[i].Background = current ? (System.Windows.Media.Brush)FindResource("Accent") : System.Windows.Media.Brushes.White;
            buttons[i].Foreground = current ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.DimGray;
            buttons[i].FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
        }
        BackButton.Visibility = Show(step > 0);
        NextButton.Visibility = Show(step < 2);
        // Changing an existing target: it can be saved from any step.
        OkButton.Visibility = Show(step == 2 || !_isNew);
        ErrorText.Text = "";
    }

    private bool TryLeave(int step)
    {
        var error = Commit(step);
        ErrorText.Text = error ?? "";
        return error is null;
    }

    private StorageKind? _storage;
    private string _storageOf = "", _flashSaid = "";

    /// <summary>
    /// A memory stick is not forbidden, but it is said once, when it is chosen (0.8.0). False: the user wants another place.
    /// </summary>
    private async Task<bool> FlashAcceptedAsync()
    {
        var path = PathBox.Text.Trim();
        if (_storageOf != path) await ShowDiskAsync();
        if (_storageOf != path || _storage is null) return true; // not known (an older service, a disk that is away)
        var before = _t.OnFlash == true && string.Equals(_t.Path, path, StringComparison.OrdinalIgnoreCase);
        var flash = _storage == StorageKind.Flash;
        if (flash && !before && !string.Equals(_flashSaid, path, StringComparison.OrdinalIgnoreCase))
        {
            var ask = Ui.Dialog(this, Loc.T("FlashTitle"), 470);
            var go = false;
            var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
            panel.Children.Add(Ui.Text(Loc.T("FlashWarning"), 0));
            var other = Ui.Button(Loc.T("FlashOther"), (_, _) => ask.Close(), primary: true);
            other.IsDefault = other.IsCancel = true;
            var row = Ui.Row(other, Ui.Button(Loc.T("FlashGo"), (_, _) => { go = true; ask.Close(); }));
            row.Margin = new Thickness(0, 14, 0, 0);
            panel.Children.Add(row);
            ask.Content = panel;
            ask.ShowDialog();
            if (!go) { ShowStep(0); return false; }
            _flashSaid = path;
        }
        _t.OnFlash = flash;
        return true;
    }

    private async void Step_Click(object sender, RoutedEventArgs e)
    {
        var to = int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        if (to == _step) return;
        // Forward only through checked steps; backwards always.
        for (var s = _step; s < to; s++)
        {
            var error = Commit(s);
            if (error is null) continue;
            ShowStep(s);
            ErrorText.Text = error;
            return;
        }
        if (_step == 0 && !await FlashAcceptedAsync()) return;
        ShowStep(to);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ShowStep(Math.Max(0, _step - 1));

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        var step = _step;
        if (!TryLeave(step) || (step == 0 && !await FlashAcceptedAsync()) || _step != step) return;
        ShowStep(step + 1);
    }

    private async void Ok_Click(object sender, RoutedEventArgs e)
    {
        for (var s = 0; s < 3; s++)
        {
            var error = Commit(s);
            if (error is null) continue;
            ShowStep(s);
            ErrorText.Text = error;
            return;
        }
        if (!await FlashAcceptedAsync() || !IsVisible) return;
        DialogResult = true;
    }

    // ---------- controls ----------

    private static Visibility Show(bool v) => v ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateVisibility()
    {
        if (!IsInitialized) return;
        var kind = Kind;
        NasPanel.Visibility = Show(kind == DestinationKind.NetworkShare);
        ExternalPanel.Visibility = Show(kind == DestinationKind.ExternalDrive);
        BrowseButton.Visibility = Show(kind != DestinationKind.NetworkShare);

        var method = Method;
        MirrorPanel.Visibility = Show(method == BackupMethod.Mirror);
        ArchivePanel.Visibility = Show(method != BackupMethod.Mirror);
        FullEveryPanel.Visibility = Show(method is BackupMethod.IncrementalArchive or BackupMethod.DifferentialArchive);
        VersionsLabel.Text = Loc.T(method == BackupMethod.Mirror ? "VersionsMirror" : "VersionsArchive");

        var schedule = ScheduleKind;
        IntervalPanel.Visibility = Show(schedule == ScheduleKind.Interval);
        TimePanel.Visibility = Show(schedule is ScheduleKind.Daily or ScheduleKind.Weekly);
        DaysPanel.Visibility = Show(schedule == ScheduleKind.Weekly);
        DriveHint.Visibility = Show(schedule == ScheduleKind.OnDriveConnected && kind != DestinationKind.ExternalDrive);
    }

    private void Kind_Checked(object sender, RoutedEventArgs e) => UpdateVisibility();
    private void Method_Checked(object sender, RoutedEventArgs e) => UpdateVisibility();
    private void Schedule_Changed(object sender, SelectionChangedEventArgs e) => UpdateVisibility();

    private void BuildDayBoxes()
    {
        var culture = Loc.I.Culture;
        var first = culture.DateTimeFormat.FirstDayOfWeek;
        for (var i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)first + i) % 7);
            DaysBoxes.Children.Add(new CheckBox
            {
                Content = culture.DateTimeFormat.GetAbbreviatedDayName(day),
                Tag = day,
                Margin = new Thickness(0, 0, 12, 0),
            });
        }
    }

    // ---------- size of the disk (0.4.0) ----------

    /// <summary>Size of the task's folders, when known: shows how many copies fit.</summary>
    public long? TaskBytes { get; init; }

    private System.Windows.Threading.DispatcherTimer? _diskTimer;
    private int _diskRequest;

    private void PathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Asked half a second after the last key, not on every letter.
        _diskTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _diskTimer.Stop();
        _diskTimer.Tick -= DiskTimer_Tick;
        _diskTimer.Tick += DiskTimer_Tick;
        _diskTimer.Start();
    }

    private async void DiskTimer_Tick(object? sender, EventArgs e)
    {
        _diskTimer?.Stop();
        await ShowDiskAsync();
    }

    private async Task ShowDiskAsync()
    {
        var request = ++_diskRequest;
        var path = PathBox.Text.Trim();
        // A folder on an external disk may be given without a letter ("Backup"): no disk to show.
        if (path.Length == 0 || !(path.StartsWith(@"\\", StringComparison.Ordinal) || Path.IsPathFullyQualified(path)))
        {
            DiskPanel.Visibility = Visibility.Collapsed;
            return;
        }
        DiskSpace? disk = null;
        try
        {
            var r = await _channel.SendAsync(new ControlRequest { Command = "disk-info", Path = path }, 10000);
            if (r.Ok) disk = r.Disks?.FirstOrDefault();
            else if (r.Message.StartsWith("Unknown command", StringComparison.Ordinal)) { if (request == _diskRequest) DiskPanel.Visibility = Visibility.Collapsed; return; }
        }
        catch (Exception) when (!_channel.IsRemote)
        {
            disk = await Task.Run(() => DiskSpaceReader.For(path)); // this computer without its service
        }
        catch (Exception) { }
        if (request != _diskRequest) return;
        _storageOf = path;
        _storage = disk?.Storage;
        ExternalAdvice.Visibility = Show(_storage == StorageKind.External);
        DiskPanel.Visibility = Visibility.Visible;
        if (disk is null)
        {
            DiskText.Text = Loc.T("DiskUnknown");
            DiskBar.Visibility = Visibility.Collapsed;
            DiskFitText.Text = "";
            return;
        }
        DiskText.Text = Fmt.Disk(disk);
        DiskBar.Visibility = Visibility.Visible;
        DiskBar.Value = disk.UsedFraction;
        DiskBar.Foreground = disk.UsedFraction > 0.9 ? System.Windows.Media.Brushes.Firebrick
            : disk.UsedFraction > 0.75 ? System.Windows.Media.Brushes.DarkOrange : (System.Windows.Media.Brush)FindResource("Accent");
        DiskFitText.Text = TaskBytes is > 0 and { } bytes ? Ui.F("DiskFits", Fmt.Size(bytes), disk.FreeBytes / bytes) : "";
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picked = RemoteFolderDialog.Pick(this, _channel, PathBox.Text.Trim());
        if (picked is not null) PathBox.Text = picked;
    }

    private async void DetectSerial_Click(object sender, RoutedEventArgs e)
    {
        var root = Path.GetPathRoot(PathBox.Text.Trim());
        if (string.IsNullOrEmpty(root)) { ErrorText.Text = Loc.T("ErrNoFolder"); return; }
        if (!_channel.IsRemote)
        {
            SerialBox.Text = VolumeInfo.GetSerial(root) ?? "";
            return;
        }
        try
        {
            // The disk is plugged into the managed computer: its service reads the serial.
            var r = await _channel.SendAsync(new ControlRequest { Command = "volume-serial", Path = root });
            if (r.Ok) SerialBox.Text = r.VolumeSerial ?? "";
            else ErrorText.Text = r.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
    }
}
