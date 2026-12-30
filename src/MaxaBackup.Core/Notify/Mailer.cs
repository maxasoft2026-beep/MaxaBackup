using System.Net;
using System.Net.Mail;
using System.Text;
using MaxaBackup.Core.Health;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Notify;

public sealed class MailMessageText
{
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Sends the mails (0.7.0): only to the server and the address the user wrote, never anywhere else.</summary>
public static class Mailer
{
    /// <summary>Null when the settings are complete, otherwise what is missing (key of a text of the window).</summary>
    public static string? Missing(EmailSettings s) =>
        string.IsNullOrWhiteSpace(s.SmtpHost) ? "MailNoServer"
        : s.Port is < 1 or > 65535 ? "MailBadPort"
        : !MailAddress.TryCreate(s.To, out _) ? "MailNoTo"
        : !MailAddress.TryCreate(From(s), out _) ? "MailNoFrom" : null;

    private static string From(EmailSettings s) => string.IsNullOrWhiteSpace(s.From) ? s.UserName : s.From;

    public static void Send(EmailSettings s, MailMessageText text)
    {
        using var message = new MailMessage(new MailAddress(From(s), "MaxaBackup"), new MailAddress(s.To))
        {
            Subject = text.Subject.ReplaceLineEndings(" "), Body = text.Body, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8,
        };
        using var client = new SmtpClient(s.SmtpHost.Trim(), s.Port) { EnableSsl = s.UseSsl, Timeout = 30000, UseDefaultCredentials = false };
        if (!string.IsNullOrWhiteSpace(s.UserName))
            client.Credentials = new NetworkCredential(s.UserName.Trim(), !string.IsNullOrEmpty(s.PasswordNew) ? s.PasswordNew : SecretProtector.Unprotect(s.PasswordProtected) ?? "");
        client.Send(message);
    }

    /// <summary>The reason in one line: the outer text of a mail error says only "failure sending mail".</summary>
    public static string Reason(Exception ex)
    {
        var texts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException) if (!texts.Contains(e.Message)) texts.Add(e.Message);
        return string.Join(" – ", texts).ReplaceLineEndings(" ");
    }

    public static MailMessageText Disks(string language, string computer, IEnumerable<HealthFinding> findings)
    {
        var body = new StringBuilder(HealthTexts.T(language, "mail.disk.intro", computer)).Append("\n");
        foreach (var f in findings) body.Append("\n• ").Append(HealthTexts.What(language, f)).Append("\n  ").Append(HealthTexts.Do(language, f)).Append('\n');
        return new MailMessageText { Subject = "MaxaBackup – " + HealthTexts.T(language, "mail.disk", computer), Body = body.ToString() };
    }

    public static MailMessageText Run(string language, string computer, TargetRunResult r, bool repeats)
    {
        const int most = 30;
        var key = r.Status switch { RunStatus.Error => "mail.failed", RunStatus.Warning => "mail.warned", _ => "mail.ok" };
        var body = new StringBuilder(HealthTexts.T(language, "mail.run", r.TargetName, r.StartedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"), r.FilesCopied.ToString(), r.SkippedFiles.Count.ToString())).Append('\n');
        var lines = r.Errors.Concat(r.Warnings).Concat(r.SkippedFiles).ToList();
        foreach (var line in lines.Take(most)) body.Append("\n• ").Append(RunMessages.Translate(language, line));
        if (lines.Count > most) body.Append('\n').Append(HealthTexts.T(language, "mail.more", (lines.Count - most).ToString()));
        var advice = lines.Take(most).Select(l => RunMessages.Advice(language, l)).OfType<string>().Distinct().ToList();
        if (advice.Count > 0) body.Append("\n\n").Append(HealthTexts.T(language, "mail.check")).Append("\n– ").AppendJoin("\n– ", advice);
        if (repeats) body.Append("\n\n").Append(HealthTexts.T(language, "mail.quiet"));
        return new MailMessageText { Subject = "MaxaBackup – " + HealthTexts.T(language, key, computer, r.JobName), Body = body.ToString() };
    }

    public static MailMessageText Test(string language, string computer) => new()
    {
        Subject = "MaxaBackup – " + HealthTexts.T(language, "mail.test", computer), Body = HealthTexts.T(language, "mail.test.body", computer),
    };
}

/// <summary>
/// Which runs are worth a mail, and what still waits because there was no internet (mail.json). A backup that fails
/// every hour gives one mail a day, not twenty-four.
/// </summary>
public sealed class MailBox
{
    public Dictionary<Guid, Told> Runs { get; set; } = new();
    public List<MailMessageText> Waiting { get; set; } = new();

    /// <summary>When the mail about a missing backup was written, per target (0.8.0).</summary>
    public Dictionary<Guid, DateTime> Late { get; set; } = new();

    /// <summary>The day of the last daily report.</summary>
    public DateOnly? LastReport { get; set; }

    public sealed class Told
    {
        public RunStatus Status { get; set; }
        public DateTime Utc { get; set; }
    }

    public bool Wants(EmailSettings s, TargetRunResult r, DateTime nowUtc)
    {
        if (!s.Enabled || r.Operation == "restore") return false;
        // The service was stopped (update, restart): the schedule brings the backup back.
        if (r.Errors is ["Cancelled."]) return false;
        var bad = r.Status is RunStatus.Error or RunStatus.Warning;
        var told = Runs.GetValueOrDefault(r.TargetId);
        var again = told is not null && told.Status == r.Status && nowUtc - told.Utc < TimeSpan.FromHours(23);
        if (r.Status == RunStatus.Success) Runs.Remove(r.TargetId);
        var wanted = r.Status switch
        {
            RunStatus.Error => !again,
            RunStatus.Warning => s.Level != NotifyLevel.ErrorsOnly && !again,
            RunStatus.Success => s.Level == NotifyLevel.Always,
            _ => false, // an external disk that is not connected
        };
        if (wanted && bad) Runs[r.TargetId] = new Told { Status = r.Status, Utc = nowUtc };
        return wanted;
    }

    /// <summary>The late targets worth a mail now: one a day for each, and none when a failed run has just told it.</summary>
    public List<Overdue> WantsLate(EmailSettings s, IReadOnlyCollection<Overdue> late, DateTime nowUtc)
    {
        foreach (var id in Late.Keys.Where(id => late.All(l => l.Target.Id != id)).ToList()) Late.Remove(id);
        if (!s.Enabled) return new List<Overdue>();
        var day = TimeSpan.FromHours(23);
        var news = late.Where(l => !(Late.TryGetValue(l.Target.Id, out var at) && nowUtc - at < day)
                                   && !(Runs.GetValueOrDefault(l.Target.Id) is { Status: RunStatus.Error } told && nowUtc - told.Utc < day)).ToList();
        foreach (var l in news) Late[l.Target.Id] = nowUtc;
        return news;
    }

    public void Add(MailMessageText text)
    {
        Waiting.Add(text);
        if (Waiting.Count > 20) Waiting.RemoveAt(0);
    }

    /// <summary>Sends what waits, oldest first; stops at the first failure and tries again later, for two days.</summary>
    /// <returns>The error, or null.</returns>
    public string? SendWaiting(EmailSettings s, DateTime nowUtc, Action<EmailSettings, MailMessageText>? send = null)
    {
        Waiting.RemoveAll(m => nowUtc - m.CreatedUtc > TimeSpan.FromDays(2));
        while (Waiting.Count > 0)
        {
            try { (send ?? Mailer.Send)(s, Waiting[0]); }
            catch (Exception ex) { return Mailer.Reason(ex); }
            Waiting.RemoveAt(0);
        }
        return null;
    }
}
