using System.Text;
using MaxaBackup.Core.Model;

namespace MaxaBackup.App;

/// <summary>What went wrong in the last runs of a task, for the bottom of the window (0.5.1).</summary>
internal static class Problems
{
    private const int MaxLines = 200;

    /// <summary>
    /// The last backup, check and restore test of every target: only the last ones, so an old error that a later
    /// run has put right is not shown. Null when none of them had a problem; an empty history gives null too.
    /// </summary>
    public static (string Text, bool IsError)? Of(TaskRow row)
    {
        var last = row.Computer.History
            .Where(h => h.JobId == row.Job.Id && h.Operation is "backup" or "verify" or "restoretest" && row.Job.Targets.Any(t => t.Id == h.TargetId))
            .GroupBy(h => (h.TargetId, h.Operation)).Select(g => g.MaxBy(h => h.StartedUtc)!)
            .Where(h => h.Status is RunStatus.Error or RunStatus.Warning or RunStatus.Skipped)
            .OrderByDescending(h => h.StartedUtc).ToList();
        if (last.Count == 0) return null;

        var text = new StringBuilder();
        foreach (var h in last)
        {
            if (text.Length > 0) text.AppendLine();
            text.Append($"{Loc.T(h.Operation switch { "verify" => "Op.Verify", "restoretest" => "Op.RestoreTest", _ => "Op.Backup" })}, {Fmt.When(h.StartedUtc.ToLocalTime())} – {Loc.T($"RunStatus.{h.Status}")}");
            text.AppendLine(row.Job.Targets.Count > 1 ? $" ({h.TargetName})" : "");
            var lines = h.Errors.Concat(h.Status == RunStatus.Skipped ? h.Messages : h.Warnings).Concat(h.SkippedFiles).ToList();
            if (h.SkippedFiles.Count > 0) text.AppendLine(Ui.F("ProblemSkipped", Fmt.Count(h.SkippedFiles.Count)));
            foreach (var line in lines.Take(MaxLines)) text.AppendLine("• " + MaxaBackup.Core.Notify.RunMessages.Translate(Loc.I.Language, line));
            if (lines.Count > MaxLines) text.AppendLine(Ui.F("ProblemMore", Fmt.Count(lines.Count - MaxLines)));
        }
        return (text.ToString().TrimEnd(), last.Any(h => h.Status == RunStatus.Error));
    }
}
