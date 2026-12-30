using System.IO.Pipes;

namespace MaxaBackup.Desktop;

/// <summary>
/// MaxaBackup.Desktop.exe --pipe NAME [--sas NAME] --client NAME [--lang bg]
/// Started by the MaxaBackup service in the session on the screen when a paired computer opens a
/// remote desktop (0.3.0). Talks only to the service over the named pipe and ends with the session.
/// While it runs, a bar at the top of the screen shows who is connected, with a "Disconnect" button.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var pipeName = Arg(args, "--pipe");
        if (string.IsNullOrEmpty(pipeName)) return 2;
        var client = Arg(args, "--client") ?? "?";
        var lang = Arg(args, "--lang") ?? "en";

        // Real pixels on every monitor, not scaled ones.
        Native.SetProcessDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        // Asynchronous (overlapped) on purpose: one thread reads while others write. On a synchronous
        // pipe handle Windows queues them, and the waiting read would hold back every picture.
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { pipe.Connect(15000); }
        catch (Exception) { return 3; }

        var session = new ScreenSession(pipe, Arg(args, "--sas"));
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        var bar = new SessionBar(client, lang);
        session.Ended += () =>
        {
            try { bar.BeginInvoke(() => bar.Close()); } catch { Environment.Exit(0); }
        };
        bar.DisconnectClicked += session.Stop;

        // Shared clipboard (0.3.1): text copied here goes to the managing computer and back.
        var clipboard = new MaxaBackup.Core.Remote.ClipboardSync();
        bar.ClipboardChanged += text => { if (clipboard.ShouldSend(text)) session.SendClipboard(text); };
        session.ClipboardReceived += text =>
        {
            try { bar.BeginInvoke(() => { clipboard.Received(text); bar.PutOnClipboard(text); }); }
            catch (InvalidOperationException) { /* bar closed */ }
        };
        bar.Shown += (_, _) => session.Start();
        Application.Run(bar);
        session.Stop();
        return 0;
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

/// <summary>The bar at the top of the remote screen: who is connected, and "Disconnect".</summary>
internal sealed class SessionBar : Form
{
    public event Action? DisconnectClicked;

    public SessionBar(string client, string lang)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0xB0, 0x1E, 0x1E);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        Text = "MaxaBackup";

        var label = new Label
        {
            AutoSize = true,
            ForeColor = Color.White,
            Text = "● " + MaxaBackup.Core.Texts.Get(lang, "Red.From") + $" {client} (MaxaBackup)",
            Margin = new Padding(10, 7, 10, 0),
        };
        var button = new Button
        {
            AutoSize = true,
            Text = MaxaBackup.Core.Texts.Get(lang, "Red.Stop"),
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(0x80, 0x10, 0x10),
            Margin = new Padding(0, 3, 6, 3),
        };
        button.FlatAppearance.BorderColor = Color.White;
        button.Click += (_, _) => DisconnectClicked?.Invoke();
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Fill };
        row.Controls.Add(label);
        row.Controls.Add(button);
        Controls.Add(row);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top);
    }

    /// <summary>Text was copied on this computer (by anyone: the person here or the remote keyboard).</summary>
    public event Action<string>? ClipboardChanged;

    private const int WM_CLIPBOARDUPDATE = 0x031D;

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        AddClipboardFormatListener(Handle);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        RemoveClipboardFormatListener(Handle);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            var text = ReadClipboardText();
            if (text is not null) ClipboardChanged?.Invoke(text);
        }
        base.WndProc(ref m);
    }

    /// <summary>The clipboard may be held by another program for a moment: a few tries.</summary>
    private static string? ReadClipboardText()
    {
        for (var i = 0; i < 5; i++)
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
            catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(30); }
        }
        return null;
    }

    public void PutOnClipboard(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try { Clipboard.SetText(text); return; }
            catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(30); }
        }
    }

    // Not focused when shown: typing on the remote computer goes on where it was.
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x80 /* WS_EX_TOOLWINDOW */;
            return cp;
        }
    }
}
