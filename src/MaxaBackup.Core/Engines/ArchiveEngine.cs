using System.Text.Json.Serialization;
using MaxaBackup.Core.Hashing;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Model;
using MaxaBackup.Core.Scanning;

namespace MaxaBackup.Core.Engines;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ArchiveKind { Full, Incremental, Differential }

/// <summary>Written next to every archive as &lt;archive&gt;.json: what is inside and what was deleted.</summary>
public sealed class ArchiveManifest
{
    public ArchiveKind Kind { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string JobName { get; set; } = "";

    /// <summary>The full archive this one builds on (null for a full archive).</summary>
    public string? FullArchive { get; set; }

    /// <summary>False when nothing was added and only deletions are recorded (no .7z file).</summary>
    public bool HasArchive { get; set; } = true;

    public Dictionary<string, IndexEntry> Files { get; set; } = IndexUtil.NewMap();

    /// <summary>Relative path in our index → path inside the 7z archive.</summary>
    public Dictionary<string, string> ArchivePaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files deleted since the base (previous archive for incremental, full for differential).</summary>
    public List<string> Deleted { get; set; } = new();
}

public sealed class ArchiveChain
{
    public string Full { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public List<string> Parts { get; set; } = new();
}

public sealed class ArchiveState
{
    public int Version { get; set; } = 1;
    public List<ArchiveChain> Chains { get; set; } = new();
    public Dictionary<string, IndexEntry> LastFull { get; set; } = IndexUtil.NewMap();
    public Dictionary<string, IndexEntry> Last { get; set; } = IndexUtil.NewMap();
}

/// <summary>
/// 7-Zip methods: full, incremental and differential. Layout inside the task folder:
///   archives\&lt;task&gt;_20261206-020000_full.7z (+ .json manifest)
///   _maxabackup\archive-state.json
/// Every archive is tested by 7-Zip and the CRC of every file in it is compared with the source.
/// </summary>
public sealed class ArchiveEngine : IBackupEngine
{
    public const string ArchivesFolder = "archives";

    public static string StatePath(string jobFolder) => Path.Combine(jobFolder, MirrorEngine.MetaFolder, "archive-state.json");
    public static string ManifestPath(string archivePath) => archivePath + ".json";

    public static ArchiveState LoadState(string jobFolder)
    {
        var state = JsonStore.Load<ArchiveState>(StatePath(jobFolder)) ?? new ArchiveState();
        state.LastFull = IndexUtil.NewMap(state.LastFull);
        state.Last = IndexUtil.NewMap(state.Last);
        IndexUtil.RequireInside(state.Chains.SelectMany(c => c.Parts.Prepend(c.Full)));
        return state;
    }

    public static ArchiveManifest? LoadManifest(string archivePath)
    {
        var m = JsonStore.Load<ArchiveManifest>(ManifestPath(archivePath));
        if (m is null) return null;
        m.Files = IndexUtil.NewMap(m.Files);
        m.ArchivePaths = new Dictionary<string, string>(m.ArchivePaths, StringComparer.OrdinalIgnoreCase);
        IndexUtil.RequireInside(m.Files.Keys.Concat(m.ArchivePaths.Values));
        return m;
    }

    private static SevenZip Tool(EngineContext ctx) => SevenZip.Locate(ctx.Settings.SevenZipPath);
    private static string? Password(EngineContext ctx) => SecretProtector.Unprotect(ctx.Target.ArchivePasswordProtected);

    internal static ArchiveKind DecideKind(BackupTarget target, ArchiveState state, string archivesDir, DateTime nowUtc)
    {
        if (target.Method == BackupMethod.FullArchive) return ArchiveKind.Full;
        if (state.Chains.Count == 0) return ArchiveKind.Full;
        var last = state.Chains[^1];
        if (!File.Exists(Path.Combine(archivesDir, last.Full))) return ArchiveKind.Full;
        if ((nowUtc - last.CreatedUtc).TotalDays >= Math.Max(1, target.FullEveryDays)) return ArchiveKind.Full;
        return target.Method == BackupMethod.DifferentialArchive ? ArchiveKind.Differential : ArchiveKind.Incremental;
    }

