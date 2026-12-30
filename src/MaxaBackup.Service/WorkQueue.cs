using System.Collections.Concurrent;
using System.Threading.Channels;
using MaxaBackup.Core.Running;

namespace MaxaBackup.Service;

public sealed record WorkItem(Guid JobId, Guid TargetId, TargetOperation Operation, string Reason)
{
    public string Key => $"{TargetId}:{Operation}";
}

/// <summary>Backups run one after another (two backups at once would slow both and fight for the disk).</summary>
public sealed class WorkQueue
{
    private readonly Channel<WorkItem> _channel = Channel.CreateUnbounded<WorkItem>();
    private readonly ConcurrentDictionary<string, WorkItem> _pending = new();

    public string? Running { get; set; }

    /// <summary>The progress of the running item (0.2.5), read by "status".</summary>
    public RunProgress? Progress { get; set; }

    /// <summary>
    /// The item that runs now. The plan looks every 30 seconds and the last run is written only at the end, so
    /// without this every longer backup and check was queued once more while it ran (fixed in 0.5.0).
    /// </summary>
    private volatile string? _runningKey;

    /// <returns>False when the same target and operation is already waiting or running.</returns>
    public bool Enqueue(WorkItem item)
    {
        if (item.Key == _runningKey) return false;
        if (!_pending.TryAdd(item.Key, item)) return false;
        _channel.Writer.TryWrite(item);
        return true;
    }

    public async ValueTask<WorkItem> DequeueAsync(CancellationToken ct)
    {
        var item = await _channel.Reader.ReadAsync(ct);
        _runningKey = item.Key; // before it leaves the waiting ones, so there is no moment between
        _pending.TryRemove(item.Key, out _);
        return item;
    }

    /// <summary>The item from <see cref="DequeueAsync"/> has ended and its time is written.</summary>
    public void Finished() => _runningKey = null;

    private int _restores;

    /// <summary>A restore runs outside of the queue; an update must not stop it either (0.6.0).</summary>
    public IDisposable Restoring()
    {
        Interlocked.Increment(ref _restores);
        return new RestoreMark(this);
    }

    private sealed class RestoreMark(WorkQueue queue) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Decrement(ref queue._restores); }
    }

    /// <summary>Something runs or waits: no update now.</summary>
    public bool Busy => Volatile.Read(ref _restores) > 0 || _runningKey is not null || !_pending.IsEmpty;

    /// <summary>An update is about to stop the service: nothing new starts until then.</summary>
    public DateTime HoldUntil { get; set; }

    public IReadOnlyList<string> Describe()
    {
        var list = new List<string>();
        if (Running is not null) list.Add("Running: " + Running);
        list.AddRange(_pending.Values.Select(p => $"Waiting: {p.Operation} ({p.Reason})"));
        return list;
    }
}
