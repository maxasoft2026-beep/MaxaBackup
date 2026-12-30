using System.Text.Json.Serialization;

namespace MaxaBackup.Core.Model;

/// <summary>Where a target writes its copies.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DestinationKind
{
    /// <summary>A folder on a disk of this machine (another internal disk or partition).</summary>
    LocalFolder,
    /// <summary>An external (USB) disk, recognised by its volume serial number, not by its letter.</summary>
    ExternalDrive,
    /// <summary>A network folder (NAS), \\server\share\folder, with its own user name and password.</summary>
    NetworkShare,
    /// <summary>The folder of "Google Drive for desktop", e.g. G:\My Drive\Backup.</summary>
    GoogleDrive,
}

/// <summary>How a target stores the copies.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackupMethod
{
    /// <summary>Plain copy of the files; only new and changed files are copied; old versions go to _versions.</summary>
    Mirror,
    /// <summary>A full 7-Zip archive on every run.</summary>
    FullArchive,
    /// <summary>A full 7-Zip archive, then archives with the changes since the previous run.</summary>
    IncrementalArchive,
    /// <summary>A full 7-Zip archive, then archives with the changes since the last full one.</summary>
    DifferentialArchive,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScheduleKind
{
    /// <summary>Only when started by hand.</summary>
    Manual,
    /// <summary>Every N minutes.</summary>
    Interval,
    /// <summary>Every day at a given time.</summary>
    Daily,
    /// <summary>On chosen days of the week at a given time.</summary>
    Weekly,
    /// <summary>When the external disk is connected (ExternalDrive targets only).</summary>
    OnDriveConnected,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NotifyLevel
{
    ErrorsOnly,
    ErrorsAndWarnings,
    Always,
}

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    /// <summary>A code from Texts.Languages; "en" when nothing was chosen.</summary>
    public string Language { get; set; } = "en";

    public List<BackupJob> Jobs { get; set; } = new();

    public EmailSettings Email { get; set; } = new();

    /// <summary>Optional path to 7z.exe. Empty: the 7-Zip bundled with MaxaBackup.</summary>
    public string? SevenZipPath { get; set; }

    /// <summary>How often the older copies are read again and checked (days).</summary>
    public int VerifyOldCopiesEveryDays { get; set; } = 7;

    /// <summary>How often a few random files are restored to a temporary folder and compared (days).</summary>
    public int RestoreTestEveryDays { get; set; } = 30;

    /// <summary>Days between checks of the older copies of a task: its own value or this computer's default (0.2.7).</summary>
    public int VerifyDaysFor(BackupJob job) => job.VerifyOldCopiesEveryDays ?? VerifyOldCopiesEveryDays;

    /// <summary>Days between restore tests of a task: its own value or this computer's default (0.2.7).</summary>
    public int RestoreTestDaysFor(BackupJob job) => job.RestoreTestEveryDays ?? RestoreTestEveryDays;
}

/// <summary>A backup task: which folders, and the list of targets (place + method) they are copied to.</summary>
public sealed class BackupJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public List<string> Sources { get; set; } = new();
    public ExclusionSettings Exclusions { get; set; } = new();

    /// <summary>One task can have several targets, each with its own place, method, versions and schedule.</summary>
    public List<BackupTarget> Targets { get; set; } = new();

    /// <summary>Own period for checking the older copies (days, 0 = never); null: the computer's default.</summary>
    public int? VerifyOldCopiesEveryDays { get; set; }

    /// <summary>Own period for the restore test (days, 0 = never); null: the computer's default.</summary>
    public int? RestoreTestEveryDays { get; set; }
}

