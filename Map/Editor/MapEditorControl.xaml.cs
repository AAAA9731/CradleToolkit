using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.VisualStudio.Shell;
using CradleLoader.Map.Authoring;
using CradleToolkit.Editors;
using CradleToolkit.Map.Assets;
using CradleToolkit.Map.Connections;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor;

/// <summary>Map editor control: menu bar, grouped toolbar, canvas context menu, assets banner, three-column panels and status bar.</summary>
public partial class MapEditorControl : UserControl
{
    private enum BannerState
    {
        None,
        NoGame,
        NeedsExtract,
        Extracting,
        Error,
    }

    /// <summary>Session state a menu item needs; grayed out when not met.</summary>
    private enum Need
    {
        Session,
        Undo,
        Redo,
        Selection,
    }

    private sealed class CommandEntry
    {
        public CommandEntry(MenuItem item, Need need, Func<MapEditSession, bool>? isChecked)
        {
            Item = item;
            Need = need;
            IsChecked = isChecked;
        }

        public MenuItem Item { get; }

        public Need Need { get; }

        public Func<MapEditSession, bool>? IsChecked { get; }
    }

    private readonly Dictionary<MapTool, ToggleButton> _toolButtons = new Dictionary<MapTool, ToggleButton>();

    // Every item in the menu bar and context menu is registered here, and SyncControls refreshes them together.
    private readonly List<CommandEntry> _commands = new List<CommandEntry>();

    private MapEditSession? _session;
    private MapChipCatalog? _catalog;
    private MapChipImages? _images;
    private string? _filePath;
    private string? _gameDirectory;

    // The last asset catalog load failed (corrupt catalog.json and so on). Extract uses this to discard the bad catalog.json first, otherwise EnsureAsync would return it unchanged.
    private bool _catalogLoadFailed;
    private CancellationTokenSource? _extractCts;
    private int _loadVersion;
    private int _missingImages;
    private Point? _lastCursorCell;

    public MapEditorControl()
    {
        InitializeComponent();
        InspectorPanelView.MapEventRequested += (_, e) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OpenMapEvents(e.Kind, e.LabelKey);
        };

        _toolButtons[MapTool.Select] = ToolSelectButton;
        _toolButtons[MapTool.Brush] = ToolBrushButton;
        _toolButtons[MapTool.Rect] = ToolRectButton;
        _toolButtons[MapTool.Erase] = ToolEraseButton;
        _toolButtons[MapTool.Picker] = ToolPickerButton;
        _toolButtons[MapTool.LabelPoint] = ToolLabelButton;

        BuildMenus();

        PreviewKeyDown += OnPreviewKeyDown;

        // A stroke ends on mouse release; refresh after a delay so the undo and redo buttons catch up.
        PreviewMouseUp += (_, _) => _ = ThreadHelper.JoinableTaskFactory.StartOnIdle(() => SyncControls());

