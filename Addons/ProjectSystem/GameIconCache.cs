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
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>
/// The game's own vanilla icons: item icons (MTR.AItemIcon indices) and plugin enhancer icons (frame names).
/// Extracted by MapAssetExtractor.exe icons from the player's own game into %LOCALAPPDATA%\CradleToolkit\GameIcons\&lt;key&gt;;
/// the editor reads only this cache and never touches the game's resource files. Format: see icons.json (format 1).
/// </summary>
internal static class GameIconCache
{
    // icons.json format number, changed together with the extractor; it is part of the cache key, so a format change invalidates old caches.
    const int FormatVersion = 1;
    const string IndexFileName = "icons.json";

    // runs and loaded are read and written only under gate; no disk reads happen inside gate, so the UI thread does not wait when it enters Join.
    static readonly object gate = new object();
    static readonly Dictionary<string, ExtractionRun> runs = new Dictionary<string, ExtractionRun>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, GameIconSet> loaded = new Dictionary<string, GameIconSet>(StringComparer.OrdinalIgnoreCase);

    /// <summary>For tests: when not null, used directly as the cache root without computing a key.</summary>
    internal static string? CacheRootOverride = null;

    /// <summary>Game folder for the definition file's project; null when not found or when the folder has no _icons.pxls.dat.</summary>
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

    // Only a folder with _icons.pxls.dat counts as the game folder: the configured folder may be empty or moved and must not be used for extraction.
    static bool IsGameDirectory(string directory)
        => File.Exists(Path.Combine(directory, "AliceInCradle_Data", "StreamingAssets", "Pxl", "_icons.pxls.dat"));

    /// <summary>
    /// Cache root for a game folder. The key is the first 16 hex digits of the SHA1 of the two game files' lengths and modification times plus the format number; a game update changes the key and triggers a new extraction.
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

    // A missing file counts as 0:0 (resources.assets may be absent in some installs).
    static string Stamp(string file)
    {
        var info = new FileInfo(file);
        return info.Exists
            ? info.Length.ToString(CultureInfo.InvariantCulture) + ":" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)
            : "0:0";
    }

    /// <summary>The cache has been extracted (icons.json exists in the root). Does not start extraction.</summary>
    public static bool IsReady(string gameDirectory) => File.Exists(Path.Combine(RootFor(gameDirectory), IndexFileName));

    /// <summary>
    /// Returns the game icons. Without icons.json, runs the extractor in the background, at most once at a time per root.
    /// On cancellation, ends the extractor if no caller is still waiting. Throws InvalidOperationException when the extractor fails, with the last lines of standard error in the message.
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

    /// <summary>Reads icons.json and the images under the cache root. Once read, a root stays in memory. Throws InvalidDataException when format is not 1 or the format is wrong.</summary>
    public static GameIconSet Load(string root)
    {
        lock (gate)
        {
            if (loaded.TryGetValue(root, out GameIconSet? cached))
            {
                return cached;
            }
        }

        // Disk reads happen outside gate; if two threads read the same root at once, each reads once and the first one stored wins.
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

    // The VSTHRD003 awaits are all on TaskCompletionSources or background extraction tasks in this process, continuing on the thread pool (ConfigureAwait(false)),
    // and never wait on the UI thread; MapAssetCache uses the same pattern.
#pragma warning disable VSTHRD003
    static async Task ExtractAsync(string gameDirectory, string root, CancellationToken ct)
    {
        ExtractionRun run = Join(gameDirectory, root, out bool start);
        if (start)
        {
            // The process starts on the thread pool and does not take the caller's (UI thread's) time. RunAsync's exceptions are all caught and passed to Completion.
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

    // Registers one call. Joins a pending run for the same root if any; an old run with no waiters (cancelled, process not yet exited) takes no new callers, and a new run queues behind it.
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

            // A new run starts only after the old run's process exits, so two processes never write the same folder at once.
            var run = new ExtractionRun(gameDirectory, root) { Callers = 1, Previous = existing };
            runs[root] = run;
            start = true;
            return run;
        }
    }

    // The caller leaves (success, error or cancellation). If there are no waiters and the run has not finished, cancel it, which ends the extractor.
    static void Leave(ExtractionRun run)
    {
        bool cancel;
        lock (gate)
        {
            run.Callers--;
            cancel = run.Callers == 0 && !run.Completion.Task.IsCompleted;
        }

        // Cancelling kills the process synchronously (taskkill waits up to 5 seconds), so do it on the thread pool to avoid blocking the UI thread.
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
                throw new InvalidOperationException(Strings.Addons_MapAssetExtractorExeNotFound + exe);
            }

            // Create only the parent: the output folder itself is created by the extractor, the same convention as MapAssetCache.
            Directory.CreateDirectory(Path.GetDirectoryName(run.Root)!);
            (int exitCode, string stderr) = await RunExtractorAsync(run, exe).ConfigureAwait(false);
            if (exitCode != 0)
            {
                throw new InvalidOperationException(Strings.Addons_ExtractingGameIconsFailedExitCode + exitCode + Strings.Addons_Symbol10 + Tail(stderr));
            }

            if (!File.Exists(Path.Combine(run.Root, IndexFileName)))
            {
                throw new InvalidOperationException(Strings.Addons_MapAssetExtractorFinishedWithoutIconsJson + Tail(stderr));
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

    // No window; output and errors are redirected. Standard output is read only to drain it, so the extractor does not hang when the pipe fills.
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

        // Parameterless WaitForExit waits until the asynchronously read standard error is fully read.
        process.WaitForExit();
        run.Cts.Token.ThrowIfCancellationRequested();
        lock (stderr)
        {
            return (process.ExitCode, string.Join(Environment.NewLine, stderr));
        }
    }

    // End the whole process tree with taskkill /T (Process.Kill in net472 has no entireProcessTree); if taskkill fails, end only this process.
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
            // The process already exited or was disposed, or taskkill is unavailable: nothing else to do, ignore.
        }
    }

    /// <summary>Quotes by Windows command-line rules. Trailing backslashes must be doubled, otherwise they swallow the closing quote (such as D:\).</summary>
    static string Quote(string arg) => "\"" + Regex.Replace(arg, @"(\\+)$", "$1$1") + "\"";

    // The error message carries only the last lines of standard error, so the whole output does not land in the popup.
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
            throw new InvalidDataException(Strings.Addons_IconsJsonCanTBeParsed + file, ex);
        }

        int format = ReadInt(json, "format", -1);
        if (format != FormatVersion)
        {
            throw new InvalidDataException(Strings.Addons_UnsupportedIconsJsonFormat + format + Strings.Addons_Symbol + file);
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

    // Images are read as frozen BitmapImages: OnLoad releases the file after decoding, so cached pngs are not locked; frozen images can be used across threads. A missing file or decode failure counts as no image.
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
            // Decoder exception types vary (IO, NotSupported and so on); one bad image must not stop the whole icon table from opening.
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
            : throw new InvalidDataException(Strings.Addons_IconsJson + name + Strings.Addons_IsMissingOrNotANumber + file);

    static string? ReadString(JObject o, string name)
        => o[name] is JValue { Type: JTokenType.String } value ? value.Value as string : null;

    static string RequiredString(JObject o, string name, string file)
        => ReadString(o, name) ?? throw new InvalidDataException(Strings.Addons_IconsJson + name + Strings.Addons_IsMissing + file);

    /// <summary>One extraction run, shared by callers for the same root.</summary>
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

        /// <summary>Extraction result: the root, an exception, or cancellation.</summary>
        public TaskCompletionSource<string> Completion { get; }

        /// <summary>Completes after the extractor process ends and the run is removed from the registry.</summary>
        public TaskCompletionSource<bool> Ended { get; }

        /// <summary>The previous cancelled run for the same root whose process may not have exited yet; this run waits for it to end.</summary>
        public ExtractionRun? Previous { get; set; }

        /// <summary>Number of callers waiting for the result; read and written only under gate.</summary>
        public int Callers { get; set; }
    }
}

