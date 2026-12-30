using System.Net;
using System.Net.Sockets;
using System.Text;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Notify;

namespace MaxaBackup.Core.Tests;

/// <summary>Mail about failed backups and disks (0.7.0).</summary>
public class MailTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
    private readonly Guid _target = Guid.NewGuid();

    private TargetRunResult Result(RunStatus status, params string[] errors) => new() { TargetId = _target, JobName = "Счетоводство", TargetName = "NAS", Status = status, Errors = errors.ToList(), StartedUtc = Now };
    private static EmailSettings On(NotifyLevel level = NotifyLevel.ErrorsOnly) => new() { Enabled = true, Level = level };

    [Fact]
    public void OneMailADay_WhileItKeepsFailing()
    {
        var box = new MailBox();
        Assert.False(box.Wants(new EmailSettings(), Result(RunStatus.Error, "x"), Now));
        Assert.True(box.Wants(On(), Result(RunStatus.Error, "x"), Now));
        Assert.False(box.Wants(On(), Result(RunStatus.Error, "x"), Now.AddHours(1)));
        Assert.True(box.Wants(On(), Result(RunStatus.Error, "x"), Now.AddHours(24)));
        // It worked in between: the next failure is news at once.
        Assert.False(box.Wants(On(), Result(RunStatus.Success), Now.AddHours(25)));
        Assert.True(box.Wants(On(), Result(RunStatus.Error, "x"), Now.AddHours(26)));
    }

    [Fact]
    public void TheLevelDecides_AndAStoppedServiceIsNoFailure()
    {
        Assert.False(new MailBox().Wants(On(), Result(RunStatus.Error, "Cancelled."), Now));
        Assert.False(new MailBox().Wants(On(), Result(RunStatus.Warning), Now));
        Assert.True(new MailBox().Wants(On(NotifyLevel.ErrorsAndWarnings), Result(RunStatus.Warning), Now));
        Assert.False(new MailBox().Wants(On(NotifyLevel.ErrorsAndWarnings), Result(RunStatus.Success), Now));
        Assert.True(new MailBox().Wants(On(NotifyLevel.Always), Result(RunStatus.Success), Now));
        Assert.False(new MailBox().Wants(On(NotifyLevel.Always), Result(RunStatus.Skipped), Now));
    }

    [Fact]
    public void WithoutInternet_TheMailWaits_ForTwoDays()
    {
        var box = new MailBox();
        box.Add(new MailMessageText { Subject = "1", CreatedUtc = Now });
        box.Add(new MailMessageText { Subject = "2", CreatedUtc = Now });
        Assert.Equal("no net", box.SendWaiting(On(), Now, (_, _) => throw new IOException("no net")));
        Assert.Equal(2, box.Waiting.Count);
        var sent = new List<string>();
        Assert.Null(box.SendWaiting(On(), Now.AddHours(3), (_, m) => sent.Add(m.Subject)));
        Assert.Equal(new[] { "1", "2" }, sent);
        box.Add(new MailMessageText { CreatedUtc = Now });
        Assert.Null(box.SendWaiting(On(), Now.AddDays(3), (_, _) => Assert.Fail("too old")));
        Assert.Empty(box.Waiting);
    }

    [Fact]
    public void WhatIsMissing_IsNamed()
    {
        var s = new EmailSettings { SmtpHost = "smtp.x.bg", UserName = "a@x.bg", To = "b@x.bg" };
        Assert.Null(Mailer.Missing(s));
        s.UserName = "a"; Assert.Equal("MailNoFrom", Mailer.Missing(s));
        s.To = "b"; Assert.Equal("MailNoTo", Mailer.Missing(s));
        s.Port = 0; Assert.Equal("MailBadPort", Mailer.Missing(s));
        s.SmtpHost = " "; Assert.Equal("MailNoServer", Mailer.Missing(s));
    }

    /// <summary>Through a small mail server on this computer.</summary>
    [Fact]
    public async Task AMail_ArrivesReadable()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            async Task Say(string text) => await stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n"));
            var all = new StringBuilder();
            await Say("220 test");
            while (await reader.ReadLineAsync() is { } line)
            {
                all.AppendLine(line);
                if (line.StartsWith("DATA", StringComparison.Ordinal))
                {
                    await Say("354 go on");
                    while (await reader.ReadLineAsync() is { } data && data != ".") all.AppendLine(data);
                    await Say("250 ok");
                }
                else if (line.StartsWith("QUIT", StringComparison.Ordinal)) { await Say("221 bye"); break; }
                else await Say("250 ok");
            }
            return all.ToString();
        });
        var settings = new EmailSettings { SmtpHost = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port, UseSsl = false, From = "backup@example.com", To = "me@example.com" };
        var text = Mailer.Run("bg", "SERVER", Result(RunStatus.Error, "дискът е пълен"), true);
        Assert.Equal("MaxaBackup – SERVER: бекъпът „Счетоводство“ е неуспешен", text.Subject);
        await Task.Run(() => Mailer.Send(settings, text));
        var got = await server.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("MAIL FROM:<backup@example.com>", got);
        Assert.Contains("RCPT TO:<me@example.com>", got);
        var body = string.Concat(got[(got.IndexOf("base64", StringComparison.Ordinal) + 6)..].Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.Contains(' ') && !l.StartsWith("QUIT", StringComparison.Ordinal)));
        Assert.Contains("• дискът е пълен", Encoding.UTF8.GetString(Convert.FromBase64String(body)));
    }
}
