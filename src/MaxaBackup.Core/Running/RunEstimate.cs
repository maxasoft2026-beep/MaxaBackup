using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Running;

/// <summary>
/// How long a running backup still needs (0.5.0). The running step is judged by its own speed; the steps
/// after it by an earlier run of the same target, scaled by the size of the data.
/// </summary>
/// <param name="WholeRun">True: until the end of the run. False: only this step (no earlier run to compare with).</param>
public sealed record RunEstimate(TimeSpan Left, bool WholeRun)
{
    /// <summary>Null while nothing can be said yet.</summary>
    public static RunEstimate? For(ProgressInfo p, IEnumerable<TargetRunResult> history, DateTime nowUtc)
    {
        // The clock of the computer that runs the backup, so a wrong clock here does not matter.
        var now = p.PausedUtc ?? p.NowUtc ?? nowUtc;
        var elapsed = Math.Max(0, (now - p.PhaseStartedUtc).TotalSeconds);
        double? stepLeft = p.Fraction switch
        {
            >= 1 => 0,
            > 0.02 and { } f when elapsed >= 5 => elapsed * (1 - f) / f,
            _ => null,
        };

        var (earlier, scale) = Earlier(p, history);
        if (earlier is not null)
        {
            var at = earlier.FindIndex(x => x.Phase == p.Phase);
            var step = stepLeft ?? Math.Max(0, earlier[at].Seconds * scale - elapsed);
            var later = earlier.Skip(at + 1).Sum(x => x.Seconds) * scale;
            return new RunEstimate(TimeSpan.FromSeconds(step + later), true);
        }
        if (stepLeft is null) return null;
        // After these steps nothing long follows, so the step is the run.
        var last = p.Phase is ProgressPhase.Copying or ProgressPhase.Cleaning or ProgressPhase.Checking
            or ProgressPhase.Verifying or ProgressPhase.RestoreTest;
        return new RunEstimate(TimeSpan.FromSeconds(stepLeft.Value), last);
    }

    /// <summary>The steps of the earlier run that is most like this one, and how much bigger this one is.</summary>
    private static (List<PhaseTime>? Phases, double Scale) Earlier(ProgressInfo p, IEnumerable<TargetRunResult> history)
    {
        if (p.TargetId is null) return (null, 1);
        var runs = history
            .Where(h => h.TargetId == p.TargetId
                        && string.Equals(h.Operation, p.Operation, StringComparison.OrdinalIgnoreCase)
                        && h.Status is RunStatus.Success or RunStatus.Warning
                        && h.Stats is not null && h.Stats.Phases.Any(x => x.Phase == p.Phase))
            .OrderByDescending(h => h.StartedUtc).Take(20).ToList();
        if (runs.Count == 0) return (null, 1);

        // The size is known: an incremental archive is compared with a small run, a full one with a full one.
        var sized = p.Phase is ProgressPhase.Copying or ProgressPhase.Reading or ProgressPhase.Archiving or ProgressPhase.Testing;
        if (sized && p.BytesTotal > 0 && runs.Any(r => r.BytesCopied > 0))
        {
            double Ratio(TargetRunResult r) => (double)p.BytesTotal / r.BytesCopied;
            var like = runs.Where(r => r.BytesCopied > 0).MinBy(r => Math.Abs(Math.Log(Ratio(r))))!;
            return (like.Stats!.Phases, Math.Clamp(Ratio(like), 0.1, 10));
        }
        return (runs[0].Stats!.Phases, 1);
    }
}