/// <summary>A loaded set of vanilla icons: items by index, plugins by frame name.</summary>
internal sealed class GameIconSet
{
    readonly Dictionary<int, GameItemIcon> items = new Dictionary<int, GameItemIcon>();
    readonly Dictionary<string, GameEnhancerIcon> enhancers = new Dictionary<string, GameEnhancerIcon>(StringComparer.Ordinal);

    public GameIconSet(string root, IReadOnlyList<GameItemIcon> itemIcons, IReadOnlyList<GameEnhancerIcon> enhancerIcons)
    {
        Root = root;
        Items = itemIcons;
        Enhancers = enhancerIcons;
        // Duplicate indices or frame names: only the first counts, matching the extractor's one-entry-per-index convention.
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

    /// <summary>Cache root.</summary>
    public string Root { get; }

    public IReadOnlyList<GameItemIcon> Items { get; }

    public IReadOnlyList<GameEnhancerIcon> Enhancers { get; }

    public GameItemIcon? FindItem(int index) => items.TryGetValue(index, out GameItemIcon? item) ? item : null;

    public GameEnhancerIcon? FindEnhancer(string name) => enhancers.TryGetValue(name, out GameEnhancerIcon? enhancer) ? enhancer : null;

    /// <summary>
    /// Display name of a user: picks one from names by the current UI language, falling back to English, then any, then the key.
    /// Traditional Chinese (zh-Hant, zh-TW, zh-HK, zh-MO) uses zh-tc and other Chinese uses zh-cn, matching the language keys in icons.json.
    /// </summary>
    public static string DisplayName(GameIconUsage usage)
    {
        // Named and the FirstOrDefault below already exclude blank names, so name here is either non-empty or null.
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

    // On .NET Framework the Traditional Chinese name is zh-CHT; on newer versions it is zh-Hant. Taiwan, Hong Kong and Macau regions also count as Traditional.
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

/// <summary>Vanilla icon for one item index. Image is null when there is no image (file is null), and it is not shown in the picker.</summary>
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

    /// <summary>Items using this index (empty when unused).</summary>
    public IReadOnlyList<GameIconUsage> UsedBy { get; }
}

/// <summary>A plugin enhancer icon, by frame name.</summary>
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

/// <summary>One item or skill using an icon: key is its identifier, Names are its names per language (language keys: see <see cref="GameIconSet.DisplayName"/>).</summary>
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
