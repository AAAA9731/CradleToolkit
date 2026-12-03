using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CradleToolkit.Mod;

/// <summary>依赖列表里的一行。类型保持 public，XAML 绑定按公开属性反射取值。</summary>
public sealed class ModDependencyRow : ObservableObject
{
    string id = "";
    string minVersion = "";

    public string Id { get => id; set => SetProperty(ref id, value); }

    public string MinVersion { get => minVersion; set => SetProperty(ref minVersion, value); }
}

/// <summary>自动找到的一份游戏安装，窗口里显示成可点的链接。</summary>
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

/// <summary>Mod Settings 窗口的状态：About.xml 的各项、本机设置，以及据此算出的校验结果和游戏目录状态。</summary>
public sealed class ModSettingsViewModel : ObservableObject
{
    readonly string? fallbackGameDir;
    readonly string fallbackSource;

    string id = "";
    string version = "";
    string modName = "";
    string author = "";
    string description = "";
    string url = "";
    string gameVersion = "";
    string gameDir = "";
    bool deploy;

    GameFolderInfo? game;
    bool searchingGame;
    bool searchFoundNothing;
    string gameStatus = "";
    bool gameStatusIsProblem;
    string error = "";

    /// <param name="fallbackGameDir">项目自己没填游戏目录时实际用的目录（aic_path.txt 或本机默认），没有为 null。</param>
    /// <param name="fallbackSource">上面那个目录的来源，显示用。</param>
    internal ModSettingsViewModel(string? fallbackGameDir, string fallbackSource)
    {
        this.fallbackGameDir = fallbackGameDir;
        this.fallbackSource = fallbackSource;
        Dependencies.CollectionChanged += OnDependenciesChanged;
        RefreshGame();
    }

    public string Id { get => id; set { if (SetProperty(ref id, value)) Validate(); } }

    public string Version { get => version; set { if (SetProperty(ref version, value)) Validate(); } }

    public string ModName { get => modName; set => SetProperty(ref modName, value); }

    public string Author { get => author; set => SetProperty(ref author, value); }

    public string Description { get => description; set => SetProperty(ref description, value); }

    public string Url { get => url; set => SetProperty(ref url, value); }

    public string GameVersion
    {
        get => gameVersion;
        set
        {
            if (SetProperty(ref gameVersion, value))
            {
                ComposeGameStatus();
                Validate();
            }
        }
    }

    public ObservableCollection<ModDependencyRow> Dependencies { get; } = new();

    public bool HasNoDependencies => Dependencies.Count == 0;

    /// <summary>项目自己的游戏目录（存在 .csproj.user）；空表示用 <see cref="GameDirHint"/> 里那个后备目录。</summary>
    public string GameDir
    {
        get => gameDir;
        set
        {
            if (SetProperty(ref gameDir, value))
            {
                RefreshGame();
            }
        }
    }

    public string GameDirHint => fallbackGameDir == null
        ? "The folder that contains AliceInCradle.exe"
        : $"{fallbackGameDir}  ({fallbackSource})";

    public bool Deploy { get => deploy; set => SetProperty(ref deploy, value); }

    /// <summary>自动搜到的游戏安装里没被选中的那些，供作者换一个。</summary>
    public ObservableCollection<GameInstallOption> OtherInstalls { get; } = new();

    public bool HasOtherInstalls => OtherInstalls.Count != 0;

    /// <summary>正在本机搜游戏（窗口打开时哪儿都没设置游戏目录才搜）。</summary>
    public bool SearchingGame
    {
        get => searchingGame;
        set
        {
            if (SetProperty(ref searchingGame, value))
            {
                ComposeGameStatus();
            }
        }
    }

    /// <summary>
    /// 搜索结果回来了：作者还没自己填目录时，选最合适的那份（装了 CradleLoader、版本新的优先）填上，其余的列出来备选。
    /// </summary>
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

    public string GameStatus { get => gameStatus; private set => SetProperty(ref gameStatus, value); }

    public bool GameStatusIsProblem { get => gameStatusIsProblem; private set => SetProperty(ref gameStatusIsProblem, value); }

    /// <summary>选中的游戏的版本号，没有游戏或读不出版本时为 null。</summary>
    public string? DetectedGameVersion => game is { IsGame: true, Version: { } v } && ModRules.IsGameVersion(v) ? v : null;

    public bool CanUseDetectedGameVersion => DetectedGameVersion != null && !string.Equals(GameVersion.Trim(), DetectedGameVersion, StringComparison.Ordinal);

    public string UseDetectedGameVersionText => $"Use {DetectedGameVersion}";

    /// <summary>第一条校验错误；没有错误时为空串。</summary>
    public string Error { get => error; private set { if (SetProperty(ref error, value)) OnPropertyChanged(nameof(IsValid)); } }

    public bool IsValid => Error.Length == 0;

    internal string? EffectiveGameDir => GameFolder.Normalize(GameDir) is { Length: > 0 } dir ? dir : fallbackGameDir;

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

    void OnDependenciesChanged(object sender, NotifyCollectionChangedEventArgs e)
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
        Validate();
    }

    void OnDependencyRowChanged(object sender, PropertyChangedEventArgs e) => Validate();

    internal void Validate() => Error = FirstProblem() ?? "";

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
