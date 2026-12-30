using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MaxaBackup.Core.Remote;
using MaxaBackup.Core.Running;

namespace MaxaBackup.App;

/// <summary>Small helpers for the dialogs built in code.</summary>
internal static class Ui
{
    public static TextBlock Text(string text, double top = 0, bool wrap = true, Brush? color = null) => new()
    {
        Text = text,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        Margin = new Thickness(0, top, 0, 4),
        Foreground = color ?? new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44)),
    };

    public static TextBlock Header(string text, double top = 0) => new()
    {
        Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 6),
    };

    public static Button Button(string text, RoutedEventHandler click, bool primary = false)
    {
        var b = new Button { Content = text };
        if (primary) b.Style = (Style)Application.Current.FindResource("Primary");
        b.Click += click;
        return b;
    }

    public static StackPanel Row(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static Window Dialog(Window owner, string title, double width) => new()
    {
        Title = "MaxaBackup – " + title,
        Owner = owner,
        Width = width,
        SizeToContent = SizeToContent.Height,
        ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        FontSize = 13,
        Background = Brushes.White,
        ShowInTaskbar = false,
    };

    public static string F(string key, params object[] args) => string.Format(Loc.I.Culture, Loc.T(key), args);
}

/// <summary>Folder picker for a remote computer: the folders come from the service there.</summary>
public sealed class RemoteFolderDialog
{
    private readonly IControlChannel _channel;
    private readonly Window _window;
    private readonly TextBox _pathBox = new();
    private readonly ListBox _list = new() { Height = 300 };
    private readonly TextBlock _error = Ui.Text("", color: Brushes.DarkRed);
    private readonly Button _newFolder;
    private readonly TextBlock _diskText = Ui.Text("", 6);
    private readonly ProgressBar _diskBar = new() { Height = 8, Maximum = 1, Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private List<Core.Running.DiskSpace>? _disks;
    private string? _current;

    /// <summary>A line of the list: a disk with its size, or a folder by its name (0.4.0).</summary>
    private sealed record FolderItem(string Path, string Text)
    {
        public override string ToString() => Text;
    }

    public string? Result { get; private set; }

    public RemoteFolderDialog(Window owner, IControlChannel channel, string? start)
    {
        _channel = channel;
        _window = Ui.Dialog(owner, Ui.F("ChooseFolderOn", channel.DisplayName), 560);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(Ui.Header(Ui.F("ChooseFolderOn", channel.DisplayName)));
        var pathRow = new DockPanel();
        var go = Ui.Button(Loc.T("Go"), async (_, _) => await OpenAsync(_pathBox.Text));
        var up = Ui.Button(Loc.T("Up"), async (_, _) => await OpenAsync(Parent(_current)));
        go.Margin = new Thickness(8, 2, 0, 8);
        up.Margin = new Thickness(8, 2, 0, 8);
        DockPanel.SetDock(up, Dock.Right);
        DockPanel.SetDock(go, Dock.Right);
        pathRow.Children.Add(up);
        pathRow.Children.Add(go);
        pathRow.Children.Add(_pathBox);
        _pathBox.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await OpenAsync(_pathBox.Text); };
        root.Children.Add(pathRow);
        _list.MouseDoubleClick += async (_, _) => { if (_list.SelectedItem is FolderItem s) await OpenAsync(s.Path); };
        _list.KeyDown += async (_, e) => { if (e.Key == Key.Enter && _list.SelectedItem is FolderItem s) await OpenAsync(s.Path); };
        root.Children.Add(_list);
        // The disk of the open folder: size and free space (0.4.0).
        root.Children.Add(_diskText);
        root.Children.Add(_diskBar);
        root.Children.Add(_error);
        // "New folder…" makes a folder inside the open one (0.2.5); the service of that computer creates it.
        _newFolder = Ui.Button(Loc.T("NewFolder"), async (_, _) => await NewFolderAsync());
        _newFolder.IsEnabled = false;
        var buttons = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(_newFolder, Dock.Left);
        buttons.Children.Add(_newFolder);
        var right = Ui.Row(
            Ui.Button(Loc.T("Choose"), (_, _) => Choose(), primary: true),
            Ui.Button(Loc.T("Cancel"), (_, _) => _window.DialogResult = false));
        right.HorizontalAlignment = HorizontalAlignment.Right;
        right.Margin = new Thickness(0);
        buttons.Children.Add(right);
        root.Children.Add(buttons);
        _window.Content = root;
        _window.Loaded += async (_, _) => await OpenAsync(string.IsNullOrWhiteSpace(start) ? null : start);
    }

