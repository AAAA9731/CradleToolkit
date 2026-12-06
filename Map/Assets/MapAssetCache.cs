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

namespace CradleToolkit.Map.Assets;

/// <summary>
/// 地图芯片素材的每用户缓存（%LOCALAPPDATA%\CradleToolkit\MapAssets\&lt;chip table SHA1 前 16 位&gt;-f1）。
/// 缓存由 MapAssetExtractor.exe 生成，格式见 .work/map-editor/phase1-contract.md 的 A、B 节。
/// </summary>
internal static class MapAssetCache
{
    const string CatalogFileName = "catalog.json";
    const string FormatSuffix = "-f1";

    // runs 和 ExtractionRun 的 Callers、Listeners 都只在 gate 下读写。
    static readonly object gate = new();
    static readonly Dictionary<string, ExtractionRun> runs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>提取程序路径。为 null 时用 CradleToolkit.dll 同目录下的 MapAssetExtractor\MapAssetExtractor.exe。</summary>
    public static string? ExtractorPathOverride { get; set; }

    public static string ExtractorPath
        => ExtractorPathOverride
           ?? Path.Combine(Path.GetDirectoryName(typeof(MapAssetCache).Assembly.Location)!, "MapAssetExtractor", "MapAssetExtractor.exe");

    static string CacheParent
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CradleToolkit", "MapAssets");

