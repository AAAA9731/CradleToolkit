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
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CradleToolkit.Map.Assets;
using CradleToolkit.Mod;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>
/// 游戏自带的原版图标：物品图标（MTR.AItemIcon 的编号）和插件的 enhancer 图标（帧名）。
/// 由 MapAssetExtractor.exe icons 从玩家自己的游戏里提到 %LOCALAPPDATA%\CradleToolkit\GameIcons\&lt;键&gt;，
/// 编辑器只读这份缓存，不碰游戏的资源文件。格式见 icons.json（format 1）。
/// </summary>
internal static class GameIconCache
{
    // icons.json 的格式号，和提取程序一起改；也算进缓存键，格式变了旧缓存自动作废。
    const int FormatVersion = 1;
    const string IndexFileName = "icons.json";

    // runs 和 loaded 只在 gate 下读写；gate 里不做磁盘读取，免得界面线程进 Join 时等着。
    static readonly object gate = new object();
    static readonly Dictionary<string, ExtractionRun> runs = new Dictionary<string, ExtractionRun>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, GameIconSet> loaded = new Dictionary<string, GameIconSet>(StringComparer.OrdinalIgnoreCase);

    /// <summary>测试用：不为 null 时直接当缓存根目录，不算键。</summary>
    internal static string? CacheRootOverride = null;

