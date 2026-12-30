using System.Text.Json.Serialization;

namespace MaxaBackup.Core.Model;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RunStatus
{
    Success,
    /// <summary>Finished, but some files were skipped or something needs attention.</summary>
    Warning,
    Error,
    /// <summary>Not run, e.g. the external disk is not connected.</summary>
    Skipped,
}

/// <summary>The result of one run of one target. One line in the history.</summary>
public sealed class TargetRunResult
{
    public Guid JobId { get; set; }
    public Guid TargetId { get; set; }
    public string JobName { get; set; } = "";
    public string TargetName { get; set; } = "";
    public BackupMethod Method { get; set; }
    public string Operation { get; set; } = "backup";
    public DateTime StartedUtc { get; set; }
    public DateTime FinishedUtc { get; set; }
    public RunStatus Status { get; set; }

    public int FilesScanned { get; set; }
    public int FilesCopied { get; set; }
    public int FilesUnchanged { get; set; }
    public int FilesRemoved { get; set; }
    public long BytesCopied { get; set; }

    /// <summary>For archive methods: the archive written in this run.</summary>
    public string? ArchiveFile { get; set; }

    public List<string> Messages { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> Errors { get; set; } = new();

    /// <summary>Files that could not be read (locked, no permission).</summary>
    public List<string> SkippedFiles { get; set; } = new();

    /// <summary>Times, sizes, processor and memory of the run (0.4.0); null in older history.</summary>
    public Running.RunStats? Stats { get; set; }

    public void Finish()
    {
        FinishedUtc = DateTime.UtcNow;
        if (Status == RunStatus.Skipped) return;
        Status = Errors.Count > 0 ? RunStatus.Error
               : Warnings.Count > 0 || SkippedFiles.Count > 0 ? RunStatus.Warning
               : RunStatus.Success;
    }
}
