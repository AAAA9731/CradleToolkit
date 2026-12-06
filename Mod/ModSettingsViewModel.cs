using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Mod;

/// <summary>依赖列表里的一行。类型保持 public，XAML 绑定按公开属性反射取值。</summary>
public sealed class ModDependencyRow : ObservableObject
{
    string id = "";
    string minVersion = "";

    public string Id { get => id; set => SetProperty(ref id, value); }

    public string MinVersion { get => minVersion; set => SetProperty(ref minVersion, value); }
}

/// <summary>自动找到的一份游戏安装，页面上显示成可点的链接。</summary>
public sealed class GameInstallOption
{
    internal GameInstallOption(GameFolderInfo info)
    {
        Directory = info.Directory;
        Label = $"{info.Directory}  ({(info.Version ?? "version unknown")}{(info.HasCradleLoader ? "" : ", no CradleLoader")})";
    }

    public string Directory { get; }

    public string Label { get; }
}

/// <summary>
/// 编辑页的一份快照。撤消、重做、"改过没有" 都靠整份字段比较。Dependencies 是每行一个 "Id\tMinVersion"，空行也算，
/// 这样正在填的空行撤消得回来。
/// </summary>
internal sealed record ModInfoSnapshot(
    string Id,
    string Version,
    string ModName,
    string Author,
    string Description,
    string Url,
    string GameVersion,
    string Dependencies,
    string GameDir,
    bool Deploy);

/// <summary>
/// Main.cminfo 编辑页的数据：清单各项（<see cref="ModAbout"/>）和只对本机有效的设置（游戏目录、编译后部署，存在 .csproj.user）。
/// 文本框里不合法的值留着、报错、不让存（<see cref="Error"/>），免得悄悄存成旧值。撤消、重做按字段快照记。
/// 只读（不是项目根目录下的 Main.cminfo，或读不出来）时所有输入都不可用，也不记撤消。
/// </summary>
public sealed class ModSettingsViewModel : ObservableObject
{
    // 同一个字段一秒内接着改（打字）合成一步撤消。
    const int MaxUndoSteps = 200;
    const string OnlyInfoFileMessage = "Only Main.cminfo in the root of a CradleLoader mod project is used.";

    string id = "";
    string version = "";
    string modName = "";
    string author = "";
    string description = "";
    string url = "";
    string gameVersion = "";
    string gameDir = "";
    bool deploy;

    ModProject? project;
    ModAbout? about; // 读进来的清单：保存时在它上面改，认不出的元素、注释原样留着
    string filePath = "";
    string readError = "";
    string? fallbackGameDir;
    string fallbackSource = "";

    GameFolderInfo? game;
    bool searchingGame;
    bool searchFoundNothing;
    CancellationTokenSource? searchCancel;
    string gameStatus = "";
    bool gameStatusIsProblem;
    string error = "";
    string bannerText = "";
    bool isReadOnly;
    bool isDirty;

    // 撤消、重做：快照。suspend 为正时（读文件、撤消、重做、铺字段）字段的变化不算编辑。
    readonly List<ModInfoSnapshot> undoStack = new();
    readonly List<ModInfoSnapshot> redoStack = new();
    ModInfoSnapshot current = null!;
    ModInfoSnapshot saved = null!;
    string? lastKey;
    DateTime lastChange;
    int suspend;

    public ModSettingsViewModel()
    {
        Dependencies.CollectionChanged += OnDependenciesChanged;
        current = saved = Snapshot();
    }

    // ---- 清单 ----

    public string Id { get => id; set { if (SetProperty(ref id, value)) Edited(nameof(Id)); } }

    public string Version { get => version; set { if (SetProperty(ref version, value)) Edited(nameof(Version)); } }

    public string ModName { get => modName; set { if (SetProperty(ref modName, value)) Edited(nameof(ModName)); } }

    public string Author { get => author; set { if (SetProperty(ref author, value)) Edited(nameof(Author)); } }

    public string Description { get => description; set { if (SetProperty(ref description, value)) Edited(nameof(Description)); } }

