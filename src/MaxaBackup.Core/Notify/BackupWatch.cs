using System.Globalization;
using System.Text;
using MaxaBackup.Core.Health;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Core.Notify;

/// <summary>A target that should have had a successful backup and has none.</summary>
public sealed record Overdue(BackupJob Job, BackupTarget Target, DateTime? LastSuccessUtc);

/// <summary>Notices that backups are missing, and writes the short daily report (0.8.0).</summary>
public static class BackupWatch
{
    /// <summary>A run may take long or wait for another one: a planned moment counts as missed only after this time.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromHours(12);

    /// <summary>After a start of the computer the missed runs are made first.</summary>
    private static readonly TimeSpan AfterStart = TimeSpan.FromHours(3);

    /// <summary>
    /// The targets without a successful backup for longer than the hours of the settings. A target that runs twice a week
    /// is not late between its days: a planned moment must have passed too. By hand and "when the disk is connected" have no plan.
    /// </summary>
    public static List<Overdue> Late(AppSettings settings, ServiceState state, DateTime nowUtc, DateTime startedUtc, Guid? runningTarget)
    {
        var late = new List<Overdue>();
        var hours = settings.Email.AlertIfNoSuccessHours;
        if (hours <= 0 || nowUtc - startedUtc < AfterStart) return late;
        foreach (var job in settings.Jobs.Where(j => j.Enabled))
        foreach (var target in job.Targets.Where(t => t.Enabled && t.Id != runningTarget))
        {
            var success = state.Targets.GetValueOrDefault(target.Id)?.LastSuccessUtc;
            var since = success ?? target.CreatedUtc;
            if (nowUtc - since < TimeSpan.FromHours(hours)) continue;
            if (ScheduleCalculator.IsDue(target.Schedule, since.ToLocalTime(), (nowUtc - Patience).ToLocalTime())) late.Add(new Overdue(job, target, success));
        }
        return late;
    }

    public static MailMessageText LateMail(string language, string computer, IReadOnlyCollection<Overdue> late)
    {
        var body = new StringBuilder(HealthTexts.T(language, "mail.late.intro", computer)).Append('\n');
        foreach (var l in late)
            body.Append("\n• ").Append(l.Job.Name).Append(" → ").Append(l.Target.Path).Append("\n  ")
                .Append(l.LastSuccessUtc is { } at ? HealthTexts.T(language, "mail.late.last", When(at)) : HealthTexts.T(language, "mail.late.never"));
        body.Append("\n\n").Append(HealthTexts.T(language, "mail.late.do")).Append("\n\n").Append(HealthTexts.T(language, "mail.quiet"));
        return new MailMessageText { Subject = "MaxaBackup – " + HealthTexts.T(language, "mail.late", computer), Body = body.ToString() };
    }

    /// <summary>Is the report of today still to be sent.</summary>
    public static bool ReportDue(EmailSettings s, DateOnly? lastReport, DateTime nowLocal) =>
        s.Enabled && s.DailySummary && lastReport != DateOnly.FromDateTime(nowLocal) && TimeOnly.FromDateTime(nowLocal) >= ScheduleCalculator.ParseTime(s.DailySummaryTime);

    public static MailMessageText Report(string language, string computer, AppSettings settings, ServiceState state, IReadOnlyCollection<TargetRunResult> history,
        IReadOnlyCollection<Overdue> late, HealthReport? health, DateTime nowUtc)
    {
        var lines = new StringBuilder();
        var bad = 0;
        foreach (var job in settings.Jobs.Where(j => j.Enabled))
        foreach (var target in job.Targets.Where(t => t.Enabled))
        {
            var last = history.Where(h => h.TargetId == target.Id && h.Operation == "backup").MaxBy(h => h.StartedUtc);
            // A damaged copy found by the regular check is as bad as a failed backup.
            var check = history.Where(h => h.TargetId == target.Id && h.Operation is "verify" or "restoretest" && h.TargetId == target.Id).MaxBy(h => h.StartedUtc);
            var missing = late.Any(l => l.Target.Id == target.Id);
            var failed = last?.Status == RunStatus.Error || check?.Status == RunStatus.Error;
            if (failed || missing) bad++;
            var success = state.Targets.GetValueOrDefault(target.Id)?.LastSuccessUtc;
            lines.Append('\n').Append(failed || missing ? "✖ " : last?.Status is RunStatus.Warning or RunStatus.Skipped ? "! " : last is null ? "– " : "✔ ")
                .Append(job.Name).Append(" → ").Append(target.Path).Append("\n   ")
                .Append(last is null ? HealthTexts.T(language, "mail.day.none") : HealthTexts.T(language, "mail.day.run." + last.Status, When(last.StartedUtc)));
            if (last?.Status is RunStatus.Error or RunStatus.Skipped && success is { } at) lines.Append(' ').Append(HealthTexts.T(language, "mail.late.last", When(at)));
            if (check?.Status == RunStatus.Error) lines.Append(' ').Append(HealthTexts.T(language, "mail.day.check", When(check.StartedUtc)));
            if ((last?.Stats?.DestinationAfter ?? last?.Stats?.DestinationBefore) is { TotalBytes: > 0 } disk)
                lines.Append("\n   ").Append(HealthTexts.T(language, "mail.day.free", Gigabytes(disk.FreeBytes), Gigabytes(disk.TotalBytes)));
        }
        var findings = health?.Findings.Where(f => !f.Known && f.Level >= HealthLevel.Warning).ToList() ?? new List<HealthFinding>();
        var body = new StringBuilder(HealthTexts.T(language, "mail.day.intro", computer, When(nowUtc))).Append('\n').Append(lines).Append("\n\n");
        if (findings.Count == 0) body.Append(HealthTexts.T(language, health is null ? "mail.day.disks.unknown" : "mail.day.disks.good"));
        else foreach (var f in findings) body.Append("✖ ").Append(HealthTexts.What(language, f)).Append('\n');
        body.Append("\n\n").Append(HealthTexts.T(language, "mail.day.end", computer));
        bad += findings.Count;
        return new MailMessageText
        {
            Subject = "MaxaBackup – " + (bad == 0 ? HealthTexts.T(language, "mail.day.good", computer) : HealthTexts.T(language, "mail.day.bad", computer, bad.ToString(CultureInfo.InvariantCulture))),
            Body = body.ToString(),
        };
    }

    private static string When(DateTime utc) => utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    private static string Gigabytes(long bytes) => (bytes / 1024d / 1024 / 1024).ToString("0", CultureInfo.InvariantCulture) + " GB";
}
