using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>
/// MapAssetExtractor.exe &lt;游戏目录&gt; &lt;输出根目录&gt;：地图图块（catalog.json）。
/// MapAssetExtractor.exe icons &lt;游戏目录&gt; &lt;输出目录&gt;：原版物品图标和插件图标（icons.json）。
/// 先写 &lt;输出&gt;.partial，成功后替换旧的输出目录。退出码：0 全部成功，2 图块有缺失，1 失败。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "icons")
        {
            return RunLocked(args[1], args[2], "icons.json",
                path =>
                {
                    IconSummary existing = IconExtractor.ReadSummary(path);
                    return "DONE " + existing.Items + " " + existing.Enhancers;
                },
                (gameDir, partial) =>
                {
                    IconSummary summary = IconExtractor.Run(gameDir, partial, Console.Error);
                    return ("DONE " + summary.Items + " " + summary.Enhancers, 0);
                });
        }
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: MapAssetExtractor.exe <gameDir> <outputRoot>");
            Console.Error.WriteLine("       MapAssetExtractor.exe icons <gameDir> <outputDir>");
            return 1;
        }

        return RunLocked(args[0], args[1], "catalog.json",
            _ => "DONE 0 0",
            (gameDir, partial) =>
            {
                ExtractSummary summary = ChipExtractor.Run(gameDir, partial, WriteProgress, Console.Error);
                return ("DONE " + summary.Chips + " " + summary.Missing, summary.Missing > 0 ? 2 : 0);
            });
    }

    /// <summary>
    /// 两种模式共用：检查游戏目录、拿锁、在 &lt;输出&gt;.partial 里提取，成功后替换输出目录，失败时删掉 .partial。
    /// completeFile 已经存在（等锁期间别的进程已经提取完）时直接按成功退出，DONE 行由 existingDone 给出。
    /// </summary>
    private static int RunLocked(
        string gameDirArg,
        string outputArg,
        string completeFile,
        Func<string, string> existingDone,
        Func<string, string, (string Done, int Code)> extract)
    {
        string gameDir = Path.GetFullPath(gameDirArg);
        string outputRoot = Path.GetFullPath(outputArg).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string partial = outputRoot + ".partial";
        var stopwatch = Stopwatch.StartNew();
        FileStream? outputLock = null;
        try
        {
            if (!Directory.Exists(Path.Combine(gameDir, "AliceInCradle_Data")))
            {
                throw new DirectoryNotFoundException("AliceInCradle_Data not found under " + gameDir);
            }
            string parent = Path.GetDirectoryName(outputRoot);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            // 两个 VS 可能同时点 Extract：拿到锁之后才能碰 .partial，锁一直持有到进程结束（失败时删 .partial 也在锁里）。
            outputLock = AcquireLock(outputRoot + ".lock");
            string complete = Path.Combine(outputRoot, completeFile);
            if (File.Exists(complete))
            {
                // 等锁期间别的进程已经提取完了，直接当成功，不再重复提取。
                Console.Out.Write(existingDone(complete) + "\n");
                Console.Out.Flush();
                return 0;
            }

            if (Directory.Exists(partial))
            {
                DeleteDirectory(partial);
            }
            Directory.CreateDirectory(partial);

            (string done, int code) = extract(gameDir, partial);

            if (Directory.Exists(outputRoot))
            {
                DeleteDirectory(outputRoot);
            }
            Directory.Move(partial, outputRoot);

            Console.Out.Write(done + "\n");
            Console.Out.Flush();
            Console.Error.WriteLine("elapsed " + stopwatch.Elapsed);
            return code;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("error: " + ex.GetType().Name + ": " + ex.Message);
            try
            {
                if (Directory.Exists(partial))
                {
                    DeleteDirectory(partial);
                }
            }
            catch (IOException)
            {
            }
            return 1;
        }
        finally
        {
            // 删 .partial 的动作都在锁里做完才释放；进程结束时 DeleteOnClose 会顺便删掉锁文件。
            outputLock?.Dispose();
        }
    }

    /// <summary>
    /// 独占打开锁文件（和 MapAssetCache 的 TryLock 用同一个名字）。别的提取器持有时 Open 会失败，
    /// 每 500 ms 重试，一直等到拿到为止；VS 取消时会结束这个进程，所以这里不设上限。
    /// </summary>
    private static FileStream AcquireLock(string path)
    {
        for (;;)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            Thread.Sleep(500);
        }
    }

    /// <summary>杀毒软件或索引服务可能短暂占用刚写出的 PNG，删除失败时重试。</summary>
    private static void DeleteDirectory(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(path, true);
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(500 * attempt);
            }
        }
    }

    private static void WriteProgress(int done, int total, string package)
    {
        Console.Out.Write("PROGRESS " + done + " " + total + " " + package + "\n");
        Console.Out.Flush();
    }
}