    public string Url { get => url; set { if (SetProperty(ref url, value)) Edited(nameof(Url)); } }

    public string GameVersion
    {
        get => gameVersion;
        set
        {
            if (SetProperty(ref gameVersion, value))
            {
                ComposeGameStatus();
                Edited(nameof(GameVersion));
            }
        }
    }

    public ObservableCollection<ModDependencyRow> Dependencies { get; } = new();

    public bool HasNoDependencies => Dependencies.Count == 0;

    // ---- 只对这台电脑有效（.csproj.user）----

    /// <summary>项目自己的游戏目录；空表示用 <see cref="GameDirHint"/> 里那个后备目录。</summary>
    public string GameDir
    {
        get => gameDir;
        set
        {
            if (SetProperty(ref gameDir, value))
            {
                RefreshGame();
                Edited(nameof(GameDir));
            }
        }
    }

    public string GameDirHint => fallbackGameDir == null
        ? "The folder that contains AliceInCradle.exe"
        : $"{fallbackGameDir}  ({fallbackSource})";

    public bool Deploy { get => deploy; set { if (SetProperty(ref deploy, value)) Edited(nameof(Deploy)); } }

    /// <summary>自动搜到的游戏安装里没被选中的那些，供作者换一个。</summary>
    public ObservableCollection<GameInstallOption> OtherInstalls { get; } = new();

    public bool HasOtherInstalls => OtherInstalls.Count != 0;

    /// <summary>正在本机搜游戏（打开时哪儿都没设置游戏目录才搜）。</summary>
    public bool SearchingGame
    {
        get => searchingGame;
        private set
        {
            if (SetProperty(ref searchingGame, value))
            {
                ComposeGameStatus();
            }
        }
    }

    public string GameStatus { get => gameStatus; private set => SetProperty(ref gameStatus, value); }

    public bool GameStatusIsProblem { get => gameStatusIsProblem; private set => SetProperty(ref gameStatusIsProblem, value); }

    /// <summary>选中的游戏的版本号，没有游戏或读不出版本时为 null。</summary>
    public string? DetectedGameVersion => game is { IsGame: true, Version: { } v } && ModRules.IsGameVersion(v) ? v : null;

    public bool CanUseDetectedGameVersion => DetectedGameVersion != null && !string.Equals(GameVersion.Trim(), DetectedGameVersion, StringComparison.Ordinal);

    public string UseDetectedGameVersionText => $"Use {DetectedGameVersion}";

    /// <summary>本机设置那一块的说明：存到哪个文件、空着时用什么。</summary>
    public string LocalNote => project == null
        ? string.Empty
        : fallbackGameDir == null
            ? $"Saved in {Path.GetFileName(project.UserFile)}, only for this computer."
            : $"Saved in {Path.GetFileName(project.UserFile)}, only for this computer. Leave the folder empty to use the one shown in grey.";

    // ---- 页面状态 ----

    /// <summary>第一条校验错误；没有错误时为空串。</summary>
    public string Error { get => error; private set { if (SetProperty(ref error, value)) { OnPropertyChanged(nameof(IsValid)); OnPropertyChanged(nameof(CanExport)); } } }

    public bool IsValid => Error.Length == 0;

    /// <summary>有字段填错时的存盘原因（就是 <see cref="Error"/>），没有则为空串。</summary>
    public string SaveProblem => Error;

    /// <summary>编辑页的横幅：不是项目根目录下的 Main.cminfo，或者读不出来。没有时为空串。</summary>
    public string BannerText { get => bannerText; private set { if (SetProperty(ref bannerText, value)) OnPropertyChanged(nameof(HasBanner)); } }

    public bool HasBanner => BannerText.Length != 0;

    /// <summary>只读：所有输入不可用，不能存。</summary>
    public bool IsReadOnly
    {
        get => isReadOnly;
        private set
        {
            if (SetProperty(ref isReadOnly, value))
            {
                OnPropertyChanged(nameof(IsEditable));
                OnPropertyChanged(nameof(CanExport));
                OnUndoStateChanged();
            }
        }
    }