    /// <summary>定义文件所在项目对应的游戏目录；找不到，或目录里没有 _icons.pxls.dat 时返回 null。</summary>
    public static string? FindGameDirectory(string definitionPath)
    {
        try
        {
            string? directory = MapGameLocator.FindGameDirectory(definitionPath);
            return directory != null && IsGameDirectory(directory) ? GameFolder.Normalize(directory) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    // 只有 _icons.pxls.dat 存在才算游戏目录：项目配的目录可能是空的或者搬走了，不能拿它去提取。
    static bool IsGameDirectory(string directory)
        => File.Exists(Path.Combine(directory, "AliceInCradle_Data", "StreamingAssets", "Pxl", "_icons.pxls.dat"));

    /// <summary>
    /// 游戏目录对应的缓存根目录。键是游戏两个文件的长度和修改时间加格式号的 SHA1 前 16 位，游戏更新后键变，自动重新提取。
    /// </summary>
    public static string RootFor(string gameDirectory)
    {
        if (CacheRootOverride != null)
        {
            return CacheRootOverride;
        }

        string dataDirectory = Path.Combine(GameFolder.Normalize(gameDirectory), "AliceInCradle_Data");
        string key = Stamp(Path.Combine(dataDirectory, "StreamingAssets", "Pxl", "_icons.pxls.dat"))
            + "|" + Stamp(Path.Combine(dataDirectory, "resources.assets"))
            + "|" + FormatVersion.ToString(CultureInfo.InvariantCulture);
        using SHA1 sha1 = SHA1.Create();
        string hex = string.Concat(sha1.ComputeHash(Encoding.UTF8.GetBytes(key)).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CradleToolkit", "GameIcons", hex.Substring(0, 16));
    }

    // 文件不存在时记 0:0（resources.assets 在某些安装里可能没有）。
    static string Stamp(string file)
    {
        var info = new FileInfo(file);
        return info.Exists
            ? info.Length.ToString(CultureInfo.InvariantCulture) + ":" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)
            : "0:0";
    }

    /// <summary>缓存已提取完成（根目录下有 icons.json）。不会启动提取。</summary>
    public static bool IsReady(string gameDirectory) => File.Exists(Path.Combine(RootFor(gameDirectory), IndexFileName));

    /// <summary>
    /// 返回游戏图标。没有 icons.json 时在后台运行提取程序，同一根目录同时只跑一次。
    /// 取消时如果已经没有调用方在等，就结束提取程序。提取程序失败时抛 InvalidOperationException，消息带标准错误的最后几行。
    /// </summary>
    public static async Task<GameIconSet> EnsureAsync(string gameDirectory, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = RootFor(gameDirectory);
        if (!File.Exists(Path.Combine(root, IndexFileName)))
        {
            await ExtractAsync(gameDirectory, root, ct).ConfigureAwait(false);
        }

        return await Task.Run(() => Load(root), CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>读缓存根目录下的 icons.json 和图片。同一根目录读过一次就留在内存里。format 不是 1 或格式不对时抛 InvalidDataException。</summary>
    public static GameIconSet Load(string root)
    {
        lock (gate)
        {
            if (loaded.TryGetValue(root, out GameIconSet? cached))
            {
                return cached;
            }
        }

        // 磁盘读取在 gate 外做；两个线程同时读同一份时各读一次，先存进去的那份为准。
        GameIconSet set = Parse(root);
        lock (gate)
        {
            if (loaded.TryGetValue(root, out GameIconSet? existing))
            {
                return existing;
            }

            loaded[root] = set;
            return set;
        }
    }

    // VSTHRD003 的几处 await 都是本进程里的 TaskCompletionSource 或后台提取任务，都在线程池上续接（ConfigureAwait(false)），
    // 不会回到界面线程去等它；MapAssetCache 的同类写法也是这样。
#pragma warning disable VSTHRD003
    static async Task ExtractAsync(string gameDirectory, string root, CancellationToken ct)
    {
        ExtractionRun run = Join(gameDirectory, root, out bool start);
        if (start)
        {
            // 进程在线程池上启动，不占调用方（界面线程）的时间。RunAsync 的异常都已接住并交给 Completion。
            _ = Task.Run(() => RunAsync(run));
        }

        try
        {
            await WaitAsync(run.Completion.Task, ct).ConfigureAwait(false);
        }
        finally
        {
            Leave(run);
        }
    }

    // 登记一次调用。同一根目录有等待中的运行就加入；没有等待者的旧运行（已取消、进程还没退出）不再接受，新运行排在它后面。
    static ExtractionRun Join(string gameDirectory, string root, out bool start)
    {
        lock (gate)
        {
            if (runs.TryGetValue(root, out ExtractionRun? existing) && existing.Callers > 0)
            {
                existing.Callers++;
                start = false;
                return existing;
            }

            // 新运行等旧运行的进程结束后才启动，免得两个进程同时写一个目录。
            var run = new ExtractionRun(gameDirectory, root) { Callers = 1, Previous = existing };
            runs[root] = run;
            start = true;
            return run;
        }
    }

    // 调用方离开（成功、出错或取消）。没有等待者、而且运行还没完成，就取消它，也就是结束提取程序。
    static void Leave(ExtractionRun run)
    {
        bool cancel;
        lock (gate)
        {
            run.Callers--;
            cancel = run.Callers == 0 && !run.Completion.Task.IsCompleted;
        }

        // 取消会同步杀进程（taskkill 最多等 5 秒），放到线程池上，免得卡住界面线程。
        if (cancel)
        {
            _ = Task.Run(() => run.Cts.Cancel());
        }
    }

    static async Task WaitAsync(Task<string> task, CancellationToken ct)
    {
        var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (ct.Register(() => canceled.TrySetResult(true)))
        {
            await Task.WhenAny(task, canceled.Task).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        await task.ConfigureAwait(false);
    }

    static async Task RunAsync(ExtractionRun run)
    {
        try
        {
            if (run.Previous != null)
            {
                await run.Previous.Ended.Task.ConfigureAwait(false);
                run.Previous = null;
            }

            run.Cts.Token.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(run.Root, IndexFileName)))
            {
                run.Completion.TrySetResult(run.Root);
                return;
            }

            string exe = MapAssetCache.ExtractorPath;
            if (!File.Exists(exe))
            {
                throw new InvalidOperationException("MapAssetExtractor.exe not found: " + exe);
            }

            // 只建上一级：输出目录本身由提取程序建，和 MapAssetCache 的约定一样。
            Directory.CreateDirectory(Path.GetDirectoryName(run.Root)!);
            (int exitCode, string stderr) = await RunExtractorAsync(run, exe).ConfigureAwait(false);
            if (exitCode != 0)
            {
                throw new InvalidOperationException("Extracting game icons failed (exit code " + exitCode + ")." + Tail(stderr));
            }

            if (!File.Exists(Path.Combine(run.Root, IndexFileName)))
            {
                throw new InvalidOperationException("MapAssetExtractor finished without icons.json." + Tail(stderr));
            }

            run.Completion.TrySetResult(run.Root);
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
            Finish(run);
        }
    }

#pragma warning restore VSTHRD003

    static void Finish(ExtractionRun run)
    {
        lock (gate)
        {
            if (runs.TryGetValue(run.Root, out ExtractionRun? current) && current == run)
            {
                runs.Remove(run.Root);
            }
        }

        run.Ended.TrySetResult(true);
    }

    // 不弹窗口，输出和错误都重定向；标准输出只为读完，免得管道写满后提取程序卡住。
    static async Task<(int ExitCode, string Stderr)> RunExtractorAsync(ExtractionRun run, string exe)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = "icons " + Quote(run.GameDirectory) + " " + Quote(run.Root),
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        var stderr = new List<string>();
        var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                lock (stderr)
                {
                    stderr.Add(e.Data);
                }
            }
        };
        process.Exited += (_, _) => exited.TrySetResult(true);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using (run.Cts.Token.Register(() => KillTree(process)))
        {
            await exited.Task.ConfigureAwait(false);
        }

        // 无参 WaitForExit 会等异步读取的标准错误读完。
        process.WaitForExit();
        run.Cts.Token.ThrowIfCancellationRequested();
        lock (stderr)
        {
            return (process.ExitCode, string.Join(Environment.NewLine, stderr));
        }
    }

