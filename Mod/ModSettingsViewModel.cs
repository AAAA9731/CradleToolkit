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

/// <summary>A row in the dependency list. The type stays public because XAML bindings read public properties by reflection.</summary>
public sealed class ModDependencyRow : ObservableObject
{
    string id = "";
    string minVersion = "";

    public string Id { get => id; set => SetProperty(ref id, value); }

    public string MinVersion { get => minVersion; set => SetProperty(ref minVersion, value); }
}

/// <summary>An automatically found game install, shown as a clickable link on the page.</summary>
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
/// A snapshot of the editor page. Undo, redo and "changed or not" all compare whole sets of fields. Dependencies has one "Id\tMinVersion" per line, empty lines included,
/// so an empty row being filled in can be undone.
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
/// Data for the Main.cminfo editor page: the manifest fields (<see cref="ModAbout"/>) and settings for this machine only (game folder, deploy after build, stored in .csproj.user).
/// Invalid values in text boxes are kept, reported and block saving (<see cref="Error"/>), so old values are never saved silently. Undo/redo use field snapshots.
/// When read-only (not the Main.cminfo at the project root, or unreadable) all inputs are disabled and no undo is recorded.
/// </summary>
public sealed class ModSettingsViewModel : ObservableObject
{
    // Consecutive changes to the same field within one second (typing) merge into one undo step.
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
    ModAbout? about; // Manifest as read: saving edits it in place, keeping unrecognized elements and comments as is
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

    // Undo/redo: snapshots. While suspend is positive (reading the file, undo, redo, filling fields) field changes do not count as edits.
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

    // ---- Manifest ----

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

    // ---- Only for this computer (.csproj.user) ----

    /// <summary>The project's own game folder; empty means the fallback folder in <see cref="GameDirHint"/>.</summary>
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

    /// <summary>Automatically found game installs that are not selected, for the author to switch to.</summary>
    public ObservableCollection<GameInstallOption> OtherInstalls { get; } = new();

    public bool HasOtherInstalls => OtherInstalls.Count != 0;

    /// <summary>Searching this machine for the game (only when no game folder is set anywhere on open).</summary>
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

    /// <summary>Version of the selected game; null when there is no game or the version cannot be read.</summary>
    public string? DetectedGameVersion => game is { IsGame: true, Version: { } v } && ModRules.IsGameVersion(v) ? v : null;

    public bool CanUseDetectedGameVersion => DetectedGameVersion != null && !string.Equals(GameVersion.Trim(), DetectedGameVersion, StringComparison.Ordinal);

    public string UseDetectedGameVersionText => $"Use {DetectedGameVersion}";

    /// <summary>Description of the local settings section: which file they are stored in and what is used when empty.</summary>
    public string LocalNote => project == null
        ? string.Empty
        : fallbackGameDir == null
            ? $"Saved in {Path.GetFileName(project.UserFile)}, only for this computer."
            : $"Saved in {Path.GetFileName(project.UserFile)}, only for this computer. Leave the folder empty to use the one shown in grey.";

    // ---- Page state ----

    /// <summary>First validation error; empty string when there are none.</summary>
    public string Error { get => error; private set { if (SetProperty(ref error, value)) { OnPropertyChanged(nameof(IsValid)); OnPropertyChanged(nameof(CanExport)); } } }

    public bool IsValid => Error.Length == 0;

    /// <summary>Reason saving is blocked when fields are invalid (same as <see cref="Error"/>); empty string otherwise.</summary>
    public string SaveProblem => Error;

    /// <summary>Banner of the editor page: not the Main.cminfo at the project root, or unreadable. Empty string when none.</summary>
    public string BannerText { get => bannerText; private set { if (SetProperty(ref bannerText, value)) OnPropertyChanged(nameof(HasBanner)); } }

    public bool HasBanner => BannerText.Length != 0;

    /// <summary>Read-only: all inputs disabled, cannot save.</summary>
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

