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

namespace CradleToolkit.Map.Editor;

/// <summary>地图编辑器控件：菜单栏、分组工具条、画布右键菜单、素材横幅、三栏面板和状态栏。</summary>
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

    /// <summary>菜单项需要的会话状态；不满足时置灰。</summary>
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

    // 菜单栏和右键菜单里的每一项都登记在这里，SyncControls 统一刷新。
    private readonly List<CommandEntry> _commands = new List<CommandEntry>();

    private MapEditSession? _session;
    private MapChipCatalog? _catalog;
    private MapChipImages? _images;
    private string? _filePath;
    private string? _gameDirectory;

    // 上次素材目录加载失败（catalog.json 损坏等）。Extract 据此先丢掉坏的 catalog.json，否则 EnsureAsync 会把它又原样返回。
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

        // 笔画在鼠标松开时结束，松开后延迟刷新，让撤销和重做按钮的状态跟上。
        PreviewMouseUp += (_, _) => _ = ThreadHelper.JoinableTaskFactory.StartOnIdle(() => SyncControls());

        CanvasView.ViewChanged += (_, _) => UpdateZoomText();
        CanvasView.CursorMoved += (_, e) => OnCursorMoved(e.Cell);
        UpdateZoomText();
        UpdateHeader();
        UpdateStatus();
        SyncControls();
    }

    /// <summary>当前会话；没有载入时为 null。</summary>
    public MapEditSession? Session => _session;

    /// <summary>会话是否和保存时的状态不同；没有载入时为 false。</summary>
    public bool IsDirty => _session?.IsDirty ?? false;

    public bool CanUndo => _session?.CanUndo ?? false;

    public bool CanRedo => _session?.CanRedo ?? false;

    /// <summary>会话的脏标记变化时发出。</summary>
    public event EventHandler? DirtyChanged;

    /// <summary>"保存"命令发出；窗格应改为走 VS 的保存（和 Ctrl+S 一样）。</summary>
    public event EventHandler? SaveRequested;

    public void Undo() => _session?.Undo();

    public void Redo() => _session?.Redo();

    /// <summary>载入 .cmap 并找素材：先查游戏目录和素材缓存，不齐时在横幅里提示。</summary>
    public void LoadFile(string path) => LoadFile(path, null);

    /// <summary>
    /// 载入 .cmap。catalogRootOverride 不为 null 时直接用这个素材根目录，不查游戏目录（测试用）。
    /// 解析失败时抛出异常，之前的会话保持不变。
    /// </summary>
    internal void LoadFile(string path, string? catalogRootOverride)
    {
        // 先解析：失败照旧抛出，之前的会话不变。探测放在换会话之前，探测出问题时新会话还没装上，不会出现"装上了又按失败处理"。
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
    /// 找游戏目录和素材缓存，只读，不碰控件。配置的目录不可用（被移走或删掉，或不是 AliceInCradle 安装）时
    /// GameDirectory 为 null，UnusableDirectory 记下配置的路径，横幅里要写明；找不到任何配置时两者都为 null。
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
            // 配置的目录不能用就按没有游戏处理：地图照常能看、能编辑、能保存，只是没有素材。
            return (null, null, false, directory);
        }
    }

    private static string NotAGameMessage(string directory)
        => "Game folder \"" + directory + "\" is not an AliceInCradle install (it may have been moved or deleted). Set it in Main.cminfo.";

    /// <summary>把会话写到 path。失败（例如地图不合法）时抛出异常，会话不变。</summary>
    public void SaveFile(string path)
    {
        if (_session == null) throw new InvalidOperationException("No map is loaded.");
        _session.Save(path);
        UpdateFilePath(path);
    }

    /// <summary>
    /// 改名或另存为之后调：只更新路径相关的显示和模组图片，不重新读文件，会话和撤销历史都不动。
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
            ShowBanner(BannerState.Error, "Map chips could not be loaded: " + ex.Message);
        }
    }

    /// <summary>素材就绪或丢失时调用：先更新画布和面板的图像源，再把目录交给会话。</summary>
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
            // 上次加载失败说明 catalog.json 可能坏了，先删掉，EnsureAsync 才会真的重新提取。
            if (_catalogLoadFailed) MapAssetCache.DiscardCatalog(gameDirectory);
            string root = await MapAssetCache.EnsureAsync(gameDirectory, progress, cts.Token);
            if (version == _loadVersion) LoadCatalogFrom(root);
        }
        catch (OperationCanceledException)
        {
            if (version == _loadVersion)
                ShowBanner(BannerState.NeedsExtract, "Extraction cancelled. Original map chips are not extracted yet.");
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
                ShowBanner(BannerState.Error, "Extraction failed: " + ex.Message);
        }
        finally
        {
            _extractCts = null;
            cts.Dispose();
        }
    }

    /// <summary>message 不为 null 时替换默认文字。</summary>
    private void ShowBanner(BannerState state, string? message = null)
    {
        Banner.Visibility = state == BannerState.None ? Visibility.Collapsed : Visibility.Visible;
        BannerText.Text = message ?? state switch
        {
            BannerState.NoGame => "Game folder not found. Set it in Main.cminfo.",
            BannerState.NeedsExtract => "Original map chips are not extracted yet.",
            BannerState.Extracting => "Extracting original map chips.",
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
    /// 模组图片（<c>res:</c>）按 .cmap 所在项目的 Res 目录解析，表挂在素材目录和面板上；文件不在模组项目里时为 null。
    /// fresh 为 true（载入文件）时总是新建，丢掉旧的列表和尺寸缓存；否则只在所在项目变了时新建。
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

    // ---- 从原版地图开始 ----

    private void NewFromVanilla(MapEditSession session)
    {
        if (_gameDirectory == null)
        {
            ShowBanner(BannerState.Error, "Game folder not found. Set it in Main.cminfo to open vanilla maps.");
            return;
        }

        IReadOnlyList<VanillaMaps.Entry> maps;
        try
        {
            maps = VanillaMaps.List(_gameDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 载入之后游戏目录可能被移走了，别让异常一直抛到 VS。
            ShowBanner(BannerState.Error, "The game folder could not be read: " + ex.Message);
            return;
        }
        if (maps.Count == 0)
        {
            ShowBanner(BannerState.Error, "No vanilla maps were found in the game folder.");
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
                ShowBanner(BannerState.Error, "Converted with warnings: " + string.Join("; ", warnings));
        }
        catch (Exception ex) when (ex is System.IO.IOException || ex is System.IO.InvalidDataException || ex is FormatException || ex is ArgumentException || ex is KeyNotFoundException)
        {
            ShowBanner(BannerState.Error, "The vanilla map could not be opened: " + ex.Message);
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
    /// 打开地图的 C# 事件文件 X.cmap.cs（没有就建好骨架）。kind 不为 null 时先保证有这个事件方法（已有就跳过去），再跳到它那一行。
    /// </summary>
    private void OpenMapEvents(MapEventKind? kind, string? labelKey)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_filePath == null) return;
        try
        {
            // 已有事件是不是绑在同一个标记点上，按编辑器里当前的地图（含没存的改动）判断。
            CmapDocument? document = _session?.Document;
            Func<string, string?>? canonical = document == null ? null : label => MapCodeBehind.CanonicalLabel(document, label);
            (string path, int line) = MapCodeBehind.Ensure(_filePath, kind, labelKey, canonical);
            MapCodeBehind.Open(path, line);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't open the C# events file: " + ex.Message, "Map Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---- 菜单与右键菜单 ----

    private void BuildMenus()
    {
        var file = NewMenu("_File");
        file.Items.Add(Command("_Save", "Ctrl+S", Need.Session, _ => SaveRequested?.Invoke(this, EventArgs.Empty)));
        file.Items.Add(new Separator());
        file.Items.Add(Command("New from _vanilla map...", "", Need.Session, NewFromVanilla));
        file.Items.Add(Command("Map _script...", "", Need.Session, EditScript));
        file.Items.Add(Command("C# _events...", "", Need.Session, _ =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OpenMapEvents(null, null);
        }));
        MainMenu.Items.Add(file);

        var edit = NewMenu("_Edit");
        edit.Items.Add(Command("_Undo", "Ctrl+Z", Need.Undo, s => s.Undo()));
        edit.Items.Add(Command("_Redo", "Ctrl+Y", Need.Redo, s => s.Redo()));
        edit.Items.Add(new Separator());
        edit.Items.Add(Command("Cu_t", "Ctrl+X", Need.Selection, _ => CanvasView.EditCommand(CradleEditCommand.Cut, true)));
        edit.Items.Add(Command("_Copy", "Ctrl+C", Need.Selection, _ => CanvasView.EditCommand(CradleEditCommand.Copy, true)));
        edit.Items.Add(Command("_Delete", "Del", Need.Selection, s => s.Remove(s.Selection.ToList())));
        edit.Items.Add(Command("_Paste", "Ctrl+V", Need.Session, Paste));
        edit.Items.Add(Command("Select all in layer", "Ctrl+A", Need.Session, SelectAllInLayer));
        edit.Items.Add(Command("Clear selection", "Esc", Need.Selection, s => s.ClearSelection()));
        edit.Items.Add(new Separator());
        edit.Items.Add(Command("Rotate brush", "R", Need.Session, s => s.BrushRotation = s.BrushRotation + 1));
        edit.Items.Add(Command("Flip brush", "F", Need.Session, s => s.BrushFlip = !s.BrushFlip, s => s.BrushFlip));
        MainMenu.Items.Add(edit);

        var tools = NewMenu("_Tools");
        AddToolItems(tools.Items);
        MainMenu.Items.Add(tools);

        var view = NewMenu("_View");
        view.Items.Add(Command("Show _grid", "Ctrl+Shift+G", Need.Session, s => s.ShowGrid = !s.ShowGrid, s => s.ShowGrid));
        view.Items.Add(Command("Show _label points", "Ctrl+Shift+L", Need.Session, s => s.ShowLabels = !s.ShowLabels, s => s.ShowLabels));
        view.Items.Add(Command("Show _invisible chips", "Ctrl+Shift+I", Need.Session, s => s.ShowInvisible = !s.ShowInvisible, s => s.ShowInvisible));
        view.Items.Add(Command("Show _collision", "Ctrl+Shift+C", Need.Session, s => s.ShowCollision = !s.ShowCollision, s => s.ShowCollision));
        view.Items.Add(new Separator());
        view.Items.Add(Command("_Fit to window", "Ctrl+0", Need.Session, _ => CanvasView.FitToMap()));
        MainMenu.Items.Add(view);
    }

    private void AddToolItems(ItemCollection items)
    {
        items.Add(ToolCommand("_Select", MapTool.Select, "V"));
        items.Add(ToolCommand("_Brush", MapTool.Brush, "B"));
        items.Add(ToolCommand("_Rectangle fill", MapTool.Rect, "U"));
        items.Add(ToolCommand("_Erase", MapTool.Erase, "E"));
        items.Add(ToolCommand("_Picker", MapTool.Picker, "I"));
        items.Add(ToolCommand("_Label point", MapTool.LabelPoint, "L"));
    }

    private MenuItem NewMenu(string header)
    {
        var item = new MenuItem { Header = header };
        item.SubmenuOpened += (_, _) => SyncControls();
        return item;
    }

    /// <summary>创建一个菜单项并登记；isChecked 不为 null 时是可勾选项，勾选状态由它决定。</summary>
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

    /// <summary>粘贴到光标所在的格（还没有光标记录时在 (0, 0)）。剪贴板由画布的 Ctrl+C 填入；当前层锁定时什么都不做。</summary>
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

    /// <summary>刷新菜单项、工具条按钮和开关的状态（可用性和勾选）。</summary>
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

    // ---- 快捷键 ----

    /// <summary>
    /// 控件级快捷键（隧道阶段，画布之前处理）：Ctrl+Shift+G/L/I/C 切换显示，Ctrl+0 适应窗口，Ctrl+A 选中当前层。
    /// V/B/U/E/I/L、R、F、Del、Esc 由画布处理；Ctrl+Z/Y/S 由 VS 处理。输入框有焦点时不处理。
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
    /// VS 的编辑命令：删除、复制、剪切交给画布；粘贴和全选在这里做，粘贴和 Ctrl+V 用同一段代码（光标位置取控件记录的那格）。
    /// <paramref name="execute"/> 为 false 时只报告现在能不能做。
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

    // ---- 标题、状态栏 ----

    private void UpdateHeader()
    {
        FilePathText.Text = _filePath ?? "No map loaded";
        StatusText.Text = _session != null && _session.IsDirty ? "● Unsaved" : "";
    }

    private void UpdateZoomText() => ZoomText.Text = Math.Round(CanvasView.Zoom * 100) + "%";

    private void UpdateCursorText(Point? cell)
    {
        CursorText.Text = cell is Point p ? "Cell " + (int)Math.Floor(p.X) + ", " + (int)Math.Floor(p.Y) : "";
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
        LayerText.Text = layer >= 0 && layer < doc.Layers.Count ? "Layer: " + doc.Layers[layer].Name : "";
        ElementCountText.Text = "Elements: " + doc.Layers.Sum(l => l.Elements.Count);
        MissingText.Text = _catalog == null ? "Chips not loaded" : "Missing images: " + _missingImages;
        string brush = s.BrushChip == null ? "none" : s.BrushChip.Path;
        BrushText.Text = "Brush: " + brush + ", rotation " + s.BrushRotation * 90 + (s.BrushFlip ? ", flipped" : "");
    }

    // ---- 工具条按钮 ----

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
