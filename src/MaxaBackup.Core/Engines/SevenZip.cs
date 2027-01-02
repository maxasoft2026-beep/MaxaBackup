using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MaxaBackup.Core.Engines;

/// <summary>Runs the 7-Zip command line (7z.exe), the proven archiver chosen for MaxaBackup.</summary>
public sealed class SevenZip
{
    public string ExecutablePath { get; }

    public SevenZip(string executablePath) => ExecutablePath = executablePath;

    /// <summary>Finds 7-Zip: the configured path, the copy bundled next to MaxaBackup, then the system.</summary>
    public static SevenZip Locate(string? configuredPath)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredPath)) candidates.Add(configuredPath);
        var exe = OperatingSystem.IsWindows() ? "7z.exe" : "7z";
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "7-Zip", exe));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, exe));
        if (OperatingSystem.IsWindows())
        {
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"));
        }
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            candidates.Add(Path.Combine(dir, exe));
            if (!OperatingSystem.IsWindows()) candidates.Add(Path.Combine(dir, "7za"));
        }
        var found = candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("7-Zip (7z.exe) was not found.");
        return new SevenZip(found);
    }

    public sealed record Result(int ExitCode, string Output, string Error)
    {
        /// <summary>0 = OK, 1 = warning (e.g. a file could not be read), 2+ = failure.</summary>
        public bool Ok => ExitCode is 0 or 1;
    }

    /// <summary>A group of files that share one working folder: entries are stored relative to it.</summary>
    public sealed record AddGroup(string WorkingDirectory, IReadOnlyList<string> Entries);

    /// <summary>Creates (or adds to) a 7z archive.</summary>
    /// <summary>Progress from 7-Zip: percent, files finished (when it says) and the file it works on.</summary>
    public delegate void ProgressHandler(int percent, int? filesDone, string? current);

    /// <summary>
    /// As many threads as the memory allows (0.9.0): up to 80 % of the memory of the computer, but not more than is free
    /// now, because an archive that pushes other programs out to the disk makes everything slower. 7-Zip has a switch for
    /// this (-mmemuse), but it does not hold when it packs. 0.8.2 took at most 8 threads everywhere, which was slow.
    /// </summary>
    internal static int Threads(int processors, int level, long totalBytes, long freeBytes)
    {
        processors = Math.Max(1, processors);
        if (totalBytes <= 0) return Math.Min(processors, 8); // not known
        const long mb = 1024 * 1024;
        // Measured at level 5: 1122 MB with 4 threads, 3350 MB with 12. The higher levels have bigger dictionaries.
        var perThread = level switch { <= 5 => 290 * mb, 6 => 580 * mb, 7 => 900 * mb, _ => 1600 * mb };
        var allowed = Math.Min(totalBytes / 100 * 80, freeBytes - totalBytes / 100 * 3);
        return (int)Math.Clamp(allowed / perThread, 1, processors);
    }

    private static int ThreadsNow(int level)
    {
        var memory = new Running.Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Running.Native.MEMORYSTATUSEX>() };
        var known = OperatingSystem.IsWindows() && Running.Native.GlobalMemoryStatusEx(ref memory);
        return Threads(Environment.ProcessorCount, level, known ? (long)memory.ullTotalPhys : 0, known ? (long)memory.ullAvailPhys : 0);
    }

    public Result Add(string archivePath, AddGroup group, int level, string? password, CancellationToken ct, ProgressHandler? onProgress = null)
    {
        var listFile = Path.Combine(Path.GetTempPath(), $"maxabackup-{Guid.NewGuid():N}.lst");
        File.WriteAllLines(listFile, group.Entries, new UTF8Encoding(false));
        try
        {
            var args = new List<string>
            {
                "a", "-t7z", archivePath,
                $"-mx={Math.Clamp(level, 0, 9)}",
                $"-mmt={ThreadsNow(Math.Clamp(level, 0, 9))}",
                "-ssw",            // also read files that other programs have open for writing
                "-spd",            // file names are literal, no wildcards
                "-scsUTF-8",       // the list file is UTF-8
                "-bd", "-y",
                "@" + listFile,
            };
            // "-p" alone: 7-Zip asks for the password and reads it from its input.
            if (!string.IsNullOrEmpty(password)) args.AddRange(["-p", "-mhe=on"]);
            return Run(args, group.WorkingDirectory, ct, onProgress, password);
        }
        finally
        {
            File.Delete(listFile);
        }
    }

    /// <summary>Tests the archive (every file is unpacked in memory and its CRC checked).</summary>
    public Result Test(string archivePath, string? password, CancellationToken ct, ProgressHandler? onProgress = null)
    {
        var args = new List<string> { "t", archivePath, "-bd", "-y" };
        return Read(args, password, ct, onProgress);
    }

    /// <summary>Extracts the whole archive (or the listed entries) into a folder, overwriting.</summary>
    public Result Extract(string archivePath, string outputDirectory, string? password, IReadOnlyList<string>? entries, CancellationToken ct)
    {
        var args = new List<string> { "x", archivePath, "-o" + outputDirectory, "-aoa", "-bd", "-y", "-spd" };
        if (entries is { Count: > 0 }) args.AddRange(entries);
        return Read(args, password, ct);
    }

    /// <summary>Lists the files in the archive with their CRC32 (from 7z l -slt).</summary>
    public Dictionary<string, uint?> ListCrc(string archivePath, string? password, CancellationToken ct)
    {
        var args = new List<string> { "l", "-slt", archivePath, "-bd" };
        var r = Read(args, password, ct);
        if (!r.Ok) throw new InvalidOperationException($"7-Zip could not list {archivePath}: {r.Error}{r.Output}");

        var map = new Dictionary<string, uint?>(StringComparer.OrdinalIgnoreCase);
        var afterHeader = false;
        string? path = null;
        uint? crc = null;
        var isFolder = false;
        long? size = null;
        void Flush()
        {
            // An empty file has no CRC in the list ("CRC = "): its CRC32 is 0 (0.2.7; before, every
            // empty file failed the check as "does not match the source").
            if (crc is null && size == 0) crc = 0;
            if (path is not null && !isFolder) map[path.Replace('\\', '/')] = crc;
            path = null; crc = null; isFolder = false; size = null;
        }
        foreach (var raw in r.Output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!afterHeader)
            {
                if (line.StartsWith("----------", StringComparison.Ordinal)) afterHeader = true;
                continue;
            }
            if (line.Length == 0) { Flush(); continue; }
            if (line.StartsWith("Path = ", StringComparison.Ordinal)) { Flush(); path = line[7..]; }
            else if (line.StartsWith("CRC = ", StringComparison.Ordinal))
                crc = uint.TryParse(line[6..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var c) ? c : null;
            else if (line.StartsWith("Size = ", StringComparison.Ordinal))
                size = long.TryParse(line[7..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : null;
            else if (line.StartsWith("Folder = +", StringComparison.Ordinal)) isFolder = true;
            else if (line.StartsWith("Attributes = D", StringComparison.Ordinal)) isFolder = true;
        }
        Flush();
        return map;
    }

    /// <summary>
    /// Opens an existing archive. Without "-p" 7-Zip asks for a password only when the archive has one.
    /// Until 0.8.0 the password was in the command line, where 7-Zip read some characters differently.
    /// </summary>
    private Result Read(List<string> args, string? password, CancellationToken ct, ProgressHandler? onProgress = null)
    {
        var result = Run(args, null, ct, onProgress, password);
        return !result.Ok && OldPassword(password) is { } old && Run(args, null, ct, onProgress, old) is { Ok: true } again ? again : result;
    }

    /// <summary>
    /// The password that archives made before 0.8.0 really have, when it is another one than was typed: a quote, or a
    /// space together with a backslash at the end, was changed on the way through the command line. Null: the same,
    /// or an odd number of quotes – such an archive never passed its check, so there are none.
    /// </summary>
    internal static string? OldPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || !password.Any(c => c == '"' || char.IsWhiteSpace(c)) || password.Count(c => c == '"') % 2 == 1) return null;
        var old = new StringBuilder();
        for (var i = 0; i < password.Length; i++)
        {
            var slashes = 0;
            for (; i < password.Length && password[i] == '\\'; i++) slashes++;
            if (i == password.Length) { old.Append('\\', slashes * 2); break; }
            if (password[i] == '"') old.Append('\\', slashes * 2 + 1); // the quote itself was lost
            else old.Append('\\', slashes).Append(password[i]);
        }
        return old.ToString() == password ? null : old.ToString();
    }

    /// <summary>
    /// One piece of the progress output of 7-Zip (-bsp1), e.g. " 45% 12 + Docs\file.txt" or "  0%".
    /// The pieces are separated by carriage returns. Null when the piece is not progress.
    /// </summary>
    internal static (int Percent, int? FilesDone, string? Current)? ParseProgress(string piece)
    {
        var m = ProgressPattern.Match(piece);
        if (!m.Success) return null;
        var percent = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int? files = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : null;
        var current = m.Groups[3].Value.Trim();
        return (percent, files, current.Length > 0 ? current : null);
    }

    private static readonly System.Text.RegularExpressions.Regex ProgressPattern =
        new(@"^\s*(\d{1,3})%(?:\s+(\d+))?(?:\s+[+\-=UTRAD]\s+(.*))?\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private Result Run(IEnumerable<string> args, string? workingDirectory, CancellationToken ct, ProgressHandler? onProgress = null, string? password = null)
    {
        // The input and the output in UTF-8 (0.2.6): without it 7-Zip writes names in the console code page
        // (866 on a Bulgarian Windows), Cyrillic names come back broken and the archive check fails.
        args = args.Append("-sccUTF-8");
        if (onProgress is not null)
        {
            // Progress goes to the output (-bsp1); -bd would switch it off.
            args = args.Where(a => a != "-bd").Append("-bsp1").ToList();
        }
        var psi = new ProcessStartInfo(ExecutablePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (workingDirectory is not null) psi.WorkingDirectory = workingDirectory;
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start 7-Zip.");
        // Its processor time, memory and disk work count in the statistics of the run (0.4.0).
        Running.ProcessWatch.Started(process);
        // A pause of the run suspends it too (0.5.0).
        var run = Running.RunProgress.Attach(process);
        try
        {
            return Wait(process, onProgress, ct, password);
        }
        finally
        {
            run?.Detach(process);
            Running.ProcessWatch.Ended(process);
        }
    }

    private static Result Wait(Process process, ProgressHandler? onProgress, CancellationToken ct, string? password)
    {
        try
        {
            // Through the input and not in the command line, which every program on the computer can read (0.8.0).
            if (!string.IsNullOrEmpty(password)) process.StandardInput.Write(password + "\n");
            process.StandardInput.Close(); // never wait for a question on the console
        }
        catch (IOException) { /* 7-Zip ended before it asked; its exit code says why */ }
        var stdout = onProgress is null
            ? process.StandardOutput.ReadToEndAsync(ct)
            : Task.Run(() => ReadWithProgress(process.StandardOutput, onProgress), ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            process.WaitForExitAsync(ct).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }
        return new Result(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    /// <summary>Reads the output, reports the progress pieces and keeps the rest (for error messages).</summary>
    private static string ReadWithProgress(StreamReader reader, ProgressHandler onProgress)
    {
        var kept = new StringBuilder();
        var piece = new StringBuilder();
        var buffer = new char[4096];
        int read;
        void Flush(char end)
        {
            var text = piece.ToString();
            piece.Clear();
            if (ParseProgress(text) is { } p)
            {
                try { onProgress(p.Percent, p.FilesDone, p.Current); } catch { /* progress must never break a backup */ }
                return;
            }
            if (text.Trim().Length == 0 && end != '\n') return;
            kept.Append(text);
            if (end == '\n') kept.Append('\n');
        }
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                var c = buffer[i];
                if (c is '\r' or '\n' or '\b') Flush(c);
                else piece.Append(c);
            }
        }
        Flush('\n');
        return kept.ToString();
    }
}