    /// <summary>Local settings exist only when there is a .csproj (a read-only Main.cminfo has none).</summary>
    public bool HasProject => project != null;

    /// <summary>Changed and not yet saved (the * on the editor tab).</summary>
    public bool IsDirty { get => isDirty; private set => SetProperty(ref isDirty, value); }

    public bool CanUndo => undoStack.Count > 0 && !IsReadOnly;

    public bool CanRedo => redoStack.Count > 0 && !IsReadOnly;

    /// <summary>Can export .cmod: all fields valid and not read-only. Exporting saves first.</summary>
    public bool CanExport => !IsReadOnly && IsValid;

    /// <summary>Page title: the project name.</summary>
    public string Heading => project?.Name ?? "Mod info";

    /// <summary>File path shown on the page.</summary>
    public string PathText => filePath;

    /// <summary>The mod project for this editor page; null when read-only or there is no project.</summary>
    internal ModProject? OwningProject => project;

    // ---- Reading and saving ----

    /// <summary>
    /// Opens Main.cminfo (<paramref name="isReload"/> false), or reloads after the file was changed outside (true).
    /// If it cannot be read on open (bad format, locked), switches to read-only and shows the reason; if it cannot be read on reload, throws and leaves the page contents untouched.
    /// A Main.cminfo that is not at the project root is also read-only, but its fields are still shown for viewing.
    /// </summary>
    public void LoadFromFile(string infoPath, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ModAbout doc;
        string problem = string.Empty;
        try
        {
            // A missing file counts as new (same as what saving creates, default Id from the project name).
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
            // A reload is recorded as one undo step (like the Cui editor), so undo returns to the state before the reload.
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
            // No game folder set anywhere (most likely first use): search this machine; fill it in when found, the author can change it later.
            if (EffectiveGameDir == null)
            {
                StartSearch();
            }
            else if (GameVersion.Trim().Length == 0 && DetectedGameVersion != null)
            {
                // When the manifest has no game version yet, fill in the version of the selected game: a package targets one game version.
                GameVersion = DetectedGameVersion;
            }
        }

        Validate();
    }

    /// <summary>
    /// Saves the manifest fields to Main.cminfo, then writes local settings to .csproj.user. The caller checks <see cref="IsValid"/> and <see cref="IsReadOnly"/> first.
    /// When writing Main.cminfo fails, throws and nothing is marked saved; when writing .csproj.user fails, Main.cminfo is already saved.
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

        // Remember a valid chosen game folder as the local default so new mod projects build right away.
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

    /// <summary>The path changed (Save As, rename): rechecks whether it is the Main.cminfo at the project root and switches to read-only if not.</summary>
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

    /// <summary>Called when the editor page closes: stops the background search for the game.</summary>
    public void Close()
    {
        searchCancel?.Cancel();
        searchCancel = null;
    }

    // ---- Undo, redo ----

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

    // ---- Game folder ----

    /// <summary>Game installs were found automatically: when the author has not entered a folder, fills in the best one (CradleLoader installed and newer versions first) and lists the rest as alternatives.</summary>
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

    /// <summary>The game folder in effect; null when none is set.</summary>
    internal string? EffectiveGameDir => GameFolder.Normalize(GameDir) is { Length: > 0 } dir ? dir : fallbackGameDir;

    void StartSearch()
    {
        searchCancel?.Cancel();
        searchCancel = new CancellationTokenSource();
        searchFoundNothing = false;
        SearchingGame = true;

        // Finding the game takes a few seconds, so it runs in the background; results return to the UI thread (the page's fields can only change there).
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

    // ---- Internal ----

    /// <summary>The user changed a field (<paramref name="key"/> is the property changed): records undo, marks dirty and revalidates.</summary>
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

        // Consecutive changes to the same field within one second merge into one undo step instead of pushing a new one.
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

    // Apply the snapshot to the fields (the caller suspends recording).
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