    // 用 taskkill /T 结束整个进程树（net472 的 Process.Kill 没有 entireProcessTree）；taskkill 不行就只结束本进程。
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
            // 进程已经退出或已被释放，或者 taskkill 不可用：没有别的办法，忽略。
        }
    }

    /// <summary>按 Windows 命令行规则加引号。末尾的反斜杠要加倍，否则会吃掉结束引号（如 D:\）。</summary>
    static string Quote(string arg) => "\"" + Regex.Replace(arg, @"(\\+)$", "$1$1") + "\"";

    // 错误消息只带标准错误的最后几行，免得把整段输出塞进弹出框。
    static string Tail(string stderr)
    {
        string[] lines = stderr.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        return lines.Length == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Length - 5)));
    }

    static GameIconSet Parse(string root)
    {
        string file = Path.Combine(root, IndexFileName);
        JObject json;
        try
        {
            json = JObject.Parse(File.ReadAllText(file, Encoding.UTF8));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("icons.json can't be parsed: " + file, ex);
        }

        int format = ReadInt(json, "format", -1);
        if (format != FormatVersion)
        {
            throw new InvalidDataException("Unsupported icons.json format " + format + ": " + file);
        }

        var items = new List<GameItemIcon>();
        foreach (JObject entry in ArrayOf(json, "items"))
        {
            var usedBy = new List<GameIconUsage>();
            foreach (JObject usage in ArrayOf(entry, "usedBy"))
            {
                usedBy.Add(new GameIconUsage(ReadString(usage, "key") ?? string.Empty, NamesOf(usage)));
            }

            items.Add(new GameItemIcon(
                RequiredInt(entry, "index", file),
                LoadImage(root, ReadString(entry, "file")),
                ReadInt(entry, "width", 0),
                ReadInt(entry, "height", 0),
                usedBy));
        }

        var enhancers = new List<GameEnhancerIcon>();
        foreach (JObject entry in ArrayOf(json, "enhancers"))
        {
            enhancers.Add(new GameEnhancerIcon(
                RequiredString(entry, "name", file),
                LoadImage(root, ReadString(entry, "file")),
                ReadInt(entry, "width", 0),
                ReadInt(entry, "height", 0)));
        }

        return new GameIconSet(root, items, enhancers);
    }

    // 图片读成冻结的 BitmapImage：OnLoad 解码完就放开文件，不锁住缓存里的 png；冻结后可以跨线程用。文件缺失或解码失败都当没有图。
    static ImageSource? LoadImage(string root, string? file)
    {
        if (file == null || file.Length == 0)
        {
            return null;
        }

        string path = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            // 解码器的异常类型不统一（IO、NotSupported 等），一张坏图不能让整个图标表打不开。
            Trace.TraceWarning("GameIconCache: cannot load " + path + ": " + ex.Message);
            return null;
        }
    }

    static IEnumerable<JObject> ArrayOf(JObject o, string name)
        => o[name] is JArray array ? array.OfType<JObject>() : Enumerable.Empty<JObject>();

    static IReadOnlyDictionary<string, string> NamesOf(JObject usage)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (usage["names"] is JObject map)
        {
            foreach (JProperty property in map.Properties())
            {
                if (property.Value is JValue { Type: JTokenType.String } value && value.Value is string text)
                {
                    names[property.Name] = text;
                }
            }
        }

        return names;
    }

    static int ReadInt(JObject o, string name, int fallback)
        => o[name] is JValue { Type: JTokenType.Integer } value ? (int)value : fallback;

    static int RequiredInt(JObject o, string name, string file)
        => o[name] is JValue { Type: JTokenType.Integer } value
            ? (int)value
            : throw new InvalidDataException("icons.json: '" + name + "' is missing or not a number: " + file);

    static string? ReadString(JObject o, string name)
        => o[name] is JValue { Type: JTokenType.String } value ? value.Value as string : null;

    static string RequiredString(JObject o, string name, string file)
        => ReadString(o, name) ?? throw new InvalidDataException("icons.json: '" + name + "' is missing: " + file);

    /// <summary>一次提取运行，同一根目录的调用方共享。</summary>
    sealed class ExtractionRun
    {
        public ExtractionRun(string gameDirectory, string root)
        {
            GameDirectory = gameDirectory;
            Root = root;
            Cts = new CancellationTokenSource();
            Completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public string GameDirectory { get; }

        public string Root { get; }

        public CancellationTokenSource Cts { get; }

        /// <summary>提取结果：根目录，或异常，或取消。</summary>
        public TaskCompletionSource<string> Completion { get; }

        /// <summary>提取程序进程结束并从登记表移除后完成。</summary>
        public TaskCompletionSource<bool> Ended { get; }

        /// <summary>同一根目录上一次被取消、进程可能还没退出的运行；本运行要等它结束。</summary>
        public ExtractionRun? Previous { get; set; }

        /// <summary>等待结果的调用方数，只在 gate 下读写。</summary>
        public int Callers { get; set; }
    }
}

