using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>
/// MapAssetExtractor.exe &lt;game folder&gt; &lt;output root&gt;: map chips (catalog.json).
/// MapAssetExtractor.exe icons &lt;game folder&gt; &lt;output folder&gt;: vanilla item icons and enhancer icons (icons.json).
/// Writes &lt;output&gt;.partial first and replaces the old output folder on success. Exit codes: 0 all succeeded, 2 some chips missing, 1 failed.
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
    /// Shared by both modes: checks the game folder, takes the lock, extracts into &lt;output&gt;.partial, replaces the output folder on success, deletes .partial on failure.
    /// When completeFile already exists (another process finished extracting while waiting for the lock), exits as success with the DONE line from existingDone.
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

            // Two VS instances may click Extract at the same time: .partial may only be touched after taking the lock, which is held until the process exits (deleting .partial on failure also happens under the lock).
            outputLock = AcquireLock(outputRoot + ".lock");
            string complete = Path.Combine(outputRoot, completeFile);
            if (File.Exists(complete))
            {
                // Another process finished extracting while waiting for the lock: treat as success and do not extract again.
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
            // Deleting .partial always finishes under the lock before it is released; DeleteOnClose also deletes the lock file when the process exits.
            outputLock?.Dispose();
        }
    }

    /// <summary>
    /// Opens the lock file exclusively (same name as MapAssetCache's TryLock). Open fails while another extractor holds it;
    /// retries every 500 ms until acquired. No limit here: VS ends this process on cancel.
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

    /// <summary>Antivirus or indexing services may briefly hold a freshly written PNG; deletion is retried on failure.</summary>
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
