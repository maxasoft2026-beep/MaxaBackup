using System.Text.Json.Serialization;

namespace MaxaBackup.Core.Health;

/// <summary>The light of a computer: the worst of its findings that nobody has marked as known.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HealthLevel { Good, Hint, Warning, Problem }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ArrayState { Good, Rebuilding, Degraded, Failed, Unknown }

/// <summary>A physical disk as Windows shows it. A null value means "cannot be read", never "in order".</summary>
public sealed class DiskStatus
{
    public string Key { get; set; } = "";
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public long SizeBytes { get; set; }
    public bool Removable { get; set; }

    /// <summary>Behind a RAID controller or its driver: Windows may see less than the controller knows.</summary>
    public bool BehindController { get; set; }

    /// <summary>Windows' own verdict: 0 healthy, 1 warning, 2 unhealthy.</summary>
    public int? WindowsHealth { get; set; }
    public bool? PredictsFailure { get; set; }
    public long? Reallocated { get; set; }
    public long? Pending { get; set; }
    public long? Uncorrectable { get; set; }
    public long? CableErrors { get; set; }

    /// <summary>"C:, E:"</summary>
    public string Letters { get; set; } = "";

    [JsonIgnore] public bool Readable => WindowsHealth is not null || PredictsFailure is not null;
    [JsonIgnore] public string Shown => $"{Name}{(Letters.Length > 0 ? $" ({Letters})" : "")}";
}

/// <summary>A RAID made by Windows: a mirror and its kind on dynamic disks, or a Storage Space.</summary>
public sealed class ArrayStatus
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>"Mirror", "Parity", "Stripe", "Span" or "Simple".</summary>
    public string Kind { get; set; } = "";
    public ArrayState State { get; set; }

    /// <summary>It goes on working when one disk fails.</summary>
    [JsonIgnore] public bool Protects => Kind is "Mirror" or "Parity";
}

public sealed class VolumeStatus
{
    public string Key { get; set; } = "";
    public string Letter { get; set; } = "";
    public string Label { get; set; } = "";
    public uint Serial { get; set; }
    public long SizeBytes { get; set; }
    public bool System { get; set; }

    /// <summary>The physical disks it lies on (their Index).</summary>
    public List<int> Disks { get; set; } = new();
}

/// <summary>What was read in one check, before any judgement.</summary>
public sealed class DiskProbe
{
    public List<DiskStatus> Disks { get; set; } = new();
    public List<ArrayStatus> Arrays { get; set; } = new();
    public List<VolumeStatus> Volumes { get; set; } = new();

    /// <summary>False when a part could not be asked: then nothing of it is taken as missing.</summary>
    public bool DisksRead { get; set; }
    public bool ArraysRead { get; set; }
    public bool VolumesRead { get; set; }
}

/// <summary>One thing to know, as a code and its values: the window and the mail put it in the language of the user.</summary>
public sealed class HealthFinding
{
    public HealthLevel Level { get; set; }
    public string Code { get; set; } = "";
    public List<string> Values { get; set; } = new();

    /// <summary>What it is about and how bad: "known" and "already mailed" hold only as long as this stays the same.</summary>
    public string Key { get; set; } = "";
    public bool Known { get; set; }
}

public sealed class HealthReport
{
    public DateTime CheckedUtc { get; set; }
    public List<HealthFinding> Findings { get; set; } = new();
    public List<DiskStatus> Disks { get; set; } = new();
    public List<ArrayStatus> Arrays { get; set; } = new();

    /// <summary>What Windows does not show here ("note.nas", …), so nobody takes silence for "in order".</summary>
    public List<HealthFinding> NotVisible { get; set; } = new();

    [JsonIgnore]
    public HealthLevel Level => Findings.Where(f => !f.Known).Select(f => f.Level).DefaultIfEmpty(HealthLevel.Good).Max();
}

/// <summary>How the disks were before (health.json): only so a mirror that disappeared can be missed.</summary>
public sealed class HealthMemory
{
    public Dictionary<string, KnownDisk> Disks { get; set; } = new();
    public Dictionary<string, KnownArray> Arrays { get; set; } = new();
    public HashSet<string> KnownFindings { get; set; } = new();
    public HashSet<string> Mailed { get; set; } = new();
    public HealthReport? Last { get; set; }

    public sealed class KnownDisk
    {
        public string Name { get; set; } = "";
        public bool Removable { get; set; }
        public long? CableErrors { get; set; }
    }

    public sealed class KnownArray
    {
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
    }
}