    public void Run(EngineContext ctx, ScanResult scan, TargetRunResult result, CancellationToken ct)
    {
        var archivesDir = Path.Combine(ctx.JobFolder, ArchivesFolder);
        Directory.CreateDirectory(archivesDir);
        Directory.CreateDirectory(Path.Combine(ctx.JobFolder, MirrorEngine.MetaFolder));

        var state = LoadState(ctx.JobFolder);
        var now = DateTime.UtcNow;
        var kind = DecideKind(ctx.Target, state, archivesDir, now);
        result.FilesScanned = scan.Files.Count;

        var baseline = kind switch
        {
            ArchiveKind.Incremental => state.Last,
            ArchiveKind.Differential => state.LastFull,
            _ => IndexUtil.NewMap(),
        };
        var changed = scan.Files.Values
            .Where(f => !baseline.TryGetValue(f.RelativePath, out var e) || !e.SameAs(f))
            .OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var deleted = kind == ArchiveKind.Full
            ? new List<string>()
            : baseline.Keys.Where(k => !scan.Files.ContainsKey(k) && scan.CanTreatAsDeleted(k)).OrderBy(k => k).ToList();
        result.FilesUnchanged = scan.Files.Count - changed.Count;

        if (kind != ArchiveKind.Full && changed.Count == 0 && deleted.Count == 0)
        {
            result.Messages.Add("No changes since the last backup; no archive was written.");
            return;
        }

        // 1) Fingerprint every file that goes in. A file that cannot be read is listed as skipped.
        var progress = ctx.Progress;
        progress.Phase(Running.ProgressPhase.Reading, changed.Count, changed.Sum(f => f.Length));
        var included = new Dictionary<string, (ScannedFile File, FileFingerprint Fp)>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in changed)
        {
            ct.ThrowIfCancellationRequested();
            progress.Current(f.RelativePath);
            try
            {
                included[f.RelativePath] = (f, FileHasher.Compute(ctx.MapSource(f.FullPath), ct, progress.FileBytes));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.SkippedFiles.Add($"{f.RelativePath}: {ex.Message}");
            }
            progress.Done(f.Length);
        }
        if (kind == ArchiveKind.Full && included.Count == 0)
        {
            result.Errors.Add("There is nothing to archive (no readable files in the source folders).");
            return;
        }

        var suffix = kind switch { ArchiveKind.Full => "full", ArchiveKind.Incremental => "incr", _ => "diff" };
        var name = $"{NameUtil.SafeFileName(ctx.Job.Name)}_{NameUtil.Timestamp(now)}_{suffix}.7z";
        var finalPath = UniquePath(Path.Combine(archivesDir, name));
        name = Path.GetFileName(finalPath);
        var manifest = new ArchiveManifest
        {
            Kind = kind,
            CreatedUtc = now,
            JobName = ctx.Job.Name,
            FullArchive = kind == ArchiveKind.Full ? null : state.Chains[^1].Full,
            Deleted = deleted,
            HasArchive = included.Count > 0,
        };

        // Files that changed while they were archived: what is recorded is the CRC of what is really inside.
        var changedInside = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (included.Count > 0)
        {
            if (!WriteAndVerify(ctx, scan, included, finalPath, manifest, changedInside, result, ct)) return;
        }

        foreach (var (rel, item) in included)
        {
            manifest.Files[rel] = new IndexEntry
            {
                Length = item.Fp.Length,
                LastWriteUtc = item.File.LastWriteUtc,
                Sha256 = changedInside.ContainsKey(rel) ? "" : item.Fp.Sha256,
                Crc32 = changedInside.TryGetValue(rel, out var inside) ? inside : item.Fp.Crc32,
            };
            result.BytesCopied += item.Fp.Length;
        }
        result.FilesCopied = included.Count;
        result.FilesRemoved = deleted.Count;
        JsonStore.Save(ManifestPath(finalPath), manifest);
        result.ArchiveFile = included.Count > 0 ? finalPath : ManifestPath(finalPath);

        // 2) Update the chain and the indexes the next run compares with.
        if (kind == ArchiveKind.Full)
        {
            state.Chains.Add(new ArchiveChain { Full = name, CreatedUtc = now });
            state.LastFull = IndexUtil.NewMap(manifest.Files);
            state.Last = IndexUtil.NewMap(manifest.Files);
        }
        else
        {
            state.Chains[^1].Parts.Add(name);
            foreach (var (rel, e) in manifest.Files) state.Last[rel] = e;
            foreach (var rel in deleted) state.Last.Remove(rel);
        }
        JsonStore.Save(StatePath(ctx.JobFolder), state);

        var removed = ApplyRetention(archivesDir, state, ctx.Target.VersionsToKeep);
        if (removed > 0)
        {
            JsonStore.Save(StatePath(ctx.JobFolder), state);
            result.Messages.Add($"Old archive chains removed: {removed}");
        }
        result.Messages.Add($"{kind} archive: {name}");
    }