/// <summary>一份已加载的原版图标：物品按编号，插件按帧名。</summary>
internal sealed class GameIconSet
{
    readonly Dictionary<int, GameItemIcon> items = new Dictionary<int, GameItemIcon>();
    readonly Dictionary<string, GameEnhancerIcon> enhancers = new Dictionary<string, GameEnhancerIcon>(StringComparer.Ordinal);

    public GameIconSet(string root, IReadOnlyList<GameItemIcon> itemIcons, IReadOnlyList<GameEnhancerIcon> enhancerIcons)
    {
        Root = root;
        Items = itemIcons;
        Enhancers = enhancerIcons;
        // 编号、帧名重复时只认第一个，和提取程序每个编号一项的约定一致。
        foreach (GameItemIcon item in itemIcons)
        {
            if (!items.ContainsKey(item.Index))
            {
                items.Add(item.Index, item);
            }
        }

        foreach (GameEnhancerIcon enhancer in enhancerIcons)
        {
            if (!enhancers.ContainsKey(enhancer.Name))
            {
                enhancers.Add(enhancer.Name, enhancer);
            }
        }
    }

    /// <summary>缓存根目录。</summary>
    public string Root { get; }

    public IReadOnlyList<GameItemIcon> Items { get; }

    public IReadOnlyList<GameEnhancerIcon> Enhancers { get; }

