using System.Text.Json.Serialization;

namespace MaxaBackup.Core.Running;

/// <summary>What a run is doing now (shown in the window while a backup or check runs).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProgressPhase
{
    Starting,
    /// <summary>Looking for files in the source folders.</summary>
    Scanning,
    /// <summary>Copy of the files: copying new and changed files, each read back and compared.</summary>
    Copying,
    /// <summary>Copy of the files: moving deleted files to _versions, removing old versions.</summary>
    Cleaning,
    /// <summary>Archive: reading the files that go in (fingerprints).</summary>
    Reading,
    /// <summary>Archive: 7-Zip packs the files.</summary>
    Archiving,
    /// <summary>Archive: 7-Zip tests the new archive.</summary>
    Testing,
    /// <summary>Archive: the CRC of every file in the archive is compared with the source.</summary>
    Checking,
    /// <summary>Check of the existing copies.</summary>
    Verifying,
    /// <summary>A few files are restored to a temporary folder and compared.</summary>
    RestoreTest,
}

/// <summary>A snapshot of the progress, sent to the window with "status".</summary>
public sealed class ProgressInfo
{
    /// <summary>Backup, Verify or RestoreTest.</summary>
    public string Operation { get; set; } = "";

    /// <summary>Which task and target run (0.2.7; older services send only the names).</summary>
    public Guid? JobId { get; set; }
    public Guid? TargetId { get; set; }

    public string JobName { get; set; } = "";
    public string TargetName { get; set; } = "";
    public ProgressPhase Phase { get; set; }

    public int FilesDone { get; set; }
    public int FilesTotal { get; set; }
    public long BytesDone { get; set; }
    public long BytesTotal { get; set; }

    /// <summary>Percent reported by 7-Zip (archiving, testing); null otherwise.</summary>
    public int? Percent { get; set; }

    /// <summary>The file (or folder, while scanning) being handled now.</summary>
    public string? Current { get; set; }

    public DateTime StartedUtc { get; set; }
    public DateTime PhaseStartedUtc { get; set; }

    /// <summary>Paused by hand since then (0.5.0); null while it works. Pauses do not count in the times above.</summary>
    public DateTime? PausedUtc { get; set; }

    /// <summary>The clock of the computer that runs it, when this was read (0.5.0).</summary>
    public DateTime? NowUtc { get; set; }

    /// <summary>0..1 when known; null while the total is unknown (scanning).</summary>
    [JsonIgnore]
    public double? Fraction =>
        Percent is { } p ? Math.Clamp(p / 100.0, 0, 1)
        : BytesTotal > 0 ? Math.Clamp((double)BytesDone / BytesTotal, 0, 1)
        : FilesTotal > 0 ? Math.Clamp((double)FilesDone / FilesTotal, 0, 1)
        : null;
}

/// <summary>
/// Progress of one run, written by the engine (one thread) and read by the control server (another).
/// Cheap: a lock around a few fields.
/// </summary>
public sealed class RunProgress
{
    private readonly object _lock = new();
    private readonly ProgressInfo _info = new() { StartedUtc = DateTime.UtcNow, PhaseStartedUtc = DateTime.UtcNow };

    public void Start(string operation, string jobName, string targetName, Guid? jobId = null, Guid? targetId = null)
    {
        lock (_lock)
        {
            _info.Operation = operation;
            _info.JobId = jobId;
            _info.TargetId = targetId;
            _info.JobName = jobName;
            _info.TargetName = targetName;
            _info.StartedUtc = DateTime.UtcNow;
            _phaseTimes.Clear();
            _timing = false;
            _pausedTotal = TimeSpan.Zero;
            SetPhase(ProgressPhase.Starting, 0, 0);
            _timing = true;
        }
    }

    /// <summary>A new step: the counters start from zero.</summary>
    public void Phase(ProgressPhase phase, int filesTotal = 0, long bytesTotal = 0)
    {
        WaitWhilePaused();
        ProgressInfo? ended;
        lock (_lock)
        {
            ended = PhaseEnded is null ? null : SnapshotCore();
            SetPhase(phase, filesTotal, bytesTotal);
        }
        if (ended is not null) PhaseEnded!(ended);
    }

    /// <summary>For the tests: the state of each step when the next one starts.</summary>
    internal Action<ProgressInfo>? PhaseEnded { get; set; }

    // How long each step took (0.4.0): a step that comes again (e.g. archiving two groups) adds up.
    private readonly List<PhaseTime> _phaseTimes = new();
    private bool _timing;

    private void AddPhaseTime(DateTime now)
    {
        var seconds = Math.Max(0, (now - _info.PhaseStartedUtc).TotalSeconds);
        var same = _phaseTimes.FirstOrDefault(p => p.Phase == _info.Phase);
        if (same is not null) same.Seconds += seconds;
        else _phaseTimes.Add(new PhaseTime { Phase = _info.Phase, Seconds = seconds });
    }

    /// <summary>The steps so far with their times, the running one up to now.</summary>
    public List<PhaseTime> PhaseTimes()
    {
        lock (_lock)
        {
            var list = _phaseTimes.Select(p => new PhaseTime { Phase = p.Phase, Seconds = p.Seconds }).ToList();
            if (_timing)
            {
                var seconds = Math.Max(0, ((_info.PausedUtc ?? DateTime.UtcNow) - _info.PhaseStartedUtc).TotalSeconds);
                var same = list.FirstOrDefault(p => p.Phase == _info.Phase);
                if (same is not null) same.Seconds += seconds;
                else list.Add(new PhaseTime { Phase = _info.Phase, Seconds = seconds });
            }
            foreach (var p in list) p.Seconds = Math.Round(p.Seconds, 1);
            return list;
        }
    }