    public bool ShowDialog() => _window.ShowDialog() == true;

    private void Choose()
    {
        var chosen = (_list.SelectedItem as FolderItem)?.Path ?? _current ?? _pathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(chosen)) return;
        Result = chosen;
        _window.DialogResult = true;
    }

    private static string? Parent(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var parent = System.IO.Path.GetDirectoryName(path.TrimEnd('\\'));
        return string.IsNullOrEmpty(parent) ? null : parent;
    }

    private async Task OpenAsync(string? path)
    {
        _error.Text = "";
        try
        {
            var r = await _channel.SendAsync(new ControlRequest { Command = "list-dir", Path = string.IsNullOrWhiteSpace(path) ? null : path.Trim() }, 15000);
            if (!r.Ok) { _error.Text = r.Message; return; }
            _current = r.Path;
            _pathBox.Text = r.Path ?? "";
            if (r.Path is null && r.Disks is { Count: > 0 } disks)
            {
                _disks = disks;
                _list.ItemsSource = disks.Select(d => new FolderItem(d.Root, Fmt.Disk(d))).ToList();
            }
            else
            {
                _list.ItemsSource = (r.Folders ?? new List<string>())
                    .Select(f => new FolderItem(f, r.Path is null ? f : System.IO.Path.GetFileName(f.TrimEnd('\\')))).ToList();
            }
            _newFolder.IsEnabled = r.Path is not null; // not in the list of disks
            await ShowDiskAsync(r.Path);
        }
        catch (Exception ex)
        {
            _error.Text = ex.Message;
        }
    }

    private async Task NewFolderAsync()
    {
        if (_current is null) return;
        var name = AskFolderName(_window, _current);
        if (name is null) return;
        _error.Text = "";
        try
        {
            var r = await _channel.SendAsync(new ControlRequest { Command = "make-dir", Path = _current, Name = name }, 15000);
            if (!r.Ok || r.Path is null) { _error.Text = r.Message; return; }
            await OpenAsync(_current);
            // The new folder is selected: "Choose" takes it at once.
            _list.SelectedItem = (_list.ItemsSource as IEnumerable<FolderItem>)?.FirstOrDefault(f => string.Equals(f.Path, r.Path, StringComparison.OrdinalIgnoreCase));
            _list.ScrollIntoView(_list.SelectedItem);
            _list.Focus();
        }
        catch (Exception ex)
        {
            _error.Text = ex.Message;
        }
    }

    /// <summary>Under the list: the disk of the open folder with its size and free space.</summary>
    private async Task ShowDiskAsync(string? path)
    {
        if (path is null) { _diskText.Text = ""; _diskBar.Visibility = Visibility.Collapsed; return; }
        var root = System.IO.Path.GetPathRoot(path);
        var disk = _disks?.FirstOrDefault(d => string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase));
        if (disk is null)
        {
            try
            {
                var r = await _channel.SendAsync(new ControlRequest { Command = "disk-info", Path = path }, 10000);
                disk = r.Ok ? r.Disks?.FirstOrDefault() : null;
            }
            catch (Exception) { }
        }
        if (_current != path) return;
        if (disk is null) { _diskText.Text = ""; _diskBar.Visibility = Visibility.Collapsed; return; }
        _diskText.Text = Ui.F("FolderOnThisDisk", Fmt.Disk(disk));
        _diskBar.Value = disk.UsedFraction;
        _diskBar.Visibility = Visibility.Visible;
    }

    /// <summary>Asks for the name of a new folder inside <paramref name="parent"/>; null when cancelled.</summary>
    internal static string? AskFolderName(Window owner, string parent)
    {
        var window = Ui.Dialog(owner, Loc.T("NewFolderTitle"), 440);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(Ui.Header(Loc.T("NewFolderTitle")));
        root.Children.Add(Ui.Text(Ui.F("NewFolderIn", parent)));
        var box = new TextBox { Text = Loc.T("NewFolderDefault"), Margin = new Thickness(0, 4, 0, 4) };
        root.Children.Add(box);
        var error = Ui.Text("", color: Brushes.DarkRed);
        root.Children.Add(error);
        string? result = null;
        void Accept()
        {
            var name = box.Text.Trim();
            if (MaxaBackup.Core.Infrastructure.FolderOps.CheckName(name) is not null) { error.Text = Loc.T("ErrFolderName"); return; }
            result = name;
            window.DialogResult = true;
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Accept(); };
        var buttons = Ui.Row(
            Ui.Button(Loc.T("Create"), (_, _) => Accept(), primary: true),
            Ui.Button(Loc.T("Cancel"), (_, _) => window.DialogResult = false));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        root.Children.Add(buttons);
        window.Content = root;
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true ? result : null;
    }

    /// <summary>Local computer: the Windows folder dialog; remote: the list from the service.</summary>
    public static string? Pick(Window owner, IControlChannel channel, string? start)
    {
        if (!channel.IsRemote)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog();
            if (!string.IsNullOrEmpty(start) && System.IO.Directory.Exists(start)) dialog.InitialDirectory = start;
            return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
        }
        var remote = new RemoteFolderDialog(owner, channel, start);
        return remote.ShowDialog() ? remote.Result : null;
    }
}

