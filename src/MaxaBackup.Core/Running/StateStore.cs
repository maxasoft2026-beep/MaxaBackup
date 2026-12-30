using System.Text.Json;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Running;

public sealed class TargetState
{
    public DateTime? LastRunUtc { get; set; }
    public DateTime? LastSuccessUtc { get; set; }
    public RunStatus? LastStatus { get; set; }
    public DateTime? LastVerifyUtc { get; set; }
    public DateTime? LastRestoreTestUtc { get; set; }

    /// <summary>The disk was not connected at this time (0.8.0): the same planned run is not tried and written down again until it is.</summary>
    public DateTime? SkippedUtc { get; set; }

    /// <summary>For "run when the disk is connected": was the disk there at the last check.</summary>
    public bool WasAvailable { get; set; }
}

/// <summary>What the service remembers between restarts (state.json).</summary>
public sealed class ServiceState
{
    public Dictionary<Guid, TargetState> Targets { get; set; } = new();

    public TargetState For(Guid targetId)
    {
        if (!Targets.TryGetValue(targetId, out var s)) Targets[targetId] = s = new TargetState();
        return s;
    }
}

public static class HistoryStore
{
    public static void Append(TargetRunResult result) => JsonStore.AppendLine(AppPaths.HistoryFile, result);

    /// <summary>The last <paramref name="count"/> results, newest first.</summary>
    public static IReadOnlyList<TargetRunResult> ReadLast(int count)
    {
        if (!File.Exists(AppPaths.HistoryFile)) return Array.Empty<TargetRunResult>();
        var lines = new List<string>();
        using (var stream = new FileStream(AppPaths.HistoryFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length == 0) continue;
                lines.Add(line);
                if (lines.Count > count * 2) lines.RemoveRange(0, lines.Count - count);
            }
        }
        var results = new List<TargetRunResult>();
        foreach (var l in Enumerable.Reverse(lines).Take(count))
        {
            try
            {
                var r = JsonSerializer.Deserialize<TargetRunResult>(l, JsonStore.Options);
                if (r is not null) results.Add(r);
            }
            catch (JsonException) { /* a damaged line is skipped */ }
        }
        return results;
    }
}