    public bool IsEditable => !IsReadOnly;

    /// <summary>有 .csproj 时才有本机设置（只读的 Main.cminfo 没有）。</summary>
    public bool HasProject => project != null;

    /// <summary>改过、还没存（编辑器标签页上的 *）。</summary>
    public bool IsDirty { get => isDirty; private set => SetProperty(ref isDirty, value); }

    public bool CanUndo => undoStack.Count > 0 && !IsReadOnly;

    public bool CanRedo => redoStack.Count > 0 && !IsReadOnly;

    /// <summary>能导出 .cmod：字段都对、不是只读。导出前会先存。</summary>
    public bool CanExport => !IsReadOnly && IsValid;

    /// <summary>页面标题：项目名。</summary>
    public string Heading => project?.Name ?? "Mod info";

    /// <summary>页面上显示的文件路径。</summary>
    public string PathText => filePath;

    /// <summary>这个编辑页对应的模组项目；只读或者没有项目时为 null。</summary>
    internal ModProject? OwningProject => project;

    // ---- 读、存 ----

    /// <summary>
    /// 打开 Main.cminfo（<paramref name="isReload"/> 为 false），或者文件在外面被改后重新载入（为 true）。
    /// 打开时读不出来（格式错、被占用）就转只读、写原因；重新载入读不出来则抛出，编辑页里的内容一点不动。
    /// 不是项目根目录下的 Main.cminfo 也转只读，但字段照常显示，方便看。
    /// </summary>
    public void LoadFromFile(string infoPath, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ModAbout doc;
        string problem = string.Empty;
        try
        {
            // 文件不存在时当作新的（和保存时创建的一样，默认 Id 取项目名）。
            doc = ModAbout.Load(infoPath) ?? new ModAbout();
        }
        catch (Exception ex) when (!isReload && (ex is FormatException or XmlException or IOException or UnauthorizedAccessException))
        {
            doc = new ModAbout();
            problem = ex.Message;
        }

        ModProject? found = ModProject.ForInfoFile(infoPath);
        string dir = Path.GetDirectoryName(infoPath) ?? string.Empty;
        string? fallback = GameFolder.FromPathFileAbove(dir, out string? pathFile) ?? GameFolder.ReadMachineDefault();
        fallbackGameDir = fallback;
        fallbackSource = pathFile != null ? pathFile : "this computer's default";

        project = found;
        filePath = infoPath;
        readError = problem;
        about = doc;

        ModInfoSnapshot loaded = new ModInfoSnapshot(
            doc.Id, doc.Version, doc.Name, doc.Author, doc.Description.Replace("\r\n", "\n").Replace("\n", "\r\n"), doc.Url, doc.GameVersion,
            string.Join("\n", doc.Dependencies.Select(d => d.Id + "\t" + d.MinVersion)),
            found?.GetUserProperty(ModProject.GameDirProperty) ?? string.Empty,
            string.Equals(found?.GetUserProperty(ModProject.DeployProperty), "true", StringComparison.OrdinalIgnoreCase));

        if (isReload)
        {
            // 重新载入记成一步撤消（和 Cui 编辑器一样），撤消能回到重新载入之前的样子。
            if (loaded != current)
            {
                undoStack.Add(current);
                if (undoStack.Count > MaxUndoSteps)
                {
                    undoStack.RemoveAt(0);
                }
            }

            redoStack.Clear();
        }
        else
        {
            undoStack.Clear();
            redoStack.Clear();
        }

        suspend++;
        try
        {
            Apply(loaded);
        }
        finally
        {
            suspend--;
        }

        current = saved = loaded;
        lastKey = null;
        IsDirty = false;

        string banner = string.Join("\n", new[]
        {
            found == null ? OnlyInfoFileMessage : null,
            problem.Length != 0 ? $"This file couldn't be read, so it's shown read-only: {problem}" : null,
        }.OfType<string>());
        BannerText = banner;
        IsReadOnly = found == null || problem.Length != 0;
        OnUndoStateChanged();

        RefreshGame();
        if (!IsReadOnly)
        {
            // 哪儿都没设置游戏目录（多半是第一次用）：在本机找一找；找到就填上，之后作者可以换。
            if (EffectiveGameDir == null)
            {
                StartSearch();
            }
            else if (GameVersion.Trim().Length == 0 && DetectedGameVersion != null)
            {
                // 清单里还没写游戏版本时，先填上选中那份游戏的版本：一个包只对应一个游戏版本。
                GameVersion = DetectedGameVersion;
            }
        }

        Validate();
    }