/// <summary>Pairs this window with another computer by its address and the code shown there.</summary>
public sealed class AddComputerDialog
{
    private readonly Window _window;
    private readonly TextBox _address = new();
    private readonly TextBox _port = new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left, Text = RemoteConfig.DefaultPort.ToString(CultureInfo.InvariantCulture) };
    private readonly TextBox _code = new() { FontFamily = new FontFamily("Consolas"), FontSize = 16, CharacterCasing = CharacterCasing.Upper };
    private readonly TextBox _name = new();
    private readonly TextBlock _status = Ui.Text("");
    private readonly Button _pair;

    public KnownComputer? Result { get; private set; }

    public AddComputerDialog(Window owner)
    {
        _window = Ui.Dialog(owner, Loc.T("AddComputerTitle"), 480);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(Ui.Header(Loc.T("AddComputerTitle")));
        root.Children.Add(Ui.Text(Loc.T("AddComputerHelp")));
        root.Children.Add(Ui.Text(Loc.T("Address"), 8));
        root.Children.Add(_address);
        root.Children.Add(Ui.Text(Loc.T("Port")));
        root.Children.Add(_port);
        root.Children.Add(Ui.Text(Loc.T("PairingCode")));
        root.Children.Add(_code);
        root.Children.Add(Ui.Text(Loc.T("ComputerName")));
        root.Children.Add(_name);
        root.Children.Add(_status);
        _pair = Ui.Button(Loc.T("Pair"), async (_, _) => await PairAsync(), primary: true);
        var buttons = Ui.Row(_pair, Ui.Button(Loc.T("Cancel"), (_, _) => _window.DialogResult = false));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        root.Children.Add(buttons);
        _window.Content = root;
        _window.Loaded += (_, _) => _address.Focus();
    }

    public bool ShowDialog() => _window.ShowDialog() == true;

    private async Task PairAsync()
    {
        _status.Foreground = Brushes.DarkRed;
        var host = _address.Text.Trim();
        if (host.Length == 0) { _status.Text = Loc.T("ErrAddress"); return; }
        if (!int.TryParse(_port.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port is < 1024 or > 65535)
        { _status.Text = Loc.T("ErrPort"); return; }
        if (!Pairing.IsWellFormed(_code.Text)) { _status.Text = Loc.T("ErrCode"); return; }

        _pair.IsEnabled = false;
        _status.Foreground = Brushes.DimGray;
        _status.Text = Loc.T("Pairing…");
        try
        {
            var cert = await Task.Run(() => ClientStore.Certificate);
            var computer = await RemoteChannel.PairAsync(host, port, _code.Text, _name.Text, cert);
            var list = ClientStore.Load();
            list.Computers.RemoveAll(c => string.Equals(c.Host, computer.Host, StringComparison.OrdinalIgnoreCase) && c.Port == computer.Port);
            list.Computers.Add(computer);
            ClientStore.Save(list);
            Result = computer;
            _window.DialogResult = true;
        }
        catch (Exception ex)
        {
            _status.Foreground = Brushes.DarkRed;
            _status.Text = ex.Message;
        }
        finally
        {
            _pair.IsEnabled = true;
        }
    }
}

