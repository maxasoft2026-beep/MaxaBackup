using System.Globalization;
using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Running;

/// <summary>
/// Decides when a target is due. A run that was missed (computer off) is done at the first chance:
/// a target is due when the most recent scheduled moment is later than its last run.
/// </summary>
public static class ScheduleCalculator
{
    public static TimeOnly ParseTime(string text) =>
        TimeOnly.TryParseExact(text, new[] { "HH:mm", "H:mm", "HH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t : new TimeOnly(2, 0);

    /// <summary>The disk is still away and this planned run was already written down as skipped (0.8.0).</summary>
    public static bool AlreadySkipped(Schedule s, DateTime? skippedLocal, DateTime nowLocal, bool available) =>
        !available && skippedLocal is { } at && !IsDue(s, at, nowLocal);

    /// <param name="lastRunLocal">Last run, or when the target was created if it never ran.</param>
    public static bool IsDue(Schedule schedule, DateTime lastRunLocal, DateTime nowLocal)
    {
        switch (schedule.Kind)
        {
            case ScheduleKind.Interval:
                return nowLocal - lastRunLocal >= TimeSpan.FromMinutes(Math.Max(1, schedule.IntervalMinutes));
            case ScheduleKind.Daily:
            case ScheduleKind.Weekly:
                var occurrence = MostRecentOccurrence(schedule, nowLocal);
                return occurrence is not null && occurrence > lastRunLocal;
            default:
                return false; // Manual and OnDriveConnected are started by other means
        }
    }

    /// <summary>The latest scheduled moment that is not after <paramref name="nowLocal"/>.</summary>
    public static DateTime? MostRecentOccurrence(Schedule schedule, DateTime nowLocal)
    {
        var time = ParseTime(schedule.Time);
        for (var back = 0; back <= 7; back++)
        {
            var day = nowLocal.Date.AddDays(-back);
            if (schedule.Kind == ScheduleKind.Weekly && !schedule.Days.Contains(day.DayOfWeek)) continue;
            var moment = day + time.ToTimeSpan();
            if (moment <= nowLocal) return moment;
        }
        return null;
    }

    /// <summary>The next scheduled moment after <paramref name="nowLocal"/> (for display).</summary>
    public static DateTime? NextOccurrence(Schedule schedule, DateTime lastRunLocal, DateTime nowLocal)
    {
        switch (schedule.Kind)
        {
            case ScheduleKind.Interval:
                var next = lastRunLocal.AddMinutes(Math.Max(1, schedule.IntervalMinutes));
                return next < nowLocal ? nowLocal : next;
            case ScheduleKind.Daily:
            case ScheduleKind.Weekly:
                var time = ParseTime(schedule.Time);
                for (var ahead = 0; ahead <= 7; ahead++)
                {
                    var day = nowLocal.Date.AddDays(ahead);
                    if (schedule.Kind == ScheduleKind.Weekly && !schedule.Days.Contains(day.DayOfWeek)) continue;
                    var moment = day + time.ToTimeSpan();
                    if (moment > nowLocal) return moment;
                }
                return null;
            default:
                return null;
        }
    }
}