    /// <summary>
    /// 缓存根目录。按 AliceInCradle_Data\StreamingAssets\m2d\__m2d_chips.dat 的内容 SHA1 分目录；
    /// 芯片表不存在时抛 FileNotFoundException。
    /// </summary>
    public static string GetCacheRoot(string gameDirectory)
    {
        string chipTable = Path.Combine(GameFolder.Normalize(gameDirectory), "AliceInCradle_Data", "StreamingAssets", "m2d", "__m2d_chips.dat");
        if (!File.Exists(chipTable))
        {
            throw new FileNotFoundException("Map chip table not found; not an AliceInCradle install: " + chipTable, chipTable);
        }

        using SHA1 sha1 = SHA1.Create();
        using FileStream stream = File.OpenRead(chipTable);
        string hex = string.Concat(sha1.ComputeHash(stream).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        return Path.Combine(CacheParent, hex.Substring(0, 16) + FormatSuffix);
    }

    /// <summary>缓存已提取完成（根目录下有 catalog.json）。</summary>
    public static bool IsReady(string gameDirectory) => File.Exists(Path.Combine(GetCacheRoot(gameDirectory), CatalogFileName));

    /// <summary>
    /// 删掉缓存根目录下的 catalog.json，让下一次 EnsureAsync 真的重新提取（catalog.json 损坏、加载失败时用）。
    /// 本进程正在提取这个根目录，或拿不到跨进程的锁（另一个提取器正在写新的）时不动，返回 false。
    /// </summary>
    public static bool DiscardCatalog(string gameDirectory)
    {
        string root = GetCacheRoot(gameDirectory);
        string catalog = Path.Combine(root, CatalogFileName);
        // 检查和删除都在 gate 里做：否则检查之后、删除之前可能有新的提取开始。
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
    /// 返回缓存根目录，没有缓存时先运行提取程序。同一缓存目录的并发调用共享一次运行，
    /// PROGRESS 行会回报给每个调用方的 progress（在调用方的同步上下文里投递）。
    /// 所有调用方都取消时结束提取程序及其子进程。
    /// 提取程序退出码不是 0 或 2，或结束后没有 catalog.json 时抛 MapAssetException。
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
    /// 登记一次调用。同一根目录有等待中的运行就加入，否则新建一次运行（start 为 true，由调用方启动）。
    /// 没有等待者的旧运行（已取消或即将取消）不再接受新调用方；新运行等旧运行结束后才启动提取程序，
    /// 避免两个进程写同一个 .partial 目录。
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

    /// <summary>调用方离开（成功、出错或取消）。没有等待者了就取消运行。</summary>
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

        // 取消会同步执行 KillTree（最多等 taskkill 5 秒），放在锁外。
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
                throw new MapAssetException("MapAssetExtractor.exe not found: " + exe, "");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(root)!);
            (int exitCode, string stderr) = await RunExtractorAsync(run, exe, gameDirectory, root);
            if (exitCode != 0 && exitCode != 2)
            {
                throw new MapAssetException("MapAssetExtractor failed (exit code " + exitCode + ").", stderr);
            }

            if (!File.Exists(catalog))
            {
                throw new MapAssetException("MapAssetExtractor finished without catalog.json.", stderr);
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

    /// <summary>运行结束：从登记表移除（若仍是这一次），并通知等它退出的后续运行。</summary>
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

        // 无参 WaitForExit 会等异步读取的输出和错误流读完。
        process.WaitForExit();
        if (run.Token.IsCancellationRequested)
        {
            DeletePartial(root);
            throw new OperationCanceledException(run.Token);
        }

        return (process.ExitCode, stderr.ToString());
    }

    /// <summary>解析 "PROGRESS &lt;已完成&gt; &lt;总数&gt; &lt;包名&gt;"；DONE 等其它行忽略。</summary>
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

    /// <summary>用 taskkill /T 结束进程树（net472 没有 Process.Kill(entireProcessTree)）；taskkill 失败时只结束本进程。</summary>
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
    /// 取消后删掉提取程序留下的 &lt;根目录&gt;.partial。拿不到锁说明另一个提取器正在用这个目录，它的 .partial 不能删。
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
    /// 非阻塞地独占 &lt;根目录&gt;.lock，和提取程序（MapAssetExtractor 的 Program.cs，同样用 root + ".lock"）互斥。
    /// 别的进程持有时返回 null。DeleteOnClose 让释放时顺便删掉锁文件，不留残骸。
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

    /// <summary>按 Windows 命令行规则加引号。末尾的反斜杠要加倍，否则会吃掉结束引号（如 D:\）。</summary>
    static string Quote(string arg) => "\"" + Regex.Replace(arg, @"(\\+)$", "$1$1") + "\"";

    /// <summary>一次提取运行，由登记表里的同一根目录共享。</summary>
    sealed class ExtractionRun
    {
        public ExtractionRun()
        {
            Cts = new CancellationTokenSource();
            Token = Cts.Token;
        }

        public CancellationTokenSource Cts { get; }

        public CancellationToken Token { get; }

        /// <summary>提取结果：根目录，或异常，或取消。</summary>
        public TaskCompletionSource<string> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>提取程序进程结束并登记移除后完成。</summary>
        public TaskCompletionSource<bool> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>同一根目录上一次被取消、尚未结束的运行；本运行要等它结束后再启动提取程序。</summary>
        public ExtractionRun? Previous { get; set; }

        public int Callers { get; set; }

        public List<IProgress<MapAssetProgress>> Listeners { get; } = new();
    }
}

/// <summary>提取进度，对应一行 PROGRESS。</summary>
internal sealed class MapAssetProgress
{
    public MapAssetProgress(int done, int total, string package)
    {
        Done = done;
        Total = total;
        Package = package;
    }

    /// <summary>已完成的包数。</summary>
    public int Done { get; }

    /// <summary>总包数。</summary>
    public int Total { get; }

    /// <summary>刚处理完的包名。</summary>
    public string Package { get; }
}

/// <summary>提取程序失败（退出码不是 0 或 2，或结束后没有 catalog.json）。</summary>
internal sealed class MapAssetException : Exception
{
    public MapAssetException(string message, string stderr)
        : base(string.IsNullOrWhiteSpace(stderr) ? message : message + Environment.NewLine + stderr.Trim())
    {
        Stderr = stderr;
    }

    /// <summary>提取程序标准错误的全部内容，可能为空。</summary>
    public string Stderr { get; }
}
