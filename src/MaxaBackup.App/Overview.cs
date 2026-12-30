using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Remote;
using MaxaBackup.Core.Running;
using MaxaBackup.Core.Update;

namespace MaxaBackup.App;

/// <summary>Base for the objects the start screen binds to.</summary>
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One computer on the start screen (0.2.7): this one or a paired one, its tasks and what it is doing now.
/// The window asks every computer for its status every few seconds and for its tasks and history less often.
/// </summary>
public sealed class ComputerView : Observable
{
    public ComputerView(KnownComputer? computer, IControlChannel channel)
    {
        Computer = computer;
        Channel = channel;
        _title = computer is null ? $"{Loc.T("ThisComputer")} ({Environment.MachineName})" : $"{computer.Name} ({computer.Host})";
        _statusText = Loc.T("Connecting");
    }

    public KnownComputer? Computer { get; }
    public IControlChannel Channel { get; }
    public bool IsRemote => Computer is not null;
    public bool IsLocal => Computer is null;
    public string Name => Computer?.Name ?? Environment.MachineName;

    public ObservableCollection<TaskRow> Rows { get; } = new();

    /// <summary>The tasks and settings of this computer (null until its service answered).</summary>
    public AppSettings? Settings { get; private set; }
    public List<TargetRunResult> History { get; private set; } = new();
    public string Version { get; private set; } = "";

    // ---------- shown ----------

    private string _title;
    public string Title { get => _title; private set => Set(ref _title, value); }

