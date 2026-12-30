using MaxaBackup.Core.Model;

namespace MaxaBackup.Core.Health;

/// <summary>Turns what was read into findings, compared with how the computer was before (0.7.0). No Windows calls here.</summary>
public static class HealthJudge
{
    /// <summary>A volume without a letter this big is not one of the small ones Windows makes for itself.</summary>
    private const long UnusedFrom = 50L << 30;

    public static HealthReport Judge(DiskProbe probe, HealthMemory memory, AppSettings settings, DateTime nowUtc)
    {
        var report = new HealthReport { CheckedUtc = nowUtc, Disks = probe.Disks, Arrays = probe.Arrays };
        void Add(HealthLevel level, string code, string key, params string[] values) =>
            report.Findings.Add(new HealthFinding { Level = level, Code = code, Key = $"{code}|{key}", Values = values.ToList() });

        foreach (var d in probe.Disks)
        {
            if (d.PredictsFailure == true || d.WindowsHealth == 2) Add(HealthLevel.Problem, "disk.failing", d.Key, d.Shown);
            else if (d.WindowsHealth == 1) Add(HealthLevel.Warning, "disk.warning", d.Key, d.Shown);
            var bad = Math.Max(d.Pending ?? 0, d.Uncorrectable ?? 0);
            if (bad > 0) Add(HealthLevel.Problem, "disk.bad", $"{d.Key}|{bad}", d.Shown, bad.ToString());
            else if (d.Reallocated > 0) Add(HealthLevel.Warning, "disk.realloc", $"{d.Key}|{d.Reallocated}", d.Shown, d.Reallocated.Value.ToString());
            // The counter never goes back: only new errors say something about now.
            if (memory.Disks.TryGetValue(d.Key, out var before) && d.CableErrors is { } cable && before.CableErrors is { } was && cable > was)
                Add(HealthLevel.Warning, "disk.cable", $"{d.Key}|{cable}", d.Shown, (cable - was).ToString());
        }
        if (probe.DisksRead)
            foreach (var (key, known) in memory.Disks.Where(k => !k.Value.Removable && probe.Disks.All(d => d.Key != k.Key)))
                Add(HealthLevel.Problem, "disk.missing", key, known.Name);

        foreach (var a in probe.Arrays)
        {
            if (a.State == ArrayState.Failed) Add(HealthLevel.Problem, "raid.failed", a.Key, a.Name);
            else if (a.State == ArrayState.Degraded) Add(HealthLevel.Problem, "raid.degraded", a.Key, a.Name);
            else if (a.State == ArrayState.Rebuilding) Add(HealthLevel.Warning, "raid.rebuilding", a.Key, a.Name);
        }
        if (probe.ArraysRead)
            foreach (var (key, known) in memory.Arrays.Where(k => probe.Arrays.All(a => a.Key != k.Key)))
                Add(HealthLevel.Problem, "raid.gone", key, known.Name);

        if (probe.VolumesRead)
        {
            // Two volumes with one serial number are the halves of a mirror that was split: each goes its own way since.
            foreach (var twins in probe.Volumes.Where(v => v.Serial != 0 && v.SizeBytes >= 1L << 30).GroupBy(v => (v.Serial, v.SizeBytes)).Where(g => g.Count() > 1))
                Add(HealthLevel.Warning, "raid.split", twins.Key.Serial.ToString("X8"), string.Join(", ", twins.Select(Name).Order(StringComparer.Ordinal)));
            foreach (var v in probe.Volumes.Where(v => v.Letter.Length == 0 && !v.System && v.SizeBytes >= UnusedFrom && v.Disks.Count > 0))
                Add(HealthLevel.Hint, "disk.unused", v.Key, Gigabytes(v.SizeBytes));
            OnlyCopyOnTheSameDisk(probe, settings, Add);
        }

        foreach (var f in report.Findings) f.Known = memory.KnownFindings.Contains(f.Key);
        report.Findings = report.Findings.OrderByDescending(f => f.Level).ToList();

        void Note(string code, params string[] values) => report.NotVisible.Add(new HealthFinding { Code = code, Key = code, Values = values.ToList() });
        if (!probe.DisksRead) Note("note.disks");
        if (!probe.ArraysRead) Note("note.arrays");
        foreach (var d in probe.Disks)
            if (!d.Readable) Note("note.smart", d.Shown);
        if (probe.Disks.Any(d => d.BehindController)) Note("note.controller");
        var nas = settings.Jobs.SelectMany(j => j.Targets).Where(t => t.Kind == DestinationKind.NetworkShare && t.Path.StartsWith(@"\\", StringComparison.Ordinal))
            .Select(t => t.Path.TrimStart('\\').Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (nas.Count > 0) Note("note.nas", string.Join(", ", nas));
        return report;
    }

    private static string Name(VolumeStatus v) => v.Letter.Length > 0 ? v.Letter : $"[{Gigabytes(v.SizeBytes)}]";
    private static string Gigabytes(long bytes) => $"{bytes / 1e9:0} GB";

    /// <summary>A folder whose every copy lies on its own physical disk: when that disk fails, both are gone.</summary>
    private static void OnlyCopyOnTheSameDisk(DiskProbe probe, AppSettings settings, Action<HealthLevel, string, string, string[]> add)
    {
        VolumeStatus? VolumeOf(string path) => path.Length > 1 && path[1] == ':' ? probe.Volumes.FirstOrDefault(v => v.Letter.Equals(path[..2], StringComparison.OrdinalIgnoreCase)) : null;
        var copies = settings.Jobs.Where(j => j.Enabled).SelectMany(j => j.Targets.Where(t => t.Enabled).SelectMany(t => j.Sources.Select(s => (Source: s.TrimEnd('\\'), Target: t, Job: j)))).ToList();
        foreach (var source in copies.GroupBy(c => c.Source, StringComparer.OrdinalIgnoreCase))
        {
            if (VolumeOf(source.Key) is not { Disks.Count: > 0 } from) continue;
            // A mirror already survives one disk.
            if (from.Disks.Count > 1) continue;
            var allHere = source.All(c => c.Target.Kind == DestinationKind.LocalFolder && VolumeOf(c.Target.Path) is { Disks.Count: > 0 } to && to.Disks.All(from.Disks.Contains));
            if (allHere) add(HealthLevel.Hint, "copy.samedisk", source.Key.ToLowerInvariant(), new[] { source.Key, source.First().Job.Name });
        }
    }

    /// <summary>What the next check compares with. A disk or an array that is missing stays remembered until somebody marks it as known.</summary>
    public static void Remember(DiskProbe probe, HealthReport report, HealthMemory memory)
    {
        foreach (var d in probe.Disks)
        {
            if (!memory.Disks.TryGetValue(d.Key, out var known)) memory.Disks[d.Key] = known = new() { CableErrors = d.CableErrors };
            known.Name = d.Shown;
            known.Removable = d.Removable;
            known.CableErrors ??= d.CableErrors;
        }
        foreach (var a in probe.Arrays.Where(a => a.Protects)) memory.Arrays[a.Key] = new() { Name = a.Name, Kind = a.Kind };
        // Gone by itself: if it comes back, it is news again.
        var now = report.Findings.Select(f => f.Key).ToHashSet();
        memory.KnownFindings.IntersectWith(now);
        memory.Mailed.IntersectWith(now);
        memory.Last = report;
    }

    /// <summary>"I know about this": no light and no mail until it changes. What is missing for good is forgotten.</summary>
    public static bool MarkKnown(HealthMemory memory, string key)
    {
        if (memory.Last?.Findings.FirstOrDefault(f => f.Key == key) is not { } finding) return false;
        var about = key[(key.IndexOf('|') + 1)..];
        switch (finding.Code)
        {
            case "disk.missing": memory.Disks.Remove(about); memory.Last.Findings.Remove(finding); break;
            case "raid.gone": memory.Arrays.Remove(about); memory.Last.Findings.Remove(finding); break;
            case "disk.cable":
                // From here on only errors after these count.
                var disk = about[..about.LastIndexOf('|')];
                if (memory.Disks.TryGetValue(disk, out var d)) d.CableErrors = long.Parse(about[(about.LastIndexOf('|') + 1)..]);
                memory.Last.Findings.Remove(finding);
                break;
            default: finding.Known = true; memory.KnownFindings.Add(key); break;
        }
        return true;
    }
}