        CanvasView.ViewChanged += (_, _) => UpdateZoomText();
        CanvasView.CursorMoved += (_, e) => OnCursorMoved(e.Cell);
        UpdateZoomText();
        UpdateHeader();
        UpdateStatus();
        SyncControls();
    }

    /// <summary>Current session; null when nothing is loaded.</summary>
    public MapEditSession? Session => _session;

    /// <summary>Whether the session differs from the saved state; false when nothing is loaded.</summary>
    public bool IsDirty => _session?.IsDirty ?? false;

    public bool CanUndo => _session?.CanUndo ?? false;

    public bool CanRedo => _session?.CanRedo ?? false;

    /// <summary>Raised when the session's dirty flag changes.</summary>
    public event EventHandler? DirtyChanged;

    /// <summary>Raised by the "Save" command; the pane should go through VS's save instead (same as Ctrl+S).</summary>
    public event EventHandler? SaveRequested;

    public void Undo() => _session?.Undo();

    public void Redo() => _session?.Redo();

    /// <summary>Loads a .cmap and looks for assets: checks the game folder and asset cache first and shows a hint in the banner when something is missing.</summary>
    public void LoadFile(string path) => LoadFile(path, null);

    /// <summary>
    /// Loads a .cmap. When catalogRootOverride is not null, uses that asset root directly without checking the game folder (for tests).
    /// Throws on parse failure, leaving the previous session unchanged.
    /// </summary>
    internal void LoadFile(string path, string? catalogRootOverride)
    {
        // Parse first: failure throws as before and the previous session stays. Probing happens before switching sessions, so when probing finds a problem the new session isn't installed yet and never gets "installed, then treated as failed".
        MapEditSession session = MapEditSession.Load(path);
        var probe = catalogRootOverride == null ? ProbeGame(path) : default;
        _loadVersion++;
        CancelExtraction();
        SetSession(session, path);
        _catalogLoadFailed = false;

        if (catalogRootOverride != null)
        {
            _gameDirectory = null;
            LoadCatalogFrom(catalogRootOverride);
            return;
        }

        _gameDirectory = probe.GameDirectory;
        if (_gameDirectory == null)
        {
            SetCatalog(null);
            ShowBanner(BannerState.NoGame, probe.UnusableDirectory == null ? null : NotAGameMessage(probe.UnusableDirectory));
        }
        else if (probe.CacheReady)
        {
            LoadCatalogFrom(probe.CacheRoot!);
        }
        else
        {
            SetCatalog(null);
            ShowBanner(BannerState.NeedsExtract);
        }
    }

    /// <summary>
    /// Finds the game folder and asset cache, read-only, without touching controls. When the configured folder is unusable (moved, deleted, or not an AliceInCradle install),
    /// GameDirectory is null and UnusableDirectory records the configured path for the banner to name; both are null when nothing is configured.
    /// </summary>
    private static (string? GameDirectory, string? CacheRoot, bool CacheReady, string? UnusableDirectory) ProbeGame(string path)
    {
        string? directory = null;
        try
        {
            directory = MapGameLocator.FindGameDirectory(path);
            if (directory == null)
            {
                return (null, null, false, null);
            }

            string root = MapAssetCache.GetCacheRoot(directory);
            return (directory, root, MapAssetCache.IsReady(directory), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // An unusable configured folder counts as no game: the map can still be viewed, edited and saved, just without assets.
            return (null, null, false, directory);
        }
    }

    private static string NotAGameMessage(string directory)
        => Strings.Map_GameFolder + directory + Strings.Map_IsNotAnAliceInCradleInstallIt;

    /// <summary>Writes the session to path. Throws on failure (such as an invalid map), leaving the session unchanged.</summary>
    public void SaveFile(string path)
    {
        if (_session == null) throw new InvalidOperationException(Strings.Map_NoMapIsLoaded);
        _session.Save(path);
        UpdateFilePath(path);
    }

    /// <summary>
    /// Called after a rename or Save As: updates only path-related display and mod images, without rereading the file; the session and undo history stay.
    /// </summary>
    public void UpdateFilePath(string path)
    {
        _filePath = path;
        PalettePanelView.FilePath = path;
        InspectorPanelView.FilePath = path;
        UpdateModImages(fresh: false);
        UpdateHeader();
    }

    private void SetSession(MapEditSession session, string path)
    {
        if (_session != null)
        {
            _session.Changed -= OnSessionChanged;
            _session.DirtyChanged -= OnSessionDirtyChanged;
        }

        _session = session;
        _filePath = path;
        session.Changed += OnSessionChanged;
        session.DirtyChanged += OnSessionDirtyChanged;

        UpdateModImages(fresh: true);
        CanvasView.Session = session;
        PalettePanelView.FilePath = path;
        PalettePanelView.Session = session;
        LayersPanelView.Session = session;
        InspectorPanelView.FilePath = path;
        InspectorPanelView.Session = session;
        UpdateHeader();
        SyncControls();
    }

    private void LoadCatalogFrom(string root)
    {
        try
        {
            MapChipCatalog catalog = MapChipCatalog.Load(root);
            _catalogLoadFailed = false;
            SetCatalog(catalog);
            ShowBanner(BannerState.None);
        }
        catch (Exception ex)
        {
            _catalogLoadFailed = true;
            SetCatalog(null);
            ShowBanner(BannerState.Error, Strings.Map_MapChipsCouldNotBeLoaded + ex.Message);
        }
    }

    /// <summary>Called when assets become ready or go missing: updates the image sources of the canvas and panels first, then hands the catalog to the session.</summary>
    private void SetCatalog(MapChipCatalog? catalog)
    {
        _catalog = catalog;
        UpdateModImages(fresh: false);
        _images = catalog == null ? null : new MapChipImages(catalog);
        CanvasView.Images = _images;
        PalettePanelView.Images = _images;
        InspectorPanelView.Images = _images;
        if (_session != null) _session.Catalog = catalog;
        RecountMissing();
        UpdateStatus();
    }

    private void ExtractButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gameDirectory == null || _extractCts != null) return;
        _ = ExtractAsync(_gameDirectory, _loadVersion);
    }

    private void CancelExtractButton_Click(object sender, RoutedEventArgs e) => CancelExtraction();

    private void CancelExtraction() => _extractCts?.Cancel();

    private async Task ExtractAsync(string gameDirectory, int version)
    {
        var cts = new CancellationTokenSource();
        _extractCts = cts;
        ShowBanner(BannerState.Extracting);

        var progress = new Progress<MapAssetProgress>(p =>
        {
            ExtractProgress.IsIndeterminate = p.Total == 0;
            ExtractProgress.Maximum = Math.Max(p.Total, 1);
            ExtractProgress.Value = p.Done;
            ExtractProgressText.Text = p.Done + " / " + p.Total + " " + p.Package;
        });

        try
        {
            // A failed last load means catalog.json may be corrupt; delete it first so EnsureAsync really extracts again.
            if (_catalogLoadFailed) MapAssetCache.DiscardCatalog(gameDirectory);
            string root = await MapAssetCache.EnsureAsync(gameDirectory, progress, cts.Token);
            if (version == _loadVersion) LoadCatalogFrom(root);
        }
        catch (OperationCanceledException)
        {
            if (version == _loadVersion)
                ShowBanner(BannerState.NeedsExtract, Strings.Map_ExtractionCancelledOriginalMapChipsAre);
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
                ShowBanner(BannerState.Error, Strings.Map_ExtractionFailed + ex.Message);
        }
        finally
        {
            _extractCts = null;
            cts.Dispose();
        }
    }

    /// <summary>Replaces the default text when message is not null.</summary>
    private void ShowBanner(BannerState state, string? message = null)
    {
        Banner.Visibility = state == BannerState.None ? Visibility.Collapsed : Visibility.Visible;
        BannerText.Text = message ?? state switch
        {
            BannerState.NoGame => Strings.Map_GameFolderNotFoundSetIt,
            BannerState.NeedsExtract => Strings.Map_OriginalMapChipsAreNotExtracted,
            BannerState.Extracting => Strings.Map_ExtractingOriginalMapChips,
            _ => "",
        };
        bool canExtract = state == BannerState.NeedsExtract || (state == BannerState.Error && _gameDirectory != null && _catalog == null);
        ExtractButton.Visibility = canExtract ? Visibility.Visible : Visibility.Collapsed;
        ProgressRow.Visibility = state == BannerState.Extracting ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSessionDirtyChanged(object? sender, EventArgs e)
    {
        UpdateHeader();
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSessionChanged(object? sender, MapChangedEventArgs e)
    {
        if ((e.Kind & (MapChangeKind.Elements | MapChangeKind.Layers | MapChangeKind.Catalog)) != 0)
            RecountMissing();
        SyncControls();
        UpdateStatus();
    }

    /// <summary>
    /// Mod images (<c>res:</c>) resolve against the Res folder of the .cmap's project; the table is attached to the asset catalog and panels; null when the file is not in a mod project.
    /// When fresh is true (loading a file), always creates a new one, discarding the old list and size caches; otherwise only when the project changed.
    /// </summary>
    private void UpdateModImages(bool fresh)
    {
        MapModImages? images = PalettePanelView.ModImages;
        string? project = _filePath == null ? null : CmapcProject.FindDirectory(_filePath);
        string? projectFull = project == null ? null : Path.GetFullPath(project);
        if (fresh || !string.Equals(images?.ProjectDirectory, projectFull, StringComparison.OrdinalIgnoreCase))
        {
            images = projectFull == null ? null : new MapModImages(projectFull);
            PalettePanelView.ModImages = images;
        }
        if (_catalog != null) _catalog.ModImages = images;
    }

    private void RecountMissing()
    {
        _missingImages = 0;
        if (_session == null || _catalog == null) return;
        foreach (CmapLayer layer in _session.Document.Layers)
        {
            foreach (CmapElement element in layer.Elements)
            {
                bool image = element.Kind == CmapElementKind.Chip || element.Kind == CmapElementKind.Picture;
                if (image && _catalog.Resolve(element.Image) == null) _missingImages++;
            }
        }
    }

    // ---- Start from a vanilla map ----

    private void NewFromVanilla(MapEditSession session)
    {
        if (_gameDirectory == null)
        {
            ShowBanner(BannerState.Error, Strings.Map_GameFolderNotFoundSetIt2);
            return;
        }

        IReadOnlyList<VanillaMaps.Entry> maps;
        try
        {
            maps = VanillaMaps.List(_gameDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The game folder may have been moved after loading; don't let the exception propagate to VS.
            ShowBanner(BannerState.Error, Strings.Map_TheGameFolderCouldNotBe + ex.Message);
            return;
        }
        if (maps.Count == 0)
        {
            ShowBanner(BannerState.Error, Strings.Map_NoVanillaMapsWereFoundIn);
            return;
        }

        var dialog = new VanillaMapDialog(maps, _filePath);
        if (dialog.ShowModal() != true || dialog.SelectedMap == null) return;

        var warnings = new List<string>();
        try
        {
            CradleLoader.Map.Authoring.CmapDocument document = VanillaMaps.Convert(_gameDirectory, dialog.SelectedMap, dialog.MapKey, warnings);
            session.ReplaceDocument(document);
            CanvasView.FitToMap();
            if (warnings.Count != 0)
                ShowBanner(BannerState.Error, Strings.Map_ConvertedWithWarnings + string.Join("; ", warnings));
        }
        catch (Exception ex) when (ex is System.IO.IOException || ex is System.IO.InvalidDataException || ex is FormatException || ex is ArgumentException || ex is KeyNotFoundException)
        {
            ShowBanner(BannerState.Error, Strings.Map_TheVanillaMapCouldNotBe + ex.Message);
        }
    }

    private void EditScript(MapEditSession session)
    {
        var dialog = new MapScriptDialog(session.Document.Key, session.Document.Script);
        if (dialog.ShowModal() != true) return;
        string script = dialog.Script;
        if (script != session.Document.Script)
            session.UpdateMap(d => d.Script = script);
    }

    /// <summary>
    /// Opens the map's C# event file X.cmap.cs (creating the skeleton when missing). When kind is not null, first ensures the event method exists (or jumps to it if it does), then jumps to its line.
    /// </summary>
    private void OpenMapEvents(MapEventKind? kind, string? labelKey)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_filePath == null) return;
        try
        {
            // Whether an existing event binds to the same marker is decided by the map currently in the editor (including unsaved changes).
            CmapDocument? document = _session?.Document;
            Func<string, string?>? canonical = document == null ? null : label => MapCodeBehind.CanonicalLabel(document, label);
            (string path, int line) = MapCodeBehind.Ensure(_filePath, kind, labelKey, canonical);
            MapCodeBehind.Open(path, line);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Strings.Map_CouldnTOpenTheCEvents + ex.Message, Strings.Map_MapEditor, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---- Menus and context menu ----

    private void BuildMenus()
    {
        var file = NewMenu(Strings.Map_File);
        file.Items.Add(Command(Strings.Map_Save2, "Ctrl+S", Need.Session, _ => SaveRequested?.Invoke(this, EventArgs.Empty)));
        file.Items.Add(new Separator());
        file.Items.Add(Command(Strings.Map_NewFromVanillaMap, "", Need.Session, NewFromVanilla));
        file.Items.Add(Command(Strings.Map_MapScript2, "", Need.Session, EditScript));
        file.Items.Add(Command(Strings.Map_CEvents2, "", Need.Session, _ =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OpenMapEvents(null, null);
        }));
        MainMenu.Items.Add(file);

        var edit = NewMenu(Strings.Map_Edit);
        edit.Items.Add(Command(Strings.Map_Undo2, "Ctrl+Z", Need.Undo, s => s.Undo()));
        edit.Items.Add(Command(Strings.Map_Redo2, "Ctrl+Y", Need.Redo, s => s.Redo()));
        edit.Items.Add(new Separator());
        edit.Items.Add(Command(Strings.Map_CuT, "Ctrl+X", Need.Selection, _ => CanvasView.EditCommand(CradleEditCommand.Cut, true)));
        edit.Items.Add(Command(Strings.Map_Copy, "Ctrl+C", Need.Selection, _ => CanvasView.EditCommand(CradleEditCommand.Copy, true)));
        edit.Items.Add(Command(Strings.Map_Delete2, "Del", Need.Selection, s => s.Remove(s.Selection.ToList())));
        edit.Items.Add(Command(Strings.Map_Paste2, "Ctrl+V", Need.Session, Paste));
        edit.Items.Add(Command(Strings.Map_SelectAllInLayer, "Ctrl+A", Need.Session, SelectAllInLayer));
        edit.Items.Add(Command(Strings.Map_ClearSelection, "Esc", Need.Selection, s => s.ClearSelection()));
        edit.Items.Add(new Separator());
        edit.Items.Add(Command(Strings.Map_RotateBrush, "R", Need.Session, s => s.BrushRotation = s.BrushRotation + 1));
        edit.Items.Add(Command(Strings.Map_FlipBrush, "F", Need.Session, s => s.BrushFlip = !s.BrushFlip, s => s.BrushFlip));
        MainMenu.Items.Add(edit);

        var tools = NewMenu(Strings.Map_Tools);
        AddToolItems(tools.Items);
        MainMenu.Items.Add(tools);

        var view = NewMenu(Strings.Map_View);
        view.Items.Add(Command(Strings.Map_ShowGrid, "Ctrl+Shift+G", Need.Session, s => s.ShowGrid = !s.ShowGrid, s => s.ShowGrid));
        view.Items.Add(Command(Strings.Map_ShowLabelPoints, "Ctrl+Shift+L", Need.Session, s => s.ShowLabels = !s.ShowLabels, s => s.ShowLabels));
        view.Items.Add(Command(Strings.Map_ShowInvisibleChips, "Ctrl+Shift+I", Need.Session, s => s.ShowInvisible = !s.ShowInvisible, s => s.ShowInvisible));
        view.Items.Add(Command(Strings.Map_ShowCollision, "Ctrl+Shift+C", Need.Session, s => s.ShowCollision = !s.ShowCollision, s => s.ShowCollision));
        view.Items.Add(new Separator());
        view.Items.Add(Command(Strings.Map_FitToWindow, "Ctrl+0", Need.Session, _ => CanvasView.FitToMap()));
        MainMenu.Items.Add(view);
    }

    private void AddToolItems(ItemCollection items)
    {
        items.Add(ToolCommand(Strings.Map_Select2, MapTool.Select, "V"));
        items.Add(ToolCommand(Strings.Map_Brush2, MapTool.Brush, "B"));
        items.Add(ToolCommand(Strings.Map_RectangleFill, MapTool.Rect, "U"));
        items.Add(ToolCommand(Strings.Map_Erase, MapTool.Erase, "E"));
        items.Add(ToolCommand(Strings.Map_Picker, MapTool.Picker, "I"));
        items.Add(ToolCommand(Strings.Map_LabelPoint, MapTool.LabelPoint, "L"));
    }

    private MenuItem NewMenu(string header)
    {
        var item = new MenuItem { Header = header };
        item.SubmenuOpened += (_, _) => SyncControls();
        return item;
    }

    /// <summary>Creates and registers a menu item; when isChecked is not null, it is checkable and its check state comes from it.</summary>
    private MenuItem Command(string header, string gesture, Need need, Action<MapEditSession> run, Func<MapEditSession, bool>? isChecked = null)
    {
        var item = new MenuItem
        {
            Header = header,
            InputGestureText = gesture,
            IsCheckable = isChecked != null,
        };
        item.Click += (_, _) =>
        {
            if (_session != null) run(_session);
            SyncControls();
        };
        _commands.Add(new CommandEntry(item, need, isChecked));
        return item;
    }

    private MenuItem ToolCommand(string header, MapTool tool, string gesture)
        => Command(header, gesture, Need.Session, s => s.Tool = tool, s => s.Tool == tool);

    private static void SelectAllInLayer(MapEditSession s)
    {
        int index = s.CurrentLayer;
        s.Select(s.Document.Layers[index].Elements.Select(e => new MapElementRef(index, e)).ToList());
    }

    /// <summary>Pastes at the cursor cell ((0, 0) when there is no cursor record yet). The clipboard is filled by the canvas's Ctrl+C; does nothing when the current layer is locked.</summary>
    private void Paste(MapEditSession s)
    {
        Point cell = _lastCursorCell ?? new Point(0, 0);
        List<CmapElement> clones = MapCanvas.ClipboardClonesAt(Math.Floor(cell.X), Math.Floor(cell.Y));
        if (clones.Count == 0) return;
        s.InsertElements(s.CurrentLayer, clones);
    }

    private void OnCursorMoved(Point? cell)
    {
        if (cell is Point p) _lastCursorCell = p;
        UpdateCursorText(cell);
    }

    /// <summary>Refreshes the state (availability and checks) of menu items, toolbar buttons and toggles.</summary>
    private void SyncControls()
    {
        MapEditSession? s = _session;
        ToolStrip.IsEnabled = s != null;
        foreach (KeyValuePair<MapTool, ToggleButton> pair in _toolButtons)
            pair.Value.IsChecked = s != null && s.Tool == pair.Key;
        FlipButton.IsChecked = s != null && s.BrushFlip;
        GridButton.IsChecked = s != null && s.ShowGrid;
        LabelsButton.IsChecked = s != null && s.ShowLabels;
        InvisibleButton.IsChecked = s != null && s.ShowInvisible;
        CollisionButton.IsChecked = s != null && s.ShowCollision;
        UndoButton.IsEnabled = s != null && s.CanUndo;
        RedoButton.IsEnabled = s != null && s.CanRedo;
        DeleteButton.IsEnabled = s != null && s.Selection.Count > 0;

        foreach (CommandEntry c in _commands)
        {
            c.Item.IsEnabled = s != null && c.Need switch
            {
                Need.Undo => s.CanUndo,
                Need.Redo => s.CanRedo,
                Need.Selection => s.Selection.Count > 0,
                _ => true,
            };
            if (c.IsChecked != null) c.Item.IsChecked = s != null && c.IsChecked(s);
        }
    }

    // ---- Shortcuts ----

    /// <summary>
    /// Control-level shortcuts (tunneling, handled before the canvas): Ctrl+Shift+G/L/I/C toggle display, Ctrl+0 fits the window, Ctrl+A selects the current layer.
    /// V/B/U/E/I/L, R, F, Del, Esc are handled by the canvas; Ctrl+Z/Y/S by VS. Not handled when an input box has focus.
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        MapEditSession? s = _session;
        if (s == null || Keyboard.FocusedElement is TextBoxBase) return;

        ModifierKeys mods = Keyboard.Modifiers;
        if ((mods & ~(ModifierKeys.Control | ModifierKeys.Shift)) != 0 || (mods & ModifierKeys.Control) == 0) return;

        Key key = CradleKeys.Of(e);
        if ((mods & ModifierKeys.Shift) != 0)
        {
            switch (key)
            {
                case Key.G: s.ShowGrid = !s.ShowGrid; break;
                case Key.L: s.ShowLabels = !s.ShowLabels; break;
                case Key.I: s.ShowInvisible = !s.ShowInvisible; break;
                case Key.C: s.ShowCollision = !s.ShowCollision; break;
                default: return;
            }
        }
        else
        {
            switch (key)
            {
                case Key.D0:
                case Key.NumPad0:
                    CanvasView.FitToMap();
                    break;
                case Key.A:
                    SelectAllInLayer(s);
                    break;
                case Key.V:
                    Paste(s);
                    break;
                default:
                    return;
            }
        }

        e.Handled = true;
        SyncControls();
    }

    /// <summary>
    /// VS's edit commands: delete, copy, cut go to the canvas; paste and select all are done here, and paste shares code with Ctrl+V (cursor position from the cell the control recorded).
    /// When <paramref name="execute"/> is false, only reports whether it can be done now.
    /// </summary>
    public bool EditCommand(CradleEditCommand command, bool execute)
    {
        MapEditSession? s = _session;
        if (s == null) return false;
        switch (command)
        {
            case CradleEditCommand.Paste:
                if (!MapCanvas.HasClipboard || s.IsLayerLocked(s.CurrentLayer)) return false;
                if (execute)
                {
                    Paste(s);
                    SyncControls();
                }
                return true;
            case CradleEditCommand.SelectAll:
                if (execute)
                {
                    SelectAllInLayer(s);
                    SyncControls();
                }
                return true;
            default:
                return CanvasView.EditCommand(command, execute);
        }
    }

    // ---- Title, status bar ----

    private void UpdateHeader()
    {
        FilePathText.Text = _filePath ?? Strings.Map_NoMapLoaded;
        StatusText.Text = _session != null && _session.IsDirty ? Strings.Map_Unsaved : "";
    }

    private void UpdateZoomText() => ZoomText.Text = Math.Round(CanvasView.Zoom * 100) + "%";

    private void UpdateCursorText(Point? cell)
    {
        CursorText.Text = cell is Point p ? Strings.Map_Cell + (int)Math.Floor(p.X) + ", " + (int)Math.Floor(p.Y) : "";
    }

    private void UpdateStatus()
    {
        MapEditSession? s = _session;
        if (s == null)
        {
            LayerText.Text = "";
            ElementCountText.Text = "";
            MissingText.Text = "";
            BrushText.Text = "";
            return;
        }

        CmapDocument doc = s.Document;
        int layer = s.CurrentLayer;
        LayerText.Text = layer >= 0 && layer < doc.Layers.Count ? Strings.Map_Layer + doc.Layers[layer].Name : "";
        ElementCountText.Text = Strings.Map_Elements + doc.Layers.Sum(l => l.Elements.Count);
        MissingText.Text = _catalog == null ? Strings.Map_ChipsNotLoaded : Strings.Map_MissingImages + _missingImages;
        string brush = s.BrushChip == null ? Strings.Map_None : s.BrushChip.Path;
        BrushText.Text = Strings.Map_Brush3 + brush + Strings.Map_Rotation + s.BrushRotation * 90 + (s.BrushFlip ? Strings.Map_Flipped : "");
    }

    // ---- Toolbar buttons ----

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session != null && sender is ToggleButton { Tag: string name } && Enum.TryParse(name, out MapTool tool))
            _session.Tool = tool;
        SyncControls();
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e) => Undo();

    private void RedoButton_Click(object sender, RoutedEventArgs e) => Redo();

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session != null) _session.Remove(_session.Selection.ToList());
    }

    private void RotateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session != null) _session.BrushRotation = _session.BrushRotation + 1;
    }

    private void FlipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session != null) _session.BrushFlip = FlipButton.IsChecked == true;
        SyncControls();
    }

    private void ViewToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_session != null)
        {
            bool on = (sender as ToggleButton)?.IsChecked == true;
            if (ReferenceEquals(sender, GridButton)) _session.ShowGrid = on;
            else if (ReferenceEquals(sender, LabelsButton)) _session.ShowLabels = on;
            else if (ReferenceEquals(sender, InvisibleButton)) _session.ShowInvisible = on;
            else if (ReferenceEquals(sender, CollisionButton)) _session.ShowCollision = on;
        }
        SyncControls();
    }

    private void FitButton_Click(object sender, RoutedEventArgs e) => CanvasView.FitToMap();

    private void MapScriptButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session != null) EditScript(_session);
    }

    private void CSharpEventsButton_Click(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        OpenMapEvents(null, null);
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);
}