    /// <summary>
    /// 存进 Main.cminfo（清单各项），再把本机设置写进 .csproj.user。调用方先确认 <see cref="IsValid"/> 和 <see cref="IsReadOnly"/>。
    /// 写 Main.cminfo 失败时抛异常、什么都不记为已存；写 .csproj.user 失败时 Main.cminfo 已经存好了。
    /// </summary>
    public void SaveToFile(string infoPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (IsReadOnly || project == null)
        {
            return;
        }

        ModAbout target = about ?? new ModAbout();
        target.Id = Id.Trim();
        target.Version = Version.Trim();
        target.Name = ModName;
        target.Author = Author;
        target.Description = Description;
        target.Url = Url;
        target.GameVersion = GameVersion.Trim();
        target.Dependencies.Clear();
        foreach (ModDependencyRow row in Dependencies.Where(row => row.Id.Trim().Length != 0))
        {
            target.Dependencies.Add(new ModAboutDependency(row.Id.Trim(), row.MinVersion.Trim()));
        }

        target.Save(infoPath);
        about = target;

        string gameDir = GameFolder.Normalize(GameDir);
        project.SetUserProperty(ModProject.GameDirProperty, gameDir.Length == 0 ? null : gameDir);
        project.SetUserProperty(ModProject.DeployProperty, Deploy ? "true" : null);
        project.SaveProjectFiles();
        project.EnsureResFolder();

        // 选过的有效游戏目录记成本机默认，之后新建的模组项目直接能编译。
        if (gameDir.Length != 0 && GameFolder.Inspect(gameDir).IsGame)
        {
            try
            {
                GameFolder.WriteMachineDefault(gameDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        saved = current;
        IsDirty = false;
    }

    /// <summary>路径变了（另存为、改名）：重新判断是不是项目根目录下的 Main.cminfo，不是就转只读。</summary>
    public void UpdatePath(string infoPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        filePath = infoPath;
        project = ModProject.ForInfoFile(infoPath);
        BannerText = project == null ? OnlyInfoFileMessage : string.Empty;
        IsReadOnly = project == null || readError.Length != 0;
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(PathText));
        OnPropertyChanged(nameof(LocalNote));
        OnPropertyChanged(nameof(HasProject));
    }

    /// <summary>编辑页关掉时调用：停掉还在找游戏的后台搜索。</summary>
    public void Close()
    {
        searchCancel?.Cancel();
        searchCancel = null;
    }

    // ---- 撤消、重做 ----

    public void Undo()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!CanUndo)
        {
            return;
        }

        redoStack.Add(current);
        ModInfoSnapshot target = undoStack[undoStack.Count - 1];
        undoStack.RemoveAt(undoStack.Count - 1);
        Restore(target);
    }