    private string _statusText;
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    private Brush _statusBrush = Brushes.DimGray;
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }

    private bool _online;
    public bool Online { get => _online; private set => Set(ref _online, value); }

    private bool _noTasks;
    public bool NoTasks { get => _noTasks; private set => Set(ref _noTasks, value); }

    private bool _updateVisible;
    public bool UpdateVisible { get => _updateVisible; set => Set(ref _updateVisible, value); }

    private string _updateText = "";
    public string UpdateText { get => _updateText; set => Set(ref _updateText, value); }

    // The progress block under the tasks of this computer.
    private bool _progressVisible;
    public bool ProgressVisible { get => _progressVisible; private set => Set(ref _progressVisible, value); }
    private string _progressTitle = "", _progressPhase = "", _progressPercent = "", _progressDetails = "", _progressTime = "", _progressFile = "";
    public string ProgressTitle { get => _progressTitle; private set => Set(ref _progressTitle, value); }
    public string ProgressPhase { get => _progressPhase; private set => Set(ref _progressPhase, value); }
    public string ProgressPercent { get => _progressPercent; private set => Set(ref _progressPercent, value); }
    public string ProgressDetails { get => _progressDetails; private set => Set(ref _progressDetails, value); }
    public string ProgressTime { get => _progressTime; private set => Set(ref _progressTime, value); }
    public string ProgressFile { get => _progressFile; private set => Set(ref _progressFile, value); }
    private double _progressValue;
    public double ProgressValue { get => _progressValue; private set => Set(ref _progressValue, value); }
    private bool _progressUnknown;
    public bool ProgressUnknown { get => _progressUnknown; private set => Set(ref _progressUnknown, value); }

    private string _progressLeft = "";
    /// <summary>The time until the end of the run, or that it is paused (0.5.0).</summary>
    public string ProgressLeft { get => _progressLeft; private set => Set(ref _progressLeft, value); }
    private Brush _progressLeftBrush = Brushes.Black;
    public Brush ProgressLeftBrush { get => _progressLeftBrush; private set => Set(ref _progressLeftBrush, value); }

    // ---------- refresh ----------

    /// <summary>Processor and memory now (0.5.0); null when offline or from an older service.</summary>
    public MachineLoad? Load { get; private set; }

    private bool _healthVisible;
    private Brush _healthBrush = Brushes.Gray;
    /// <summary>The light of the disks (0.7.0): grey until the first check; hidden for a service that does not know it.</summary>
    public bool HealthVisible { get => _healthVisible; private set => Set(ref _healthVisible, value); }
    public Brush HealthBrush { get => _healthBrush; private set => Set(ref _healthBrush, value); }

    /// <summary>The time left of the running task; null when it is not known.</summary>
    public RunEstimate? Estimate { get; private set; }

    public ProgressInfo? Progress { get; private set; }
    public List<string> Waiting { get; private set; } = new();

    /// <summary>While an update runs: the version the computer should come back with.</summary>
    public Version? UpdatingTo { get; set; }

    public bool Busy { get; set; }
    public DateTime NextStatusUtc { get; set; }
    public DateTime NextDetailsUtc { get; set; }

    /// <summary>The answer to "status". Returns true when a run has just finished (the history should be read again).</summary>
    public bool ApplyStatus(ControlResponse r)
    {
        var finished = Progress is not null && r.Progress is null;
        Online = true;
        Version = r.Version;
        Progress = r.Progress;
        Load = r.Load;
        HealthVisible = UpdatePackage.ParseVersion(r.Version) >= new Version(0, 7, 0);
        HealthBrush = r.HealthLevel is { } level ? DisksWindow.Light(level) : Brushes.Gray;
        Waiting = r.Running.Where(x => x.StartsWith("Waiting:", StringComparison.Ordinal)).ToList();
        var running = r.Progress is null ? r.Running.Where(x => x.StartsWith("Running:", StringComparison.Ordinal)).ToList() : new List<string>();
        var text = (IsRemote ? Ui.F("RemoteOk", Name) : Loc.T("ServiceOk")) + $" · v{r.Version}";
        if (running.Count > 0) text += " · " + string.Join("; ", running);
        if (Waiting.Count > 0) text += " · " + Ui.F("WaitingCount", Waiting.Count);
        StatusText = text;
        StatusBrush = Brushes.DarkGreen;
        ShowProgress(r.Progress);
        return finished;
    }

    public void SetOffline(string? error)
    {
        Online = false;
        Progress = null;
        Load = null;
        HealthVisible = false;
        StatusText = (IsRemote ? Ui.F("RemoteDown", Name) : Loc.T("ServiceDown")) + (string.IsNullOrEmpty(error) || !IsRemote ? "" : " – " + error);
        StatusBrush = Brushes.DarkRed;
        ShowProgress(null);
        UpdateVisible = false;
    }

    public void SetDetails(AppSettings? settings, List<TargetRunResult>? history)
    {
        if (settings is not null) Settings = settings;
        if (history is not null) History = history;
        RebuildRows();
    }

    /// <summary>Redraws the task rows (also after a change of language).</summary>
    public void RebuildRows()
    {
        var jobs = Settings?.Jobs ?? new List<BackupJob>();
        for (var i = Rows.Count - 1; i >= 0; i--)
            if (jobs.All(j => j.Id != Rows[i].Job.Id)) Rows.RemoveAt(i);
        for (var i = 0; i < jobs.Count; i++)
        {
            var row = Rows.FirstOrDefault(r => r.Job.Id == jobs[i].Id);
            if (row is null) Rows.Insert(Math.Min(i, Rows.Count), row = new TaskRow(this, jobs[i]));
            else
            {
                row.Job = jobs[i];
                var at = Rows.IndexOf(row);
                if (at != i && i < Rows.Count) Rows.Move(at, i);
            }
            row.Update();
        }
        NoTasks = Settings is not null && jobs.Count == 0;
        Title = IsRemote ? $"{Computer!.Name} ({Computer.Host})" : $"{Loc.T("ThisComputer")} ({Environment.MachineName})";
    }

    private void ShowProgress(ProgressInfo? p)
    {
        Estimate = p is null ? null : RunEstimate.For(p, History, DateTime.UtcNow);
        foreach (var row in Rows) row.Update();
        ProgressVisible = p is not null;
        if (p is null) return;
        var now = p.PausedUtc ?? p.NowUtc ?? DateTime.UtcNow;
        ProgressTitle = $"{Loc.T($"Op.{p.Operation}")}: {p.JobName} / {p.TargetName}";
        ProgressPhase = Loc.T($"Phase.{p.Phase}");
        var fraction = p.Fraction;
        ProgressUnknown = fraction is null && p.PausedUtc is null;
        ProgressValue = (fraction ?? 0) * 100;
        ProgressPercent = fraction is { } f ? f.ToString("P0", Loc.I.Culture) : "";
        ProgressDetails = Fmt.Details(p);
        ProgressTime = Ui.F("ProgressElapsed", Fmt.Duration(now - p.StartedUtc));
        // Pauses are written with the clock of this computer, whatever the other one shows.
        if (p.PausedUtc is { } paused)
        {
            ProgressLeft = Ui.F("PausedSince", Fmt.When(DateTime.Now - ((p.NowUtc ?? DateTime.UtcNow) - paused)));
            ProgressLeftBrush = Brushes.DarkOrange;
        }
        else
        {
            ProgressLeft = Estimate switch
            {
                null => Loc.T("LeftUnknown"),
                { Left.TotalSeconds: < 2, WholeRun: true } => Loc.T("LeftSoon"),
                { WholeRun: true } e => Ui.F("LeftWhole", Fmt.Duration(e.Left), Fmt.When(DateTime.Now + e.Left)),
                { } e => Ui.F("LeftStep", Fmt.Duration(e.Left)),
            };
            ProgressLeftBrush = Estimate is null ? Brushes.DimGray : AccentText;
        }
        ProgressFile = p.Current ?? "";
    }

    private static readonly Brush AccentText = (Brush)System.Windows.Application.Current.FindResource("Accent");

    /// <summary>The "Update to vX" button: a remote computer with an older version than the signed installer kept here.</summary>
    public void ShowUpdate((string Setup, UpdateSignature Signature, Version Version)? package)
    {
        var remote = UpdatePackage.ParseVersion(Version);
        var show = IsRemote && Online && UpdatingTo is null && package is not null && remote is not null && package.Value.Version > remote;
        UpdateVisible = show;
        if (show) UpdateText = Ui.F("UpdateTo", package!.Value.Version);
    }

    /// <summary>
    /// Changes the settings of this computer: reads the newest copy from its service, applies the change
    /// and sends it back, so a change made meanwhile (another window, another task) is not lost.
    /// This computer without a running service: the file (the window runs as administrator).
    /// </summary>
    public async Task<(bool Ok, string Message)> UpdateSettingsAsync(Action<AppSettings> change)
    {
        AppSettings current;
        var useFile = false;
        try
        {
            var r = await Channel.SendAsync(new ControlRequest { Command = "get-settings" }, 15000);
            if (!r.Ok) return (false, r.Message);
            current = r.Settings ?? new AppSettings();
        }
        catch (Exception ex) when (IsLocal && ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            current = JsonStore.LoadOrNew<AppSettings>(AppPaths.SettingsFile);
            useFile = true;
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }

        change(current);
        if (useFile)
        {
            try
            {
                SecretProtector.ProtectNewSecrets(current);
                JsonStore.Save(AppPaths.SettingsFile, current);
                Settings = current;
                return (true, Loc.T("SavedNoService"));
            }
            catch (Exception ex)
            {
                return (false, Loc.T("SaveFailed") + " " + ex.Message);
            }
        }
        try
        {
            var r = await Channel.SendAsync(new ControlRequest { Command = "save-settings", Settings = current }, 15000);
            if (!r.Ok) return (false, r.Message);
            // The service encrypted the new passwords: take its copy, so no password stays in the window.
            var fresh = await Channel.SendAsync(new ControlRequest { Command = "get-settings" }, 15000);
            Settings = fresh.Ok && fresh.Settings is not null ? fresh.Settings : current;
            RebuildRows();
            return (true, Loc.T("Saved"));
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}

/// <summary>One task on the start screen.</summary>
public sealed class TaskRow : Observable
{
    public TaskRow(ComputerView computer, BackupJob job)
    {
        Computer = computer;
        Job = job;
    }

    public ComputerView Computer { get; }
    public BackupJob Job { get; set; }

    private string _name = "", _what = "", _where = "", _when = "", _last = "", _next = "", _now = "";
    public string Name { get => _name; private set => Set(ref _name, value); }
    public string What { get => _what; private set => Set(ref _what, value); }
    public string Where { get => _where; private set => Set(ref _where, value); }
    public string When { get => _when; private set => Set(ref _when, value); }
    public string Last { get => _last; private set => Set(ref _last, value); }
    public string Next { get => _next; private set => Set(ref _next, value); }
    public string Now { get => _now; private set => Set(ref _now, value); }

    private bool _onlyFlash;
    public bool OnlyFlash { get => _onlyFlash; private set => Set(ref _onlyFlash, value); }

    private Brush _lastBrush = Brushes.Gray;
    public Brush LastBrush { get => _lastBrush; private set => Set(ref _lastBrush, value); }

    private Brush _nameBrush = Brushes.Black;
    public Brush NameBrush { get => _nameBrush; private set => Set(ref _nameBrush, value); }

    private bool _canRun;
    public bool CanRun { get => _canRun; private set => Set(ref _canRun, value); }

    private bool _isSelected, _canPause;
    /// <summary>The task shown at the bottom of the window (one for all computers, 0.5.0).</summary>
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    /// <summary>It runs now, so it can be paused or go on.</summary>
    public bool CanPause { get => _canPause; private set => Set(ref _canPause, value); }
    public bool IsPaused { get; private set; }

    private string _pauseText = Loc.T("Pause");
    public string PauseText { get => _pauseText; private set => Set(ref _pauseText, value); }

    private Brush _nowBrush = Brushes.Black;
    public Brush NowBrush { get => _nowBrush; private set => Set(ref _nowBrush, value); }

    public void Update()
    {
        var job = Job;
        Name = job.Enabled ? job.Name : $"{job.Name} {Loc.T("TaskOff")}";
        NameBrush = job.Enabled ? Brushes.Black : Brushes.Gray;
        What = job.Sources.Count switch
        {
            0 => Loc.T("NoFolders"),
            1 => job.Sources[0],
            _ => $"{job.Sources[0]} (+{job.Sources.Count - 1})",
        };
        Where = job.Targets.Count == 0
            ? Loc.T("NoTargetsShort")
            : string.Join("\n", job.Targets.Select(t => $"{Fmt.MethodShort(t.Method)} → {t.Path}"));
        // Copies only on a memory stick (0.8.0). A place chosen before is known from its last backup.
        OnlyFlash = job.Targets.Count(t => t.Enabled) > 0 && job.Targets.Where(t => t.Enabled).All(t => t.OnFlash
            ?? Computer.History.Where(h => h.TargetId == t.Id && h.Stats?.DestinationAfter is not null).MaxBy(h => h.StartedUtc)?.Stats!.DestinationAfter!.Storage == Core.Running.StorageKind.Flash);
        When = job.Targets.Count == 0 ? "" : string.Join("\n", job.Targets.Select(t => Fmt.Schedule(t.Schedule)).Distinct());

        // Last backup of the task (any of its targets).
        var history = Computer.History;
        var last = history.Where(h => h.JobId == job.Id && h.Operation == "backup").MaxBy(h => h.StartedUtc);
        if (last is null) { Last = Loc.T("Never"); LastBrush = Brushes.Gray; }
        else
        {
            Last = $"{Fmt.When(last.StartedUtc.ToLocalTime())} – {Loc.T($"RunStatus.{last.Status}")}";
            LastBrush = last.Status switch
            {
                RunStatus.Success => Brushes.DarkGreen,
                RunStatus.Warning => Brushes.DarkGoldenrod,
                RunStatus.Error => Brushes.DarkRed,
                _ => Brushes.DimGray,
            };
        }

        // Next run: the earliest of its targets (only for an enabled task).
        var nowLocal = DateTime.Now;
        DateTime? next = null;
        if (job.Enabled)
            foreach (var t in job.Targets.Where(t => t.Enabled))
            {
                var lastRun = history.Where(h => h.TargetId == t.Id && h.Operation == "backup" && h.Status != RunStatus.Skipped)
                                  .Select(h => (DateTime?)h.StartedUtc).Max() ?? t.CreatedUtc;
                var n = Core.Running.ScheduleCalculator.NextOccurrence(t.Schedule, lastRun.ToLocalTime(), nowLocal);
                if (n is not null && (next is null || n < next)) next = n;
            }
        Next = next is null ? (job.Targets.Any(t => t.Schedule.Kind == ScheduleKind.OnDriveConnected) ? Loc.T("Sched.OnDriveConnected") : "—") : Fmt.When(next.Value);

        // Now: running or waiting.
        var p = Computer.Progress;
        var runs = p is not null && (p.JobId == job.Id || (p.JobId is null && p.JobName == job.Name));
        if (runs)
        {
            var phase = Loc.T($"Phase.{p!.Phase}");
            Now = p.Fraction is { } f ? $"{f.ToString("P0", Loc.I.Culture)} · {phase}" : phase;
            if (p.PausedUtc is not null) Now = $"{Loc.T("Paused")} · {Now}";
            else if (Computer.Estimate is { WholeRun: true } e) Now += "\n" + Ui.F("LeftShort", Fmt.Duration(e.Left));
        }
        else Now = "";
        IsPaused = runs && p!.PausedUtc is not null;
        CanPause = runs && Computer.Online;
        PauseText = Loc.T(IsPaused ? "Resume" : "Pause");
        NowBrush = IsPaused ? Brushes.DarkOrange : (Brush)System.Windows.Application.Current.FindResource("Accent");
        CanRun = Computer.Online && !runs && job.Targets.Any(t => t.Enabled);
    }
}

/// <summary>A disk with copies of the selected task, at the bottom of the window (0.5.0).</summary>
public sealed class DiskView : Observable
{
    public DiskView(BackupTarget target)
    {
        Target = target;
        _info = Loc.T("DiskMeasuring");
    }

    public BackupTarget Target { get; }
    public string Path => Target.Path;

    private double? _used;
    public double? Used { get => _used; private set => Set(ref _used, value); }
    private string _name = "", _info;
    public string Name { get => _name; private set => Set(ref _name, value); }
    public string Info { get => _info; private set => Set(ref _info, value); }

    /// <param name="asOf">Not measured now but in the last backup, at this time.</param>
    public void Show(DiskSpace? disk, DateTime? asOf)
    {
        Used = disk?.UsedFraction * 100;
        Name = disk is null ? System.IO.Path.GetPathRoot(Path)?.TrimEnd('\\') is { Length: > 0 } root ? root : Path
            : disk.Root.TrimEnd('\\') + (string.IsNullOrEmpty(disk.Label) ? "" : " " + disk.Label);
        Info = disk is null ? Loc.T("DiskUnknownShort")
            : Ui.F("DiskFreeOf", Fmt.Size(disk.FreeBytes), Fmt.Size(disk.TotalBytes))
              + (asOf is { } at ? "\n" + Ui.F("DiskAsOf", Fmt.When(at.ToLocalTime())) : "");
    }
}

/// <summary>Texts and numbers for the screen.</summary>
public static class Fmt
{
    public static string Size(long bytes)
    {
        string[] units = Loc.I.Language switch
        {
            "bg" or "ru" => new[] { "Б", "КБ", "МБ", "ГБ", "ТБ" },
            "fr" => new[] { "o", "Ko", "Mo", "Go", "To" },
            _ => new[] { "B", "KB", "MB", "GB", "TB" },
        };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return (unit == 0 ? value.ToString("N0", Loc.I.Culture) : value.ToString(value < 10 ? "N1" : "N0", Loc.I.Culture)) + " " + units[unit];
    }

    /// <summary>"E:\ Arhivi (disk): 931 GB, free 512 GB (45 % used)" (0.4.0).</summary>
    public static string Disk(Core.Running.DiskSpace d)
    {
        // "E: Arhivi (disk)", "\\nas\share (network)"
        var name = d.Root.TrimEnd('\\');
        if (!string.IsNullOrEmpty(d.Label)) name += " " + d.Label;
        if (d.DriveType is { } type && Loc.Has($"DiskType.{type}")) name += $" ({Loc.T($"DiskType.{type}")})";
        return Ui.F("DiskLine", name, Size(d.TotalBytes), Size(d.FreeBytes), d.UsedFraction * 100);
    }

    /// <summary>Short times in seconds ("0,4 s", "12 s"), longer ones as Duration.</summary>
    public static string Seconds(double seconds) =>
        seconds >= 60 ? Duration(TimeSpan.FromSeconds(seconds))
        : seconds.ToString(seconds < 10 ? "0.#" : "0", Loc.I.Culture) + Loc.I.Language switch
            { "bg" => " сек", "ru" => " с", "el" => " δευτ.", "tr" => " sn", "id" => " dtk", "ja" or "zh-CN" => " 秒", "ko" => "초", _ => " s" };

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    public static string Count(int n) => n.ToString("N0", Loc.I.Culture);

    /// <summary>"today 02:00", "tomorrow 02:00", "05.12 14:30".</summary>
    public static string When(DateTime local)
    {
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        var days = (local.Date - DateTime.Today).Days;
        return days switch
        {
            0 => Ui.F("Today", time),
            1 => Ui.F("Tomorrow", time),
            -1 => Ui.F("Yesterday", time),
            _ => local.ToString(DayMonth(), Loc.I.Culture) + " " + time,
        };
    }

    /// <summary>Day and month in the order of the language, without the year: "dd/MM", "d.MM", "MM/dd".</summary>
    private static string DayMonth() =>
        System.Text.RegularExpressions.Regex.Match(Loc.I.Culture.DateTimeFormat.ShortDatePattern, @"d+\W+M+|M+\W+d+") is { Success: true } m ? m.Value : "dd.MM";

    public static string Schedule(Schedule s) => s.Kind switch
    {
        ScheduleKind.Interval => Ui.F("Sched.Interval", s.IntervalMinutes),
        ScheduleKind.Daily => Ui.F("Sched.Daily", s.Time),
        ScheduleKind.Weekly => Ui.F("Sched.Weekly",
            string.Join(", ", s.Days.OrderBy(d => ((int)d + 6) % 7).Select(d => Loc.I.Culture.DateTimeFormat.GetAbbreviatedDayName(d))), s.Time),
        ScheduleKind.OnDriveConnected => Loc.T("Sched.OnDriveConnected"),
        _ => Loc.T("Sched.Manual"),
    };

    public static string MethodShort(BackupMethod m) => Loc.T($"Method.{m}");

    /// <summary>"file 3 of 10 · 1.2 GB of 3.4 GB" for the progress block.</summary>
    public static string Details(ProgressInfo p) => p.Phase switch
    {
        Core.Running.ProgressPhase.Starting => "",
        Core.Running.ProgressPhase.Scanning => Ui.F("ProgressFound", Count(p.FilesDone), Size(p.BytesDone)),
        Core.Running.ProgressPhase.Copying or Core.Running.ProgressPhase.Reading when p.FilesTotal == 0 => Loc.T("ProgressNothing"),
        _ when p.FilesTotal > 0 && p.BytesTotal > 0 => Ui.F("ProgressFiles", Count(Math.Min(p.FilesDone + 1, p.FilesTotal)), Count(p.FilesTotal))
                                                     + " · " + Ui.F("ProgressBytes", Size(p.BytesDone), Size(p.BytesTotal)),
        _ when p.FilesTotal > 0 => Ui.F("ProgressFiles", Count(Math.Min(p.FilesDone, p.FilesTotal)), Count(p.FilesTotal)),
        _ when p.BytesTotal > 0 => Ui.F("ProgressBytes", Size(p.BytesDone), Size(p.BytesTotal)),
        _ => "",
    };
}

/// <summary>A schedule as a short text ("daily 02:00") for the lists.</summary>
public sealed class ScheduleTextConverter : System.Windows.Data.IValueConverter
{
    public static ScheduleTextConverter I { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Schedule s ? Fmt.Schedule(s) : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}