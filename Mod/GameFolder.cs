using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CradleToolkit.Mod;

/// <summary>Check result for one AliceInCradle install (the folder level containing AliceInCradle_Data).</summary>
internal sealed class GameFolderInfo
{
    public GameFolderInfo(string directory, bool isGame, string? version, bool hasCradleLoader)
    {
        Directory = directory;
        IsGame = isGame;
        Version = version;
        HasCradleLoader = hasCradleLoader;
    }

    public string Directory { get; }

    /// <summary>AliceInCradle_Data\Managed\Assembly-CSharp.dll exists, so builds can reference the game.</summary>
    public bool IsGame { get; }

    /// <summary>Version read from globalgamemanagers (e.g. 0.30i); null when unreadable.</summary>
    public string? Version { get; }

    /// <summary>Whether BepInEx\plugins\CradleLoader\CradleLoader.dll exists.</summary>
    public bool HasCradleLoader { get; }
}

/// <summary>
/// Where a mod project's game folder comes from, in the same lookup order as CradleMod.targets in the project template:
/// the project's .csproj.user (written by the Main.cminfo editor page) → aic_path.txt in the project folder or a parent folder → the local default
/// (%LOCALAPPDATA%\CradleToolkit\aic_path.txt).
/// </summary>
internal static class GameFolder
{
    public const string PathFileName = "aic_path.txt";

    public static string MachineDefaultFile
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CradleToolkit", PathFileName);

    /// <summary>Cleans up a folder typed by the user: trims whitespace and quotes; if AliceInCradle.exe was chosen, uses its folder.</summary>
    public static string Normalize(string? input)
    {
        string path = (input ?? "").Trim().Trim('"').Trim();
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            path = Path.GetDirectoryName(path) ?? path;
        }
        path = path.TrimEnd('\\', '/');
        return path.Length == 2 && path[1] == ':' ? path + "\\" : path;
    }

    public static GameFolderInfo Inspect(string directory)
    {
        directory = Normalize(directory);
        bool isGame = false, hasLoader = false;
        string? version = null;
        try
        {
            if (directory.Length != 0)
            {
                isGame = File.Exists(Path.Combine(directory, "AliceInCradle_Data", "Managed", "Assembly-CSharp.dll"));
                hasLoader = File.Exists(Path.Combine(directory, "BepInEx", "plugins", "CradleLoader", "CradleLoader.dll"));
                version = ReadVersion(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return new GameFolderInfo(directory, isGame, version, hasLoader);
    }

    /// <summary>Same method as CradleLoader's build script and preloader: finds the first version like 0.30i in globalgamemanagers.</summary>
    static string? ReadVersion(string directory)
    {
        string file = Path.Combine(directory, "AliceInCradle_Data", "globalgamemanagers");
        if (!File.Exists(file))
        {
            return null;
        }

        string text = Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(file));
        Match match = Regex.Match(text, @"0\.\d{2}[a-z]?\d*");
        return match.Success ? match.Value : null;
    }

    /// <summary>Searches upward from startDirectory for aic_path.txt and returns the folder written in it.</summary>
    public static string? FromPathFileAbove(string startDirectory, out string? pathFile)
    {
        pathFile = null;
        try
        {
            for (DirectoryInfo? dir = new DirectoryInfo(startDirectory); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, PathFileName);
                if (File.Exists(candidate))
                {
                    pathFile = candidate;
                    return ReadPathFile(candidate);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return null;
    }

    public static string? ReadMachineDefault() => File.Exists(MachineDefaultFile) ? ReadPathFile(MachineDefaultFile) : null;

    /// <summary>Remembers the local default game folder so new mod projects do not need to pick it again.</summary>
    public static void WriteMachineDefault(string directory)
    {
        string file = MachineDefaultFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Normalize(directory) + "\r\n", new UTF8Encoding(false));
    }

    /// <summary>
    /// Finds AliceInCradle on this machine: the running game, user folders (Desktop, Downloads, Documents, etc.) and a few levels down each fixed drive.
    /// The game is usually unzipped and run, so it can be anywhere and searching is the only way; goes from shallow to deep and stops past budget.
    /// Installs with CradleLoader and newer versions come first.
    /// </summary>
    public static List<GameFolderInfo> FindInstalls(TimeSpan budget, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, GameFolderInfo>(StringComparer.OrdinalIgnoreCase);
        void Consider(string? dir)
        {
            if (dir != null && !found.ContainsKey(dir) && Inspect(dir) is { IsGame: true } info)
            {
                found[info.Directory] = info;
            }
        }

        foreach (Process process in SafeProcesses("AliceInCradle"))
        {
            try
            {
                Consider(Path.GetDirectoryName(process.MainModule?.FileName ?? ""));
            }
            catch (Exception)
            {
                // Skip when the process path cannot be read (permissions, 32/64-bit).
            }
            finally
            {
                process.Dispose();
            }
        }

        var clock = Stopwatch.StartNew();
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<(string Path, int Depth)>
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), 4),
            (Path.Combine(profile, "Downloads"), 4),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), 4),
            (profile, 3),
        };
        foreach (DriveInfo drive in SafeDrives())
        {
            roots.Add((drive.RootDirectory.FullName, 4));
        }

        var queue = new Queue<(string Path, int Depth)>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, int depth) in roots.Where(r => r.Path.Length != 0))
        {
            queue.Enqueue((path, depth));
        }

        while (queue.Count != 0 && clock.Elapsed < budget && !cancellationToken.IsCancellationRequested)
        {
            (string dir, int depth) = queue.Dequeue();
            if (!visited.Add(dir))
            {
                continue;
            }

            if (File.Exists(Path.Combine(dir, "AliceInCradle.exe")))
            {
                Consider(dir);
                continue;
            }

            if (depth == 0)
            {
                continue;
            }

            try
            {
                foreach (DirectoryInfo child in new DirectoryInfo(dir).EnumerateDirectories())
                {
                    if ((child.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0
                        && !SkippedFolders.Contains(child.Name))
                    {
                        queue.Enqueue((child.FullName, depth - 1));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }

        return found.Values
            .OrderByDescending(info => info.HasCradleLoader)
            .ThenByDescending(info => info.Version ?? "", StringComparer.Ordinal)
            .ThenBy(info => info.Directory, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Folders not entered when searching for the game: system and program folders, and dev folders with thousands of small subfolders.</summary>
    static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "AppData", "Recovery", "PerfLogs",
        "System Volume Information", "$Recycle.Bin", "$WINDOWS.~BT", "MSOCache", "WindowsApps", "Intel", "AMD", "NVIDIA",
        "node_modules", ".git", ".vs", "obj", "packages", "Library", "Temp",
    };

    static Process[] SafeProcesses(string name)
    {
        try
        {
            return Process.GetProcessesByName(name);
        }
        catch (Exception)
        {
            return new Process[0];
        }
    }

    static IEnumerable<DriveInfo> SafeDrives()
    {
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception)
        {
            yield break;
        }

        foreach (DriveInfo drive in drives)
        {
            bool usable;
            try
            {
                usable = drive.DriveType == DriveType.Fixed && drive.IsReady;
            }
            catch (Exception)
            {
                usable = false;
            }

            if (usable)
            {
                yield return drive;
            }
        }
    }

    static string? ReadPathFile(string file)
    {
        try
        {
            string path = Normalize(File.ReadAllText(file));
            return path.Length == 0 ? null : path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