    public void Redo()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!CanRedo)
        {
            return;
        }

        undoStack.Add(current);
        ModInfoSnapshot target = redoStack[redoStack.Count - 1];
        redoStack.RemoveAt(redoStack.Count - 1);
        Restore(target);
    }

    // ---- 游戏目录 ----

    /// <summary>自动搜到游戏安装了：作者还没自己填目录时，选最合适的那份（装了 CradleLoader、版本新的优先）填上，其余的列出来备选。</summary>
    internal void ApplyFoundInstalls(IReadOnlyList<GameFolderInfo> installs)
    {
        searchFoundNothing = installs.Count == 0;
        SearchingGame = false;
        string? chosen = null;
        if (GameFolder.Normalize(GameDir).Length == 0 && installs.Count != 0)
        {
            chosen = installs[0].Directory;
            GameDir = chosen;
            if (GameVersion.Trim().Length == 0 && DetectedGameVersion != null)
            {
                GameVersion = DetectedGameVersion;
            }
        }

        OtherInstalls.Clear();
        foreach (GameFolderInfo install in installs.Where(i => !string.Equals(i.Directory, chosen ?? GameFolder.Normalize(GameDir), StringComparison.OrdinalIgnoreCase)))
        {
            OtherInstalls.Add(new GameInstallOption(install));
        }
        OnPropertyChanged(nameof(HasOtherInstalls));
        ComposeGameStatus();
    }

    /// <summary>实际生效的游戏目录；都没设置时返回 null。</summary>
    internal string? EffectiveGameDir => GameFolder.Normalize(GameDir) is { Length: > 0 } dir ? dir : fallbackGameDir;

    void StartSearch()
    {
        searchCancel?.Cancel();
        searchCancel = new CancellationTokenSource();
        searchFoundNothing = false;
        SearchingGame = true;

        // 找游戏要几秒，放到后台；结果回到界面线程（编辑页的字段只能在那里改）。
        _ = SearchGameAsync(searchCancel.Token);
    }

    async Task SearchGameAsync(CancellationToken token)
    {
        List<GameFolderInfo> installs;
        try
        {
            installs = await Task.Run(() => GameFolder.FindInstalls(TimeSpan.FromSeconds(8), token));
        }
        catch (Exception)
        {
            installs = new List<GameFolderInfo>();
        }

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!token.IsCancellationRequested)
        {
            ApplyFoundInstalls(installs);
        }
    }

    void RefreshGame()
    {
        string? dir = EffectiveGameDir;
        game = dir == null ? null : GameFolder.Inspect(dir);
        OnPropertyChanged(nameof(DetectedGameVersion));
        OnPropertyChanged(nameof(CanUseDetectedGameVersion));
        OnPropertyChanged(nameof(UseDetectedGameVersionText));
        ComposeGameStatus();
    }

    void ComposeGameStatus()
    {
        OnPropertyChanged(nameof(CanUseDetectedGameVersion));
        if (game == null && SearchingGame)
        {
            GameStatus = "Looking for AliceInCradle on this computer...";
            GameStatusIsProblem = false;
            return;
        }

        if (game == null)
        {
            GameStatus = (searchFoundNothing ? "No AliceInCradle was found on this computer. " : "Not set. ")
                + "Click Browse and pick AliceInCradle.exe; until then the project can't reference the game and CradleLoader.";
            GameStatusIsProblem = true;
            return;
        }

        if (!game.IsGame)
        {
            GameStatus = "This folder isn't an AliceInCradle installation (AliceInCradle_Data\\Managed\\Assembly-CSharp.dll not found).";
            GameStatusIsProblem = true;
            return;
        }

        var parts = new List<string> { game.Version == null ? "AliceInCradle (version unknown)" : $"AliceInCradle {game.Version}" };
        bool problem = false;
        if (game.HasCradleLoader)
        {
            parts.Add("CradleLoader installed");
        }
        else
        {
            parts.Add("CradleLoader is not installed here");
            problem = true;
        }

        string target = GameVersion.Trim();
        if (target.Length != 0 && game.Version != null && !string.Equals(target, game.Version, StringComparison.Ordinal))
        {
            parts.Add($"this mod targets {target}, so this game will ignore it");
            problem = true;
        }

        GameStatus = string.Join("  ·  ", parts);
        GameStatusIsProblem = problem;
    }

    // ---- 内部 ----

    /// <summary>字段被用户改了（<paramref name="key"/> 是改的属性）：记撤消、标脏，并重新校验。</summary>
    void Edited(string key)
    {
        if (suspend == 0)
        {
            RecordEdit(key);
        }

        Validate();
    }

    void RecordEdit(string key)
    {
        if (IsReadOnly)
        {
            return;
        }

        ModInfoSnapshot now = Snapshot();
        if (now == current)
        {
            return;
        }

        // 同一个字段一秒内接着改，合成一步撤消，不再压栈。
        bool merge = key == lastKey && DateTime.UtcNow - lastChange < TimeSpan.FromSeconds(1);
        if (!merge)
        {
            undoStack.Add(current);
            if (undoStack.Count > MaxUndoSteps)
            {
                undoStack.RemoveAt(0);
            }
        }

        redoStack.Clear();
        current = now;
        lastKey = key;
        lastChange = DateTime.UtcNow;
        IsDirty = current != saved;
        OnUndoStateChanged();
    }

    void Restore(ModInfoSnapshot target)
    {
        suspend++;
        try
        {
            Apply(target);
        }
        finally
        {
            suspend--;
        }

        current = target;
        lastKey = null;
        IsDirty = current != saved;
        OnUndoStateChanged();
        Validate();
    }

    // 把快照铺到字段上（调用方挂起记录）。
    void Apply(ModInfoSnapshot s)
    {
        Id = s.Id;
        Version = s.Version;
        ModName = s.ModName;
        Author = s.Author;
        Description = s.Description;
        Url = s.Url;
        GameVersion = s.GameVersion;
        GameDir = s.GameDir;
        Deploy = s.Deploy;

        Dependencies.Clear();
        if (s.Dependencies.Length != 0)
        {
            foreach (string line in s.Dependencies.Split('\n'))
            {
                int tab = line.IndexOf('\t');
                Dependencies.Add(new ModDependencyRow { Id = line.Substring(0, tab), MinVersion = line.Substring(tab + 1) });
            }
        }
    }

    ModInfoSnapshot Snapshot() => new(
        Id, Version, ModName, Author, Description, Url, GameVersion,
        string.Join("\n", Dependencies.Select(r => r.Id + "\t" + r.MinVersion)),
        GameDir, Deploy);

    void OnUndoStateChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    void OnDependenciesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (ModDependencyRow row in e.OldItems?.OfType<ModDependencyRow>() ?? Enumerable.Empty<ModDependencyRow>())
        {
            row.PropertyChanged -= OnDependencyRowChanged;
        }
        foreach (ModDependencyRow row in e.NewItems?.OfType<ModDependencyRow>() ?? Enumerable.Empty<ModDependencyRow>())
        {
            row.PropertyChanged += OnDependencyRowChanged;
        }
        OnPropertyChanged(nameof(HasNoDependencies));
        Edited("Dependencies");
    }

    void OnDependencyRowChanged(object? sender, PropertyChangedEventArgs e) => Edited("Dependency");

    void Validate() => Error = FirstProblem() ?? "";

    string? FirstProblem()
    {
        if (ModRules.CheckId(Id) is { } idProblem)
        {
            return idProblem;
        }
        if (ModRules.IsReservedId(Id))
        {
            return $"Id '{Id.Trim()}' is reserved.";
        }
        if (Version.Trim().Length == 0)
        {
            return "Version is required, for example 1.0.0.";
        }
        if (!ModRules.IsVersion(Version))
        {
            return $"Version '{Version.Trim()}' is not a semantic version such as 1.0.0 or 1.2.0-beta.";
        }
        if (GameVersion.Trim().Length != 0 && !ModRules.IsGameVersion(GameVersion))
        {
            return $"Game version '{GameVersion.Trim()}' must be a full version such as 0.30i, or empty for any version.";
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ModDependencyRow row in Dependencies)
        {
            string depId = row.Id.Trim();
            if (depId.Length == 0 && row.MinVersion.Trim().Length == 0)
            {
                continue;
            }
            if (ModRules.CheckId(depId, "Dependency Id") is { } depProblem)
            {
                return depProblem;
            }
            if (string.Equals(depId, Id.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return "The mod can't depend on itself.";
            }
            if (!seen.Add(depId))
            {
                return $"'{depId}' is listed twice under Dependencies.";
            }
            if (row.MinVersion.Trim().Length != 0 && !ModRules.IsVersion(row.MinVersion))
            {
                return $"Min version '{row.MinVersion.Trim()}' of '{depId}' is not a semantic version such as 1.0.0.";
            }
        }

        return null;
    }
}