    public GameItemIcon? FindItem(int index) => items.TryGetValue(index, out GameItemIcon? item) ? item : null;

    public GameEnhancerIcon? FindEnhancer(string name) => enhancers.TryGetValue(name, out GameEnhancerIcon? enhancer) ? enhancer : null;

    /// <summary>
    /// 使用者的显示名：按当前界面语言挑 names 里的一个，没有就英文，再没有就随便一个，都没有用 key。
    /// 繁体中文（zh-Hant、zh-TW、zh-HK、zh-MO）用 zh-tc，其它中文用 zh-cn，和 icons.json 的语言键一致。
    /// </summary>
    public static string DisplayName(GameIconUsage usage)
    {
        // Named 和下面的 FirstOrDefault 都已经排掉空白的名字，所以这里的 name 要么是有内容的，要么是 null。
        string? name = Named(usage, LanguageKey(CultureInfo.CurrentUICulture))
            ?? Named(usage, "en")
            ?? usage.Names.Values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        return name ?? usage.Key;
    }

    static string? Named(GameIconUsage usage, string language)
        => usage.Names.TryGetValue(language, out string? name) && !string.IsNullOrWhiteSpace(name) ? name : null;

    static string LanguageKey(CultureInfo culture)
    {
        switch (culture.TwoLetterISOLanguageName)
        {
            case "zh":
                return IsTraditional(culture) ? "zh-tc" : "zh-cn";
            case "ko":
                return "ko-kr";
            case "ja":
                return "ja";
            default:
                return "en";
        }
    }

    // .NET Framework 下繁体中文的名字是 zh-CHT，新版本是 zh-Hant；地区是台湾、香港、澳门也算繁体。
    static bool IsTraditional(CultureInfo culture)
    {
        string name = culture.Name;
        return name.IndexOf("Hant", StringComparison.OrdinalIgnoreCase) >= 0
            || name.EndsWith("-CHT", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>一个物品编号的原版图标。没有图（file 为 null）时 Image 为 null，选择器里不显示。</summary>
internal sealed class GameItemIcon
{
    public GameItemIcon(int index, ImageSource? image, int width, int height, IReadOnlyList<GameIconUsage> usedBy)
    {
        Index = index;
        Image = image;
        Width = width;
        Height = height;
        UsedBy = usedBy;
    }

    public int Index { get; }

    public ImageSource? Image { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>用这个编号的物品（没人用时为空）。</summary>
    public IReadOnlyList<GameIconUsage> UsedBy { get; }
}

/// <summary>插件的 enhancer 图标：按帧名。</summary>
internal sealed class GameEnhancerIcon
{
    public GameEnhancerIcon(string name, ImageSource? image, int width, int height)
    {
        Name = name;
        Image = image;
        Width = width;
        Height = height;
    }

    public string Name { get; }

    public ImageSource? Image { get; }

    public int Width { get; }

    public int Height { get; }
}

/// <summary>用到某个图标的一个物品或技能：key 是它的标识，Names 是各语言的名字（语言键见 <see cref="GameIconSet.DisplayName"/>）。</summary>
internal sealed class GameIconUsage
{
    public GameIconUsage(string key, IReadOnlyDictionary<string, string> names)
    {
        Key = key;
        Names = names;
    }

    public string Key { get; }

    public IReadOnlyDictionary<string, string> Names { get; }
}