/// <summary>One place and one method for a task, e.g. "Mirror to the NAS every hour".</summary>
public sealed class BackupTarget
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DestinationKind Kind { get; set; } = DestinationKind.LocalFolder;

    /// <summary>Folder for the copies. For ExternalDrive: the folder on the disk, e.g. "Backup" or "E:\Backup".</summary>
    public string Path { get; set; } = "";

    public BackupMethod Method { get; set; } = BackupMethod.Mirror;

    /// <summary>Mirror: old versions kept for each file. Archives: number of full chains kept.</summary>
    public int VersionsToKeep { get; set; } = 5;

    /// <summary>Mirror: how many days a deleted file is still kept in _versions.</summary>
    public int DeletedRetentionDays { get; set; } = 30;

    /// <summary>Incremental/differential archives: a new full archive after this many days.</summary>
    public int FullEveryDays { get; set; } = 7;

    /// <summary>7-Zip compression level 0–9.</summary>
    public int CompressionLevel { get; set; } = 5;

    /// <summary>Optional archive password (AES-256), stored encrypted.</summary>
    public string? ArchivePasswordProtected { get; set; }

    /// <summary>NetworkShare: user name for the NAS (the program connects without a drive letter).</summary>
    public string? NetworkUser { get; set; }

    /// <summary>NetworkShare: password, stored encrypted (DPAPI, local machine).</summary>
    public string? NetworkPasswordProtected { get; set; }

    /// <summary>ExternalDrive: volume serial number of the disk, e.g. "1A2B-3C4D".</summary>
    public string? VolumeSerial { get; set; }

    /// <summary>The place is a memory stick (0.8.0): the task is marked while it has no other place. Null: chosen before 0.8.0.</summary>
    public bool? OnFlash { get; set; }

    /// <summary>Use a Windows volume snapshot (VSS) so open files can be copied.</summary>
    public bool UseSnapshot { get; set; } = true;

    public Schedule Schedule { get; set; } = new();

    /// <summary>
    /// A new archive password typed in the window, on its way to the service. DPAPI keys belong to one
    /// computer, so a remote window cannot encrypt it: the service encrypts it and clears this field
    /// before anything is written to disk.
    /// </summary>
    public string? ArchivePasswordNew { get; set; }

    /// <summary>A new NAS password on its way to the service (see ArchivePasswordNew).</summary>
    public string? NetworkPasswordNew { get; set; }
}

public sealed class Schedule
{
    public ScheduleKind Kind { get; set; } = ScheduleKind.Manual;
    public int IntervalMinutes { get; set; } = 60;

    /// <summary>Local time of day for Daily/Weekly, "HH:mm".</summary>
    public string Time { get; set; } = "02:00";

    public List<DayOfWeek> Days { get; set; } = new();
}

public sealed class ExclusionSettings
{
    /// <summary>Skip the built-in list of junk (Office temp files, Thumbs.db, Temp, node_modules ...).</summary>
    public bool UseDefaults { get; set; } = true;

    /// <summary>User rules: "*.iso", "Archive 2015/", "Projects/*/bin/".</summary>
    public List<string> Patterns { get; set; } = new();

    /// <summary>Skip files larger than this (MB). Null: no limit.</summary>
    public long? MaxFileSizeMb { get; set; }
}

public sealed class EmailSettings
{
    public bool Enabled { get; set; }
    public string SmtpHost { get; set; } = "";
    public int Port { get; set; } = 587;
    public bool UseSsl { get; set; } = true;
    public string UserName { get; set; } = "";
    public string? PasswordProtected { get; set; }

    /// <summary>A new password on its way to the service, encrypted there (see BackupTarget.ArchivePasswordNew).</summary>
    public string? PasswordNew { get; set; }

    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public NotifyLevel Level { get; set; } = NotifyLevel.ErrorsOnly;

    /// <summary>A short report every day (0.8.0): when it does not come, the computer or the service has stopped.</summary>
    public bool DailySummary { get; set; }

    /// <summary>Local time of the daily report, "HH:mm".</summary>
    public string DailySummaryTime { get; set; } = "08:00";

    /// <summary>Warn when a planned target has had no successful backup for this many hours (0 = never).</summary>
    public int AlertIfNoSuccessHours { get; set; } = 48;
}
