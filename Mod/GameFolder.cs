using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CradleToolkit.Mod;

/// <summary>一份 AliceInCradle 安装（含 AliceInCradle_Data 的那一层目录）的检查结果。</summary>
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

    /// <summary>有 AliceInCradle_Data\Managed\Assembly-CSharp.dll，编译能引用到游戏。</summary>
    public bool IsGame { get; }

    /// <summary>globalgamemanagers 里读出的版本号（如 0.30i）；读不到为 null。</summary>
    public string? Version { get; }

    /// <summary>BepInEx\plugins\CradleLoader\CradleLoader.dll 在不在。</summary>
    public bool HasCradleLoader { get; }
}

/// <summary>
/// 模组项目的游戏目录从哪来，和项目模板里 CradleMod.targets 的查找顺序一致：
/// 项目的 .csproj.user（Main.cminfo 编辑页写的）→ 项目目录或上层目录的 aic_path.txt → 本机默认
/// （%LOCALAPPDATA%\CradleToolkit\aic_path.txt）。
/// </summary>
internal static class GameFolder
{
    public const string PathFileName = "aic_path.txt";

    public static string MachineDefaultFile
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CradleToolkit", PathFileName);

    /// <summary>用户输入的目录整理一下：去掉首尾空白和引号；选的是 AliceInCradle.exe 就取它所在的目录。</summary>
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

    /// <summary>和 CradleLoader 的构建脚本、预加载器同一个办法：在 globalgamemanagers 里找第一个形如 0.30i 的版本号。</summary>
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

    /// <summary>从 startDirectory 往上找 aic_path.txt，找到就返回里面写的目录。</summary>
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

    /// <summary>记下本机默认的游戏目录，之后新建的模组项目不用再选。</summary>
    public static void WriteMachineDefault(string directory)
    {
        string file = MachineDefaultFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Normalize(directory) + "\r\n", new UTF8Encoding(false));
    }

    /// <summary>
    /// 在本机找 AliceInCradle：正在运行的游戏、用户目录（桌面、下载、文档等）和各固定磁盘往下几层。
    /// 游戏一般是解压即用，装在哪都有可能，所以只能这样搜；按层次由浅到深，超过 budget 就停。
    /// 结果里装了 CradleLoader 的、版本新的排前面。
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
                // 拿不到进程路径（权限、32/64 位）就算了。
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

    /// <summary>搜游戏时不进去的目录：系统目录、程序目录，以及开发目录里成千上万的小文件夹。</summary>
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
