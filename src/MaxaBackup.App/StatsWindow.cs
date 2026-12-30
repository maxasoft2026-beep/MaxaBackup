using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;

namespace MaxaBackup.App;

/// <summary>
/// Everything about one run (0.4.0): times by step, sizes, files, processor and memory of the
/// computer, the target disk, the biggest files and folders, and the earlier runs of the target.
/// Runs made by older versions show only what they recorded.
/// </summary>
public sealed class StatsWindow : Window
{
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66));
    private readonly StackPanel _root = new() { Margin = new Thickness(20, 14, 20, 20) };

    public StatsWindow(Window owner, TargetRunResult run, IEnumerable<TargetRunResult> history)
    {
        Owner = owner;
        Title = "MaxaBackup – " + Ui.F("StatsTitle", run.JobName);
        Width = 760;
        Height = 760;
        MinWidth = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 13;
        Background = Brushes.White;
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _root };
        Build(run, history.Where(h => h.TargetId == run.TargetId && h.Operation == run.Operation).ToList());
    }

    private void Build(TargetRunResult r, List<TargetRunResult> sameTarget)
    {
        var s = r.Stats;
        var took = r.FinishedUtc - r.StartedUtc;
        _root.Children.Add(Ui.Header($"{r.JobName} / {r.TargetName}"));
        if (s is null) _root.Children.Add(Ui.Text(Loc.T("StOld"), color: Brushes.DarkOrange));

        var grid = NewGrid();
        Row(grid, "StWhen", $"{r.StartedUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss} – {r.FinishedUtc.ToLocalTime():HH:mm:ss}");
        Row(grid, "StDuration", Fmt.Seconds(took.TotalSeconds));
        if (Trigger(r) is { } trigger) Row(grid, "StTrigger", trigger);
        Row(grid, "StResult", Loc.T($"RunStatus.{r.Status}"), StatusBrush(r.Status));
        if (s is { SourceFiles: > 0 } || s?.SourceBytes > 0)
            Row(grid, "StSource", Ui.F("StSourceValue", Fmt.Count(s!.SourceFiles), Fmt.Size(s.SourceBytes)));
        Row(grid, "StFiles", Ui.F("StFilesValue", Fmt.Count(r.FilesCopied), Fmt.Count(r.FilesUnchanged), Fmt.Count(r.FilesRemoved), Fmt.Count(r.SkippedFiles.Count)));
        if (r.ArchiveFile is not null)
        {
            var archive = r.ArchiveFile;
            if (s?.ArchiveBytes is { } size)
            {
                var original = r.BytesCopied > 0 ? r.BytesCopied : s.SourceBytes;
                archive += Environment.NewLine + (original > 0
                    ? Ui.F("StCompressionValue", Fmt.Size(original), Fmt.Size(size), 100.0 * size / original)
                    : Fmt.Size(size));
            }
            Row(grid, "StArchive", archive);
        }
        var seconds = Math.Max(1, took.TotalSeconds);
        if (r.BytesCopied > 0 || r.FilesCopied > 0)
            Row(grid, "StSpeed", Ui.F("StSpeedValue", Fmt.Size((long)(r.BytesCopied / seconds)), (r.FilesCopied / seconds).ToString("0.#", Loc.I.Culture)));
        if (s is not null && s.Cores > 0)
        {
            Row(grid, "StCpu", Ui.F("StCpuValue", s.TaskCpuAvg, s.TaskCpuMax, s.Cores, s.TaskCpuSeconds, s.MachineCpuAvg, s.MachineCpuMax));
            Row(grid, "StMemory", Ui.F("StMemoryValue", Fmt.Size(s.TaskMemoryMaxBytes), s.MachineMemoryLoadMax, Fmt.Size(s.MachineMemoryTotalBytes)));
            Row(grid, "StIo", $"{Fmt.Size(s.TaskReadBytes)} / {Fmt.Size(s.TaskWriteBytes)}");
        }
        if (s?.DestinationAfter is { } after)
        {
            var text = Fmt.Disk(after);
            if (s.DestinationBefore is { } before) text += Environment.NewLine + Ui.F("StDestValue", Fmt.Size(before.FreeBytes), Fmt.Size(after.FreeBytes), Fmt.Size(after.TotalBytes));
            var size = s.ArchiveBytes ?? r.BytesCopied;
            if (size > 0) text += Environment.NewLine + Ui.F("StDestFits", after.FreeBytes / size);
            Row(grid, "StDest", text);
        }
        _root.Children.Add(grid);

        if (s is { Phases.Count: > 0 }) AddPhases(s.Phases);
        if (s is { LargestFolders.Count: > 0 }) AddSizes("StLargestFolders", s.LargestFolders);
        if (s is { LargestFiles.Count: > 0 }) AddSizes("StLargestFiles", s.LargestFiles);
        if (sameTarget.Count > 1) AddHistory(r, sameTarget);

        if (r.Errors.Count + r.Warnings.Count + r.Messages.Count > 0)
        {
            var lines = r.Errors.Select(x => "✖ " + x).Concat(r.Warnings.Select(x => "⚠ " + x)).Concat(r.Messages);
            _root.Children.Add(new TextBox
            {
                Text = string.Join(Environment.NewLine, lines),
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 160,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0, 14, 0, 0),
                Foreground = Muted,
            });
        }
        var close = Ui.Button(Loc.T("Close"), (_, _) => Close());
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 14, 0, 0);
        _root.Children.Add(close);
    }

    /// <summary>"by the schedule", "by hand from LAPTOP" – from the statistics or, for older runs, the messages.</summary>
    internal static string? Trigger(TargetRunResult r)
    {
        var why = r.Stats?.TriggeredBy ?? r.Messages.FirstOrDefault(m => m.StartsWith("started by hand", StringComparison.Ordinal));
        if (why is null) return null;
        const string fromWord = "started by hand from ";
        if (why.StartsWith(fromWord, StringComparison.Ordinal)) return Ui.F("StByHandFrom", why[fromWord.Length..]);
        return why switch
        {
            "schedule" => Loc.T("StSchedule"),
            "disk connected" => Loc.T("StDiskConnected"),
            "started by hand" => Loc.T("StByHand"),
            "periodic check" or "restore test" => Loc.T("StPeriodic"),
            _ => why,
        };
    }

    private static Brush StatusBrush(RunStatus s) => s switch
    {
        RunStatus.Success => Brushes.DarkGreen,
        RunStatus.Warning => Brushes.DarkOrange,
        RunStatus.Error => Brushes.Firebrick,
        _ => Muted,
    };

    // ---------- pieces ----------

    private static Grid NewGrid()
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return g;
    }

    private static void Row(Grid g, string labelKey, string value, Brush? color = null)
    {
        var row = g.RowDefinitions.Count;
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = Loc.T(labelKey), Foreground = Muted, Margin = new Thickness(0, 3, 10, 3) };
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3), Foreground = color ?? Brushes.Black };
        Grid.SetRow(label, row);
        Grid.SetRow(text, row);
        Grid.SetColumn(text, 1);
        g.Children.Add(label);
        g.Children.Add(text);
    }

    /// <summary>A bar of <paramref name="fraction"/> of the width, with a text beside it.</summary>
    private static Grid Bar(double fraction, string text, Brush fill)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.002, fraction), GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.002, 1 - fraction), GridUnitType.Star) });
        var bar = new Border { Background = fill, Height = 14, CornerRadius = new CornerRadius(2), MinWidth = 2 };
        g.Children.Add(bar);
        var label = new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        g.Children.Add(label);
        return g;
    }

    private void AddSection(string key) => _root.Children.Add(Ui.Header(Loc.T(key), 16));

    private void AddPhases(List<PhaseTime> phases)
    {
        AddSection("StPhases");
        var total = Math.Max(0.1, phases.Sum(p => p.Seconds));
        var g = NewGrid();
        foreach (var p in phases)
        {
            var row = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = Loc.Has($"PhaseShort.{p.Phase}") ? Loc.T($"PhaseShort.{p.Phase}") : p.Phase.ToString();
            var label = new TextBlock { Text = name, Foreground = Muted, Margin = new Thickness(0, 2, 10, 2) };
            var bar = Bar(p.Seconds / total, $"{Fmt.Seconds(p.Seconds)} ({100 * p.Seconds / total:0} %)", (Brush)Application.Current.FindResource("Accent"));
            Grid.SetRow(label, row);
            Grid.SetRow(bar, row);
            Grid.SetColumn(bar, 1);
            g.Children.Add(label);
            g.Children.Add(bar);
        }
        _root.Children.Add(g);
    }

    private void AddSizes(string key, List<SizeItem> items)
    {
        AddSection(key);
        var max = Math.Max(1, items.Max(i => i.Bytes));
        foreach (var i in items)
        {
            var count = i.Files > 1 ? $" · {Fmt.Count(i.Files)}" : "";
            var path = i.Path.Replace('/', '\\');
            _root.Children.Add(new TextBlock { Text = path, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path, Margin = new Thickness(0, 4, 0, 0) });
            _root.Children.Add(Bar((double)i.Bytes / max * 0.75, Fmt.Size(i.Bytes) + count, new SolidColorBrush(Color.FromRgb(0x9C, 0xB8, 0xD9))));
        }
    }

    private void AddHistory(TargetRunResult current, List<TargetRunResult> runs)
    {
        AddSection("StHistory");
        _root.Children.Add(Ui.Text(Loc.T("StHistoryHint"), color: Muted));
        var list = runs.OrderByDescending(h => h.StartedUtc).Take(15).ToList();
        static long SizeOf(TargetRunResult h) => h.Stats?.ArchiveBytes ?? h.BytesCopied;
        var maxTime = Math.Max(1, list.Max(h => (h.FinishedUtc - h.StartedUtc).TotalSeconds));
        var maxSize = Math.Max(1, list.Max(SizeOf));
        var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var w in new[] { 130.0, 0, 0, 90 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w > 0 ? new GridLength(w) : new GridLength(1, GridUnitType.Star) });
        void Cell(UIElement e, int row, int col)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            g.Children.Add(e);
        }
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var heads = new[] { "StColWhen", "StColTime", "StColSize", "StColFiles" };
        for (var c = 0; c < heads.Length; c++)
            Cell(new TextBlock { Text = Loc.T(heads[c]), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 4) }, 0, c);
        var accent = (Brush)Application.Current.FindResource("Accent");
        var other = new SolidColorBrush(Color.FromRgb(0xB8, 0xC7, 0xD9));
        foreach (var h in list)
        {
            var row = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var me = ReferenceEquals(h, current) || (h.StartedUtc == current.StartedUtc && h.TargetId == current.TargetId);
            var fill = me ? accent : other;
            var time = (h.FinishedUtc - h.StartedUtc).TotalSeconds;
            Cell(new TextBlock
            {
                Text = h.StartedUtc.ToLocalTime().ToString("dd.MM HH:mm", CultureInfo.InvariantCulture) + (h.Status == RunStatus.Success ? "" : " " + Loc.T($"RunStatus.{h.Status}")[..1]),
                FontWeight = me ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = StatusBrush(h.Status) == Brushes.DarkGreen ? Brushes.Black : StatusBrush(h.Status),
                Margin = new Thickness(0, 2, 8, 2),
            }, row, 0);
            var timeBar = Bar(time / maxTime * 0.6, Fmt.Seconds(time), fill);
            timeBar.Margin = new Thickness(0, 2, 8, 2);
            Cell(timeBar, row, 1);
            var sizeBar = Bar((double)SizeOf(h) / maxSize * 0.6, Fmt.Size(SizeOf(h)), fill);
            sizeBar.Margin = new Thickness(0, 2, 8, 2);
            Cell(sizeBar, row, 2);
            Cell(new TextBlock { Text = Fmt.Count(h.FilesCopied), Margin = new Thickness(0, 2, 0, 2) }, row, 3);
        }
        _root.Children.Add(g);
    }
}
