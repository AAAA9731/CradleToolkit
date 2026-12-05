using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>
/// MapAssetExtractor.exe &lt;游戏目录&gt; &lt;输出根目录&gt;。
/// 先写 &lt;输出根目录&gt;.partial，成功后替换旧的输出目录。退出码：0 全部成功，2 有缺失，1 失败。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: MapAssetExtractor.exe <gameDir> <outputRoot>");
            return 1;
        }

        string gameDir = Path.GetFullPath(args[0]);
        string outputRoot = Path.GetFullPath(args[1]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string partial = outputRoot + ".partial";
        var stopwatch = Stopwatch.StartNew();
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
            if (Directory.Exists(partial))
            {
                DeleteDirectory(partial);
            }
            Directory.CreateDirectory(partial);

            ExtractSummary summary = ChipExtractor.Run(gameDir, partial, WriteProgress, Console.Error);

            if (Directory.Exists(outputRoot))
            {
                DeleteDirectory(outputRoot);
            }
            Directory.Move(partial, outputRoot);

            Console.Out.Write("DONE " + summary.Chips + " " + summary.Missing + "\n");
            Console.Out.Flush();
            Console.Error.WriteLine("elapsed " + stopwatch.Elapsed);
            return summary.Missing > 0 ? 2 : 0;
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