    private void SetPhase(ProgressPhase phase, int filesTotal, long bytesTotal)
    {
        if (_timing) AddPhaseTime(DateTime.UtcNow);
        _info.Phase = phase;
        _info.FilesTotal = filesTotal;
        _info.BytesTotal = bytesTotal;
        _info.FilesDone = 0;
        _info.BytesDone = 0;
        _finishedBytes = 0;
        _info.Percent = null;
        _info.Current = null;
        _info.PhaseStartedUtc = DateTime.UtcNow;
    }

    /// <summary>The file (or folder) being handled now.</summary>
    public void Current(string? current)
    {
        WaitWhilePaused();
        lock (_lock) _info.Current = current;
    }

    /// <summary>Bytes of the finished files; a big file adds its bytes while it is read (<see cref="FileBytes"/>).</summary>
    private long _finishedBytes;

    /// <summary>Inside the current file: how many of its bytes were read so far.</summary>
    public void FileBytes(long readSoFar)
    {
        lock (_lock) _info.BytesDone = _finishedBytes + readSoFar;
        WaitWhilePaused();
    }

    /// <summary>One more file done.</summary>
    public void Done(long bytes)
    {
        lock (_lock)
        {
            _info.FilesDone++;
            _finishedBytes += bytes;
            _info.BytesDone = _finishedBytes;
        }
    }

    /// <summary>Scanning: how many files were found so far.</summary>
    public void Found(int files, long bytes)
    {
        WaitWhilePaused();
        lock (_lock)
        {
            _info.FilesDone = files;
            _info.BytesDone = bytes;
        }
    }

    /// <summary>7-Zip: percent, files finished (if it said) and the file it works on.</summary>
    public void Percent(int percent, int? filesDone, string? current)
    {
        lock (_lock)
        {
            _info.Percent = Math.Clamp(percent, 0, 100);
            if (_info.BytesTotal > 0) _info.BytesDone = _info.BytesTotal * _info.Percent.Value / 100;
            if (filesDone is { } f) _info.FilesDone = f;
            if (!string.IsNullOrEmpty(current)) _info.Current = current;
        }
    }

    public ProgressInfo Snapshot()
    {
        lock (_lock) return SnapshotCore();
    }

    private ProgressInfo SnapshotCore() => new()
    {
        Operation = _info.Operation,
        JobId = _info.JobId,
        TargetId = _info.TargetId,
        JobName = _info.JobName,
        TargetName = _info.TargetName,
        Phase = _info.Phase,
        FilesDone = _info.FilesDone,
        FilesTotal = _info.FilesTotal,
        BytesDone = _info.BytesDone,
        BytesTotal = _info.BytesTotal,
        Percent = _info.Percent,
        Current = _info.Current,
        StartedUtc = _info.StartedUtc,
        PhaseStartedUtc = _info.PhaseStartedUtc,
        PausedUtc = _info.PausedUtc,
        NowUtc = DateTime.UtcNow,
    };

    // ---------- pause (0.5.0) ----------
    // Our own work stops at the next file or block (the engine waits in the calls above); 7-Zip is another
    // process and is suspended by Windows. Nothing is lost: "resume" goes on from the same place.

    private readonly ManualResetEventSlim _go = new(true);
    private readonly List<System.Diagnostics.Process> _processes = new();
    private CancellationToken _stop;
    private TimeSpan _pausedTotal;

    /// <summary>The run on this thread, so the 7-Zip it starts belongs to it (a restore runs outside of it).</summary>
    [ThreadStatic] private static RunProgress? _onThisThread;

    /// <summary>Marks the run of this thread until disposed; stopping the service also ends a pause.</summary>
    internal IDisposable Enter(CancellationToken stop)
    {
        var before = _onThisThread;
        _onThisThread = this;
        _stop = stop;
        return new Scope(() => _onThisThread = before);
    }

    private sealed class Scope(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    private void WaitWhilePaused() => _go.Wait(_stop);

    public bool IsPaused { get { lock (_lock) return _info.PausedUtc is not null; } }

    /// <summary>How long the run stood still, for its history.</summary>
    public TimeSpan PausedTotal { get { lock (_lock) return _pausedTotal; } }

    /// <returns>False when it is already paused.</returns>
    public bool Pause()
    {
        lock (_lock)
        {
            if (_info.PausedUtc is not null) return false;
            _info.PausedUtc = DateTime.UtcNow;
            _go.Reset();
            foreach (var p in _processes) ProcessWatch.Suspend(p);
            return true;
        }
    }

    /// <returns>False when it is not paused.</returns>
    public bool Resume()
    {
        lock (_lock)
        {
            if (_info.PausedUtc is not { } since) return false;
            var stood = DateTime.UtcNow - since;
            _pausedTotal += stood;
            _info.StartedUtc += stood;
            _info.PhaseStartedUtc += stood;
            _info.PausedUtc = null;
            foreach (var p in _processes) ProcessWatch.Resume(p);
            _go.Set();
            return true;
        }
    }

    /// <summary>A 7-Zip just started by the run on this thread; one started during a pause waits at once.</summary>
    internal static RunProgress? Attach(System.Diagnostics.Process process)
    {
        if (_onThisThread is not { } run) return null;
        lock (run._lock)
        {
            run._processes.Add(process);
            if (run._info.PausedUtc is not null) ProcessWatch.Suspend(process);
        }
        return run;
    }

    internal void Detach(System.Diagnostics.Process process)
    {
        lock (_lock) _processes.Remove(process);
    }
}
