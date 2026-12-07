using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CradleToolkit.Mod;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Assets;

/// <summary>
/// Per-user cache of map chip assets (%LOCALAPPDATA%\CradleToolkit\MapAssets\&lt;first 16 hex digits of the chip table SHA1&gt;-f1).
/// The cache is produced by MapAssetExtractor.exe; the format is in sections A and B of .work/map-editor/phase1-contract.md.
/// </summary>
internal static class MapAssetCache
{
    const string CatalogFileName = "catalog.json";
    const string FormatSuffix = "-f1";

    // runs and ExtractionRun's Callers and Listeners are read and written only under gate.
    static readonly object gate = new();
    static readonly Dictionary<string, ExtractionRun> runs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Path of the extractor. When null, uses MapAssetExtractor\MapAssetExtractor.exe next to CradleToolkit.dll.</summary>
    public static string? ExtractorPathOverride { get; set; }

    public static string ExtractorPath
        => ExtractorPathOverride
           ?? Path.Combine(Path.GetDirectoryName(typeof(MapAssetCache).Assembly.Location)!, "MapAssetExtractor", "MapAssetExtractor.exe");

    static string CacheParent
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CradleToolkit", "MapAssets");

    /// <summary>
    /// Cache root folder. One folder per content SHA1 of AliceInCradle_Data\StreamingAssets\m2d\__m2d_chips.dat;
    /// throws FileNotFoundException when the chip table does not exist.
    /// </summary>
    public static string GetCacheRoot(string gameDirectory)
    {
        string chipTable = Path.Combine(GameFolder.Normalize(gameDirectory), "AliceInCradle_Data", "StreamingAssets", "m2d", "__m2d_chips.dat");
        if (!File.Exists(chipTable))
        {
            throw new FileNotFoundException(Strings.Map_MapChipTableNotFoundNot + chipTable, chipTable);
        }

        using SHA1 sha1 = SHA1.Create();
        using FileStream stream = File.OpenRead(chipTable);
        string hex = string.Concat(sha1.ComputeHash(stream).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        return Path.Combine(CacheParent, hex.Substring(0, 16) + FormatSuffix);
    }

    /// <summary>The cache has been extracted (catalog.json exists under the root).</summary>
    public static bool IsReady(string gameDirectory) => File.Exists(Path.Combine(GetCacheRoot(gameDirectory), CatalogFileName));

    /// <summary>
    /// Deletes catalog.json under the cache root so the next EnsureAsync really extracts again (used when catalog.json is corrupt or fails to load).
    /// Leaves it alone and returns false when this process is extracting this root, or when the cross-process lock is unavailable (another extractor is writing a new one).
    /// </summary>
    public static bool DiscardCatalog(string gameDirectory)
    {
        string root = GetCacheRoot(gameDirectory);
        string catalog = Path.Combine(root, CatalogFileName);
        // Check and delete both happen inside gate: otherwise a new extraction could start between the check and the delete.
        lock (gate)
        {
            if (runs.ContainsKey(root) || !File.Exists(catalog))
            {
                return false;
            }

            using FileStream? extractorLock = TryLock(root);
            if (extractorLock == null)
            {
                return false;
            }

            try
            {
                File.Delete(catalog);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Returns the cache root, running the extractor first when there is no cache. Concurrent calls for the same cache folder share one run,
    /// and PROGRESS lines are reported to each caller's progress (posted on the caller's synchronization context).
    /// When all callers cancel, the extractor and its child processes are terminated.
    /// Throws MapAssetException when the extractor's exit code is not 0 or 2, or when there is no catalog.json afterwards.
    /// </summary>
    public static async Task<string> EnsureAsync(string gameDirectory, IProgress<MapAssetProgress>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = GetCacheRoot(gameDirectory);
        if (File.Exists(Path.Combine(root, CatalogFileName)))
        {
            return root;
        }

        ExtractionRun run = Join(root, progress, out bool start);
        if (start)
        {
            _ = RunAsync(run, GameFolder.Normalize(gameDirectory), root);
        }

        try
        {
            return await WaitAsync(run, ct);
        }
        finally
        {
            Leave(run, progress);
        }
    }

    /// <summary>
    /// Registers a call. Joins a pending run for the same root if there is one, otherwise creates a new run (start is true, and the caller starts it).
    /// An old run with no waiters (canceled or about to be) no longer accepts callers; a new run starts the extractor only after the old one ends,
    /// so two processes never write the same .partial folder.
    /// </summary>
    static ExtractionRun Join(string root, IProgress<MapAssetProgress>? progress, out bool start)
    {
        lock (gate)
        {
            ExtractionRun? previous = null;
            if (runs.TryGetValue(root, out ExtractionRun? existing))
            {
                if (existing.Callers > 0)
                {
                    existing.Callers++;
                    if (progress != null)
                    {
                        existing.Listeners.Add(progress);
                    }
                    start = false;
                    return existing;
                }

                previous = existing;
            }

            var run = new ExtractionRun { Previous = previous, Callers = 1 };
            if (progress != null)
            {
                run.Listeners.Add(progress);
            }
            runs[root] = run;
            start = true;
            return run;
        }
    }

    /// <summary>A caller leaves (success, error or cancel). Cancels the run when no waiters are left.</summary>
    static void Leave(ExtractionRun run, IProgress<MapAssetProgress>? progress)
    {
        bool cancel;
        lock (gate)
        {
            run.Callers--;
            if (progress != null)
            {
                run.Listeners.Remove(progress);
            }

            cancel = run.Callers == 0;
        }

        // Cancel runs KillTree synchronously (waits up to 5 seconds for taskkill), so it is outside the lock.
        if (cancel)
        {
            run.Cts.Cancel();
        }
    }

    static async Task<string> WaitAsync(ExtractionRun run, CancellationToken ct)
    {
        var canceled = new TaskCompletionSource<bool>();
        using (ct.Register(() => canceled.TrySetResult(true)))
        {
            await Task.WhenAny(run.Completion.Task, canceled.Task);
        }

        ct.ThrowIfCancellationRequested();
        return await run.Completion.Task;
    }

    static async Task RunAsync(ExtractionRun run, string gameDirectory, string root)
    {
        try
        {
            ExtractionRun? previous = run.Previous;
            run.Previous = null;
            if (previous != null)
            {
                await previous.Ended.Task;
                run.Token.ThrowIfCancellationRequested();
            }

            string catalog = Path.Combine(root, CatalogFileName);
            if (File.Exists(catalog))
            {
                run.Completion.TrySetResult(root);
                return;
            }

            string exe = ExtractorPath;
            if (!File.Exists(exe))
            {
                throw new MapAssetException(Strings.Map_MapAssetExtractorExeNotFound + exe, "");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(root)!);
            (int exitCode, string stderr) = await RunExtractorAsync(run, exe, gameDirectory, root);
            if (exitCode != 0 && exitCode != 2)
            {
                throw new MapAssetException(Strings.Map_MapAssetExtractorFailedExitCode + exitCode + Strings.Map_Symbol, stderr);
            }

            if (!File.Exists(catalog))
            {
                throw new MapAssetException(Strings.Map_MapAssetExtractorFinishedWithoutCatalogJson, stderr);
            }

            run.Completion.TrySetResult(root);
        }
        catch (OperationCanceledException)
        {
            run.Completion.TrySetCanceled();
        }
        catch (Exception ex)
        {
            run.Completion.TrySetException(ex);
        }
        finally
        {
            Finish(root, run);
        }
    }

    /// <summary>The run ended: removes it from the registry (if it is still this run) and notifies later runs waiting for it to exit.</summary>
    static void Finish(string root, ExtractionRun run)
    {
        lock (gate)
        {
            if (runs.TryGetValue(root, out ExtractionRun? current) && current == run)
            {
                runs.Remove(root);
            }
        }
        run.Ended.TrySetResult(true);
    }

    static async Task<(int ExitCode, string Stderr)> RunExtractorAsync(ExtractionRun run, string exe, string gameDirectory, string root)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = Quote(gameDirectory) + " " + Quote(root),
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        var stderr = new StringBuilder();
        var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                ReportLine(run, e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                stderr.AppendLine(e.Data);
            }
        };
        process.Exited += (_, _) => exited.TrySetResult(true);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using (run.Token.Register(() => KillTree(process)))
        {
            await exited.Task;
        }

        // Parameterless WaitForExit waits until the asynchronously read output and error streams are drained.
        process.WaitForExit();
        if (run.Token.IsCancellationRequested)
        {
            DeletePartial(root);
            throw new OperationCanceledException(run.Token);
        }

        return (process.ExitCode, stderr.ToString());
    }

    /// <summary>Parses "PROGRESS &lt;done&gt; &lt;total&gt; &lt;bundle name&gt;"; ignores DONE and other lines.</summary>
    static void ReportLine(ExtractionRun run, string line)
    {
        string[] parts = line.Split(new[] { ' ' }, 4);
        if (parts.Length < 3
            || parts[0] != "PROGRESS"
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int done)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int total))
        {
            return;
        }

        var progress = new MapAssetProgress(done, total, parts.Length == 4 ? parts[3] : "");
        IProgress<MapAssetProgress>[] listeners;
        lock (gate)
        {
            listeners = run.Listeners.ToArray();
        }

        foreach (IProgress<MapAssetProgress> listener in listeners)
        {
            listener.Report(progress);
        }
    }