/// <summary>
/// On the managed computer: switch remote management on or off, show a pairing code, see and remove paired computers.
/// Talks to the local service only.
/// </summary>
public sealed class RemoteAccessDialog
{
    private readonly IControlChannel _local = new PipeChannel();
    private readonly Window _window;
    private readonly CheckBox _enabled = new() { Margin = new Thickness(0, 8, 0, 6) };
    private readonly TextBox _port = new() { Width = 90 };
    private readonly TextBlock _state = Ui.Text("");
    private readonly TextBlock _fingerprint = Ui.Text("", color: Brushes.Gray);
    private readonly TextBlock _code = new() { FontFamily = new FontFamily("Consolas"), FontSize = 28, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _codeInfo = Ui.Text("", color: Brushes.Gray);
    private readonly TextBlock _message = Ui.Text("", color: Brushes.DarkRed);
    private readonly Button _showCode;
    private readonly Button _closeCode;
    private readonly DataGrid _clients = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, Height = 130, Margin = new Thickness(0, 0, 0, 6),
    };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private RemoteInfo? _info;

    public RemoteAccessDialog(Window owner)
    {
        _window = Ui.Dialog(owner, Loc.T("RemoteTitle"), 560);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(Ui.Header(Loc.T("RemoteTitle")));
        root.Children.Add(Ui.Text(Loc.T("RemoteIntro")));
        _enabled.Content = Loc.T("RemoteEnable");
        // The tick switches it on or off at once – no separate button to forget.
        _enabled.Click += async (_, _) => await ApplyAsync();
        root.Children.Add(_enabled);
        var portLabel = Ui.Text(Loc.T("Port"), wrap: false);
        portLabel.VerticalAlignment = VerticalAlignment.Center;
        portLabel.Margin = new Thickness(0, 0, 8, 6);
        var apply = Ui.Button(Loc.T("ApplyPort"), async (_, _) => await ApplyAsync());
        apply.Margin = new Thickness(12, 0, 0, 6);
        root.Children.Add(Ui.Row(portLabel, _port, apply));
        root.Children.Add(_state);
        root.Children.Add(_fingerprint);

        root.Children.Add(Ui.Header(Loc.T("Pairing"), 10));
        root.Children.Add(Ui.Text(Loc.T("PairingHelp")));
        _showCode = Ui.Button(Loc.T("ShowCode"), async (_, _) => await ShowCodeAsync(), primary: true);
        _closeCode = Ui.Button(Loc.T("CloseCode"), async (_, _) => await SendAsync("remote-pair-stop"));
        root.Children.Add(Ui.Row(_showCode, _closeCode));
        root.Children.Add(_code);
        root.Children.Add(_codeInfo);

        root.Children.Add(Ui.Header(Loc.T("PairedComputers"), 10));
        _clients.Columns.Add(new DataGridTextColumn { Header = Loc.T("ColName"), Binding = new System.Windows.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _clients.Columns.Add(new DataGridTextColumn { Header = Loc.T("ColPaired"), Binding = new System.Windows.Data.Binding("PairedUtc") { Converter = LocalTimeConverter.I, StringFormat = "{0:yyyy-MM-dd HH:mm}" }, Width = DataGridLength.Auto, MinWidth = 130 });
        _clients.Columns.Add(new DataGridTextColumn { Header = Loc.T("ColLastSeen"), Binding = new System.Windows.Data.Binding("LastSeenUtc") { Converter = LocalTimeConverter.I, StringFormat = "{0:yyyy-MM-dd HH:mm}" }, Width = DataGridLength.Auto, MinWidth = 130 });
        root.Children.Add(_clients);
        root.Children.Add(Ui.Row(Ui.Button(Loc.T("Remove"), async (_, _) => await RemoveClientAsync())));
        root.Children.Add(_message);
        var close = Ui.Row(Ui.Button(Loc.T("Close"), (_, _) => _window.Close()));
        close.HorizontalAlignment = HorizontalAlignment.Right;
        root.Children.Add(close);
        _window.Content = root;

        _timer.Tick += async (_, _) => await SendAsync("remote-get", quiet: true);
        _window.Loaded += async (_, _) =>
        {
            await SendAsync("remote-get");
            if (_info is not null) { _enabled.IsChecked = _info.Enabled; _port.Text = _info.Port.ToString(CultureInfo.InvariantCulture); }
            _timer.Start();
        };
        _window.Closed += (_, _) => _timer.Stop();
    }

    public void ShowDialog() => _window.ShowDialog();

    private async Task ApplyAsync()
    {
        if (!int.TryParse(_port.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port is < 1024 or > 65535)
        { _message.Text = Loc.T("ErrPort"); return; }
        await SendAsync(new ControlRequest { Command = "remote-set", RemoteEnabled = _enabled.IsChecked == true, RemotePort = port });
        // The tick shows what the service really has (e.g. after an error).
        if (_info is not null) _enabled.IsChecked = _info.Enabled;
    }

    /// <summary>"Show pairing code" also switches remote management on, if it is still off.</summary>
    private async Task ShowCodeAsync()
    {
        if (_info is not { Enabled: true })
        {
            _enabled.IsChecked = true;
            await ApplyAsync();
            if (_info is not { Enabled: true }) return;
        }
        await SendAsync("remote-pair-start");
    }

    private async Task RemoveClientAsync()
    {
        if (_clients.SelectedItem is not PairedClient client) return;
        await SendAsync(new ControlRequest { Command = "remote-remove-client", ClientThumbprint = client.Thumbprint });
    }

    private Task SendAsync(string command, bool quiet = false) => SendAsync(new ControlRequest { Command = command }, quiet);

    private async Task SendAsync(ControlRequest request, bool quiet = false)
    {
        try
        {
            var r = await _local.SendAsync(request, 5000);
            if (!r.Ok) { if (!quiet) _message.Text = r.Message; return; }
            if (!quiet) _message.Text = "";
            Show(r.Remote);
        }
        catch (Exception ex)
        {
            if (!quiet) _message.Text = Loc.T("ServiceDown") + " – " + ex.Message;
        }
    }

    private void Show(RemoteInfo? info)
    {
        if (info is null) return;
        var previous = _info;
        _info = info;

        if (!info.Enabled) _state.Text = Loc.T("RemoteOff");
        else if (info.Error is not null) _state.Text = info.Error;
        else if (info.Listening)
            _state.Text = Ui.F("RemoteListening", info.Addresses.Count > 0 ? string.Join(", ", info.Addresses) : info.MachineName, info.Port);
        else _state.Text = Loc.T("RemoteStarting");
        _state.Foreground = info.Enabled && info.Listening ? Brushes.DarkGreen : info.Error is not null ? Brushes.DarkRed : Brushes.DimGray;
        _fingerprint.Text = info.Thumbprint is null ? "" : Ui.F("Fingerprint", Identity.Short(info.Thumbprint));

        _code.Text = info.PairingCode ?? "";
        _codeInfo.Text = info.PairingExpiresUtc is { } until ? Ui.F("CodeValidUntil", until.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)) : "";
        _closeCode.IsEnabled = info.PairingCode is not null;

        // The code disappeared because a computer paired: say which one.
        if (previous?.PairingCode is not null && info.PairingCode is null && info.Clients.Count > previous.Clients.Count)
        {
            var added = info.Clients.FirstOrDefault(c => previous.Clients.All(p => p.Thumbprint != c.Thumbprint));
            if (added is not null) { _codeInfo.Text = Ui.F("PairedWith", added.Name); _codeInfo.Foreground = Brushes.DarkGreen; }
        }
        else if (info.PairingCode is not null) _codeInfo.Foreground = Brushes.Gray;

        var selected = (_clients.SelectedItem as PairedClient)?.Thumbprint;
        if (previous is null || !SameClients(previous.Clients, info.Clients))
        {
            _clients.ItemsSource = info.Clients;
            _clients.SelectedItem = info.Clients.FirstOrDefault(c => c.Thumbprint == selected);
        }
    }

    private static bool SameClients(List<PairedClient> a, List<PairedClient> b) =>
        a.Count == b.Count && a.Zip(b).All(x => x.First.Thumbprint == x.Second.Thumbprint && x.First.LastSeenUtc == x.Second.LastSeenUtc);
}