    private static bool WriteAndVerify(EngineContext ctx, ScanResult scan,
        Dictionary<string, (ScannedFile File, FileFingerprint Fp)> included,
        string finalPath, ArchiveManifest manifest, Dictionary<string, uint> changedInside, TargetRunResult result, CancellationToken ct)
    {
        var tool = Tool(ctx);
        var password = Password(ctx);
        var temp = finalPath + ".mbpart";
        try
        {
            // Files are stored as "<folder name>/sub/file", relative to the parent of each source folder.
            var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var archiveToRel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in scan.Roots)
            {
                // The names come from the real folder, also when the files are read from a snapshot (0.8.0).
                var realRoot = root.FullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var parent = Path.GetDirectoryName(realRoot);
                var workDir = ctx.MapSource(string.IsNullOrEmpty(parent) ? realRoot + Path.DirectorySeparatorChar : parent);
                var folderName = string.IsNullOrEmpty(parent) ? "" : Path.GetFileName(realRoot);
                var mine = root.IsFile ? included.Keys.Where(k => k.Equals(root.Name, StringComparison.OrdinalIgnoreCase))
                    : included.Keys.Where(k => k.StartsWith(root.Name + "/", StringComparison.OrdinalIgnoreCase));
                foreach (var rel in mine)
                {
                    var rest = root.IsFile ? "" : rel[(root.Name.Length + 1)..];
                    var entry = root.IsFile ? folderName : folderName.Length == 0 ? rest : folderName + "/" + rest;
                    if (!archiveToRel.TryAdd(entry, rel))
                    {
                        result.Errors.Add($"Two sources have the same name; \"{entry}\" would be stored twice. Rename one of them or use separate tasks.");
                        return false;
                    }
                    manifest.ArchivePaths[rel] = entry;
                    if (!groups.TryGetValue(workDir, out var list)) groups[workDir] = list = new List<string>();
                    list.Add(IndexUtil.ToLocal(entry));
                }
            }

            // 7-Zip reports its percent per call; with several source folders (groups) the percents are joined.
            // Its file counter runs ahead of the packing (it counts files read into the buffer), so only
            // the percent and the size are shown.
            var progress = ctx.Progress;
            var totalBytes = included.Values.Sum(i => i.Fp.Length);
            progress.Phase(Running.ProgressPhase.Archiving, 0, totalBytes);
            long bytesBefore = 0;
            foreach (var (workDir, entries) in groups)
            {
                ct.ThrowIfCancellationRequested();
                var groupBytes = entries.Sum(e => included[archiveToRel[IndexUtil.ToRelative(e)]].Fp.Length);
                var startBytes = bytesBefore;
                var r = tool.Add(temp, new SevenZip.AddGroup(workDir, entries), ctx.Target.CompressionLevel, password, ct,
                    (percent, _, current) => progress.Percent(
                        totalBytes > 0 ? (int)((startBytes + groupBytes * percent / 100) * 100 / totalBytes) : percent,
                        null, current));
                bytesBefore += groupBytes;
                if (!r.Ok)
                {
                    result.Errors.Add($"7-Zip failed (code {r.ExitCode}): {Tail(r.Error + r.Output)}");
                    return false;
                }
                if (r.ExitCode == 1) result.Warnings.Add($"7-Zip warning: {Tail(r.Error + r.Output)}");
            }

            // Mandatory check 1: 7-Zip unpacks every file in memory and checks it.
            progress.Phase(Running.ProgressPhase.Testing, 0, totalBytes);
            progress.Current(Path.GetFileName(finalPath));
            var test = tool.Test(temp, password, ct, (percent, _, _) => progress.Percent(percent, null, null));
            if (test.ExitCode != 0)
            {
                result.Errors.Add($"The archive failed the 7-Zip test (code {test.ExitCode}): {Tail(test.Error + test.Output)}");
                return false;
            }

            // Mandatory check 2: the CRC of every file in the archive equals the CRC of the source we read.
            progress.Phase(Running.ProgressPhase.Checking);
            var crcs = tool.ListCrc(temp, password, ct);
            foreach (var (rel, item) in included)
            {
                var entry = manifest.ArchivePaths[rel];
                if (!crcs.TryGetValue(entry, out var crc))
                {
                    result.Errors.Add($"{rel}: missing in the archive");
                    continue;
                }
                if (crc != item.Fp.Crc32)
                {
                    var info = new FileInfo(ctx.MapSource(item.File.FullPath));
                    if (info.Exists && (info.LastWriteTimeUtc != item.File.LastWriteUtc || info.Length != item.File.Length))
                    {
                        changedInside[rel] = crc ?? 0;
                        result.Warnings.Add($"{rel}: the file changed while it was being archived; it will be archived again next time");
                    }
                    else
                        result.Errors.Add($"{rel}: the archived file does not match the source");
                }
            }
            if (result.Errors.Count > 0) return false;

            // Hours of work are not lost because a NAS refuses for a moment (0.5.1).
            new DestinationRetry().Do(() => File.Move(temp, finalPath), ct);
            return true;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>Keeps the newest <paramref name="keep"/> chains (a full archive with its parts).</summary>
    internal static int ApplyRetention(string archivesDir, ArchiveState state, int keep)
    {
        keep = Math.Max(1, keep);
        var removed = 0;
        while (state.Chains.Count > keep)
        {
            var chain = state.Chains[0];
            foreach (var file in chain.Parts.Prepend(chain.Full))
            {
                var path = Path.Combine(archivesDir, file);
                TryDelete(path);
                TryDelete(ManifestPath(path));
            }
            state.Chains.RemoveAt(0);
            removed++;
        }
        return removed;
    }

    public void Verify(EngineContext ctx, TargetRunResult result, CancellationToken ct)
    {
        var archivesDir = Path.Combine(ctx.JobFolder, ArchivesFolder);
        var state = LoadState(ctx.JobFolder);
        var tool = Tool(ctx);
        var password = Password(ctx);
        var files = state.Chains.SelectMany(c => c.Parts.Prepend(c.Full)).ToList();
        var progress = ctx.Progress;
        progress.Phase(Running.ProgressPhase.Verifying, files.Count);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            progress.Current(file);
            progress.Done(0);
            var path = Path.Combine(archivesDir, file);
            var manifest = LoadManifest(path);
            if (manifest is null) { result.Errors.Add($"{file}: manifest missing"); continue; }
            if (!manifest.HasArchive) continue;
            if (!File.Exists(path)) { result.Errors.Add($"{file}: archive missing"); continue; }
            var test = tool.Test(path, password, ct);
            if (test.ExitCode != 0) { result.Errors.Add($"{file}: failed the 7-Zip test"); continue; }
            var crcs = tool.ListCrc(path, password, ct);
            foreach (var (rel, entry) in manifest.Files)
            {
                result.FilesScanned++;
                if (!manifest.ArchivePaths.TryGetValue(rel, out var inArchive) || !crcs.TryGetValue(inArchive, out var crc) || crc != entry.Crc32)
                    result.Errors.Add($"{file}: {rel} does not match");
                else result.FilesUnchanged++;
            }
        }
    }