    /// <summary>Ends the process tree with taskkill /T (net472 has no Process.Kill(entireProcessTree)); ends only this process when taskkill fails.</summary>
    static void KillTree(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            var killInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/T /F /PID " + process.Id)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using Process? killer = Process.Start(killInfo);
            killer?.WaitForExit(5000);
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
        }
    }

    /// <summary>
    /// Deletes the &lt;root&gt;.partial left by the extractor after canceling. If the lock is unavailable, another extractor is using the folder and its .partial must not be deleted.
    /// </summary>
    static void DeletePartial(string root)
    {
        using FileStream? extractorLock = TryLock(root);
        if (extractorLock == null)
        {
            return;
        }

        try
        {
            string partial = root + ".partial";
            if (Directory.Exists(partial))
            {
                Directory.Delete(partial, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Takes &lt;root&gt;.lock exclusively without blocking, mutually exclusive with the extractor (MapAssetExtractor's Program.cs, which also uses root + ".lock").
    /// Returns null when another process holds it. DeleteOnClose removes the lock file on release, leaving nothing behind.
    /// </summary>
    static FileStream? TryLock(string root)
    {
        try
        {
            return new FileStream(root + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Quotes by Windows command-line rules. Trailing backslashes must be doubled, otherwise they swallow the closing quote (as in D:\).</summary>
    static string Quote(string arg) => "\"" + Regex.Replace(arg, @"(\\+)$", "$1$1") + "\"";

    /// <summary>One extraction run, shared by the same root in the registry.</summary>
    sealed class ExtractionRun
    {
        public ExtractionRun()
        {
            Cts = new CancellationTokenSource();
            Token = Cts.Token;
        }

        public CancellationTokenSource Cts { get; }

        public CancellationToken Token { get; }

        /// <summary>Extraction result: the root folder, an exception, or cancellation.</summary>
        public TaskCompletionSource<string> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes after the extractor process ends and the run is removed from the registry.</summary>
        public TaskCompletionSource<bool> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The previous canceled but unfinished run on the same root; this run waits for it to end before starting the extractor.</summary>
        public ExtractionRun? Previous { get; set; }

        public int Callers { get; set; }

        public List<IProgress<MapAssetProgress>> Listeners { get; } = new();
    }
}

/// <summary>Extraction progress, one PROGRESS line.</summary>
internal sealed class MapAssetProgress
{
    public MapAssetProgress(int done, int total, string package)
    {
        Done = done;
        Total = total;
        Package = package;
    }

    /// <summary>Number of bundles done.</summary>
    public int Done { get; }

    /// <summary>Total number of bundles.</summary>
    public int Total { get; }

    /// <summary>Name of the bundle just processed.</summary>
    public string Package { get; }
}

/// <summary>The extractor failed (exit code not 0 or 2, or no catalog.json afterwards).</summary>
internal sealed class MapAssetException : Exception
{
    public MapAssetException(string message, string stderr)
        : base(string.IsNullOrWhiteSpace(stderr) ? message : message + Environment.NewLine + stderr.Trim())
    {
        Stderr = stderr;
    }

    /// <summary>Everything the extractor wrote to standard error; may be empty.</summary>
    public string Stderr { get; }
}