    public void RestoreTest(EngineContext ctx, int sampleSize, TargetRunResult result, CancellationToken ct)
    {
        var archivesDir = Path.Combine(ctx.JobFolder, ArchivesFolder);
        var state = LoadState(ctx.JobFolder);
        if (state.Chains.Count == 0) { result.Warnings.Add("No archives yet."); return; }
        var chain = state.Chains[^1];
        var parts = chain.Parts.AsEnumerable().Reverse().Append(chain.Full)
            .Select(f => (File: Path.Combine(archivesDir, f), Manifest: LoadManifest(Path.Combine(archivesDir, f))))
            .Where(p => p.Manifest is { HasArchive: true })
            .ToList();
        var tool = Tool(ctx);
        var password = Password(ctx);
        var temp = Directory.CreateTempSubdirectory("MaxaBackup-restoretest-").FullName;
        try
        {
            var sample = state.Last.Keys.OrderBy(_ => Random.Shared.Next()).Take(sampleSize).ToList();
            ctx.Progress.Phase(Running.ProgressPhase.RestoreTest, sample.Count);
            foreach (var rel in sample)
            {
                ct.ThrowIfCancellationRequested();
                ctx.Progress.Current(rel);
                ctx.Progress.Done(0);
                // The newest archive of the chain that contains the file holds its latest version.
                var holder = parts.FirstOrDefault(p => p.Manifest!.Files.ContainsKey(rel));
                if (holder.Manifest is null) { result.Errors.Add($"{rel}: not found in the archives"); continue; }
                var inArchive = holder.Manifest.ArchivePaths[rel];
                var r = tool.Extract(holder.File, temp, password, new[] { IndexUtil.ToLocal(inArchive) }, ct);
                var restored = Path.Combine(temp, IndexUtil.ToLocal(inArchive));
                if (r.ExitCode != 0 || !File.Exists(restored)) { result.Errors.Add($"{rel}: could not be restored"); continue; }
                if (!holder.Manifest.Files[rel].Matches(FileHasher.Compute(restored, ct)))
                    result.Errors.Add($"{rel}: restored file does not match");
                else result.FilesCopied++;
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path) && !File.Exists(ManifestPath(path))) return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        for (var i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{stem}-{i}.7z");
            if (!File.Exists(p) && !File.Exists(ManifestPath(p))) return p;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Tail(string text)
    {
        var t = text.Trim();
        return t.Length <= 400 ? t : "…" + t[^400..];
    }
}
