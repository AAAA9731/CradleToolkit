using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using CradleToolkit.Map.Assets;
using CradleToolkit.Map.Editor.Elements;

namespace CradleToolkit.Map.Editor;

/// <summary>芯片面板：按目录或搜索浏览芯片，点选即设为笔刷并切到 Brush 工具。</summary>
public partial class MapPalettePanel : UserControl
{
    /// <summary>搜索结果上限；目录列表不设上限，靠行级虚拟化。</summary>
    private const int SearchLimit = 500;

    private const int RecentLimit = 12;

    /// <summary>缩略图格 56 px，格与格之间没有间距；5 格在 320 px 面板里（扣掉滚动条）刚好放下。</summary>
    private const double CellStride = 56;

    /// <summary>元素页分组的先后：前五组是常用的，其余归到最后一组，组内按原版 LP 数降序。</summary>
    private static readonly string[] CommonGroups = { "Spawn", "Doors", "Events", "Walk-decline", "Camera" };

    private const string OtherGroup = "Other, by vanilla usage";

    /// <summary>模组图片目录行的 Dir，和 image 串的前缀一致（res:）。</summary>
    private const string ModDirectory = CradleLoader.Map.Authoring.CmapImageSource.ModPrefix;

    private MapEditSession? _session;
    private MapChipImages? _images;
    private string? _filePath;
    private string? _directory;
    /// <summary>_directory 是自动选的（不是用户点的）。编辑器先给会话、后给素材目录，素材到了要重新按默认规则选。</summary>
    private bool _directoryIsDefault;
    private MapModImages? _modImages;
    private bool _suspendDirectorySelection;
    private int _perRow = 5;
    private readonly List<MapChipInfo> _recent = new List<MapChipInfo>();

    /// <summary>最近一次右键点中的缩略图；菜单项执行时用它。右键没点到缩略图时为 null。</summary>
    private PaletteCell? _menuCell;

    public MapPalettePanel()
    {
        InitializeComponent();
        // 会话可能在面板显示前就已设置，此时 ScrollIntoView 要等加载后才生效。
        Loaded += (s, e) => ScrollDirectoryIntoView();

        ChipsTab.Checked += (s, e) => ShowTab(elements: false);
        ElementsTab.Checked += (s, e) => ShowTab(elements: true);
        ChipsTab.IsChecked = true;
        RebuildElementList();
        UpdateElementStatus();
    }

    /// <summary>当前 .cmap 的路径：用来找所在项目里的模组原件。null 时只列原版。</summary>
    public string? FilePath
    {
        get => _filePath;
        set
        {
            if (string.Equals(_filePath, value, StringComparison.OrdinalIgnoreCase)) return;
            _filePath = value;
            RebuildElementList();
        }
    }

    public MapEditSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            if (_session != null) _session.Changed -= OnSessionChanged;
            _session = value;
            if (_session != null) _session.Changed += OnSessionChanged;
            _directory = null;
            _recent.Clear();
            Rebuild();
        }
    }

    /// <summary>缩略图来源；换成新的 <see cref="MapChipImages"/> 后要重新赋值（会重建网格）。</summary>
    public MapChipImages? Images
    {
        get => _images;
        set
        {
            _images = value;
            RebuildChips();
        }
    }

    /// <summary>项目的模组图片（Res 下的图）；null 时不列模组图片目录，也不显示导入按钮。设置后重建目录和网格。</summary>
    public MapModImages? ModImages
    {
        get => _modImages;
        set
        {
            _modImages = value;
            ImportImageButton.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
            Rebuild();
        }
    }

    private bool IsSearching => SearchBox.Text.Trim().Length > 0;

    private ContextMenu? CellMenu => Resources["CellMenu"] as ContextMenu;

    private void OnSessionChanged(object? sender, MapChangedEventArgs e)
    {
        if ((e.Kind & MapChangeKind.Catalog) != 0)
            Rebuild();
        else if ((e.Kind & MapChangeKind.Tool) != 0)
        {
            UpdateBrushStatus();
            UpdateElementStatus();
        }
    }

    private void Rebuild()
    {
        MapChipCatalog? catalog = _session?.Catalog;
        NoCatalogText.Visibility = catalog == null ? Visibility.Visible : Visibility.Collapsed;
        BuildDirectories(catalog);
        RebuildChips();
        UpdateRecent();
        UpdateBrushStatus();
        UpdateElementStatus();
    }

    private void BuildDirectories(MapChipCatalog? catalog)
    {
        var rows = new List<DirectoryRow>();
        // 模组图片放在最前面；catalog 为 null（没提取原版芯片）时也要有这一行。
        if (_modImages != null)
            rows.Add(new DirectoryRow(ModDirectory, _modImages.List().Count, "Mod images (Res folder)"));
        if (catalog != null)
        {
            foreach (string dir in catalog.Directories)
                rows.Add(new DirectoryRow(dir, catalog.InDirectory(dir).Count));
        }

        // 当前目录不在列表里、或者是自动选的时，默认选原版的第一个目录；只有模组图片时才选模组图片那一行。
        if (_directoryIsDefault || rows.All(r => r.Dir != _directory))
        {
            _directory = (rows.FirstOrDefault(r => r.Dir != ModDirectory) ?? rows.FirstOrDefault())?.Dir;
            _directoryIsDefault = true;
        }

        _suspendDirectorySelection = true;
        try
        {
            DirectoryList.ItemsSource = rows;
            DirectoryList.SelectedItem = rows.FirstOrDefault(r => r.Dir == _directory);
        }
        finally
        {
            _suspendDirectorySelection = false;
        }
        ScrollDirectoryIntoView();
    }

    /// <summary>把选中的目录滚到可见区；先强制一次布局，否则未布局时 ScrollIntoView 无效。</summary>
    private void ScrollDirectoryIntoView()
    {
        if (DirectoryList.SelectedItem == null) return;
        DirectoryList.UpdateLayout();
        DirectoryList.ScrollIntoView(DirectoryList.SelectedItem);
    }

    private void OnDirectorySelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suspendDirectorySelection) return;
        if (DirectoryList.SelectedItem is not DirectoryRow row) return;

        _directory = row.Dir;
        _directoryIsDefault = false;
        if (SearchBox.Text.Length > 0) SearchBox.Text = "";
        // 外面可能往 Res 里放了新图：选中模组图片目录时先清缓存，再重建网格。
        if (row.Dir == ModDirectory) ModImages?.Refresh();
        RebuildChips();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildChips();
    }

    /// <summary>
    /// 把选中的 PNG/JPG 复制进项目的 Res\MapImages，然后切到模组图片目录；最后一张导入的图设为笔刷。
    /// 失败的文件汇总成一条提示。
    /// </summary>
    private void OnImportImageClick(object sender, RoutedEventArgs e)
    {
        MapModImages? images = _modImages;
        if (images == null) return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Images (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg",
            Multiselect = true,
            Title = "Import images into the mod project",
        };
        if (dialog.ShowDialog() != true) return;

        string? lastImage = null;
        var errors = new List<string>();
        foreach (string file in dialog.FileNames)
        {
            try
            {
                lastImage = images.Import(file);
            }
            catch (InvalidOperationException ex)
            {
                errors.Add(ex.Message);
            }
            catch (IOException ex)
            {
                errors.Add(Path.GetFileName(file) + ": " + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                errors.Add(Path.GetFileName(file) + ": " + ex.Message);
            }
        }

        // 清掉搜索，切到模组图片目录，并重建目录行和网格。
        SearchBox.Text = "";
        _directory = ModDirectory;
        _directoryIsDefault = false;
        Rebuild();

        if (lastImage != null && images.Resolve(lastImage) is MapChipInfo chip) Pick(chip);

        if (errors.Count > 0)
            MessageBox.Show(string.Join(Environment.NewLine, errors), "Import image", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ShowTab(bool elements)
    {
        ChipsView.Visibility = elements ? Visibility.Collapsed : Visibility.Visible;
        ElementsView.Visibility = elements ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnElementSearchChanged(object sender, TextChangedEventArgs e)
    {
        ElementSearchHint.Visibility = ElementSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildElementList();
    }

    /// <summary>
    /// 按搜索过滤种类（名字、前缀、说明），再分组排序。模组原件排在最前（组名按字母序），然后是原版分组。
    /// 普通 LP 没有前缀，不列出。
    /// </summary>
    private void RebuildElementList()
    {
        ModElementScanResult scan = ModElementScanner.Scan(_filePath);
        ModNotice.Text = scan.Notice ?? "";
        ModNotice.Visibility = scan.Notice == null ? Visibility.Collapsed : Visibility.Visible;

        string query = ElementSearchBox.Text.Trim();
        IReadOnlyList<MapElementKind> keyed = MapElementCatalog.ForFile(_filePath).Where(k => k.IsKeyed).ToList();
        List<ElementRow> rows = keyed
            .Where(k => query.Length == 0 || MatchesQuery(k, query))
            .Select(k => new ElementRow(k, GroupOf(k)))
            .OrderBy(r => r.Kind.IsMod ? 0 : 1)
            .ThenBy(r => r.Kind.IsMod ? 0 : GroupRank(r.Group))
            .ThenBy(r => r.Group, StringComparer.Ordinal)
            .ThenByDescending(r => r.Kind.LpCount)
            .ThenBy(r => r.Kind.Name, StringComparer.Ordinal)
            .ToList();

        var view = new ListCollectionView(rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ElementRow.Group)));
        ElementList.ItemsSource = view;
        ElementCaption.Text = rows.Count + " of " + keyed.Count + " kinds. Counts are LP totals in vanilla maps.";
    }

    private static bool MatchesQuery(MapElementKind kind, string query)
        => kind.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
            || kind.PrefixText.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
            || kind.Description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>刷新会重读模组 DLL 和贴图，所以先清预览缓存；否则换了贴图后预览还是旧图。</summary>
    private void OnElementRefreshClick(object sender, RoutedEventArgs e)
    {
        ModElementPreview.ClearCache();
        RebuildElementList();
    }

    private static string GroupOf(MapElementKind kind) => kind.IsMod ? kind.Group : kind.Name switch
    {
        "(plain)start" => "Spawn",
        "ExitD" or "Exit[LTRB]" or "ExitW[LTRB]" => "Doors",
        "(plain)Ev" => "Events",
        "WalkDecline" => "Walk-decline",
        "Focus" or "Decline" => "Camera",
        _ => OtherGroup,
    };

    private static int GroupRank(string group)
    {
        int index = Array.IndexOf(CommonGroups, group);
        return index < 0 ? CommonGroups.Length : index;
    }

    /// <summary>点一行：设为标记点模板并切到 LabelPoint 工具。</summary>
    private void OnElementRowClick(object sender, RoutedEventArgs e)
    {
        if (_session == null || ((FrameworkElement)sender).DataContext is not ElementRow row) return;
        _session.LabelTemplate = row.Kind;
        _session.Tool = MapTool.LabelPoint;
    }

    private void UpdateElementStatus()
    {
        MapElementKind? template = _session?.LabelTemplate;
        if (_session == null)
            ElementStatus.Text = "No map loaded.";
        else if (template == null)
            ElementStatus.Text = "Label template: none. The label point tool (L) names new points Ev_new.";
        else
            ElementStatus.Text = "Label template: " + template.Name + " (" + template.PrefixText + "). The label point tool (L) places this kind. Click a row to change it.";
    }

    private void OnChipListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double usable = ChipList.ActualWidth - SystemParameters.VerticalScrollBarWidth;
        int perRow = Math.Max(1, (int)Math.Floor(usable / CellStride));
        if (perRow == _perRow) return;
        _perRow = perRow;
        RebuildChips();
    }

    private void RebuildChips()
    {
        MapChipCatalog? catalog = _session?.Catalog;
        IReadOnlyList<MapChipInfo> items = Array.Empty<MapChipInfo>();
        string caption;
        string query = SearchBox.Text.Trim();

        if (query.Length > 0)
        {
            // 模组图片排在原版结果前面，两者共用上限和总数。
            IEnumerable<MapChipInfo> candidates = (_modImages?.List() ?? Array.Empty<MapChipInfo>())
                .Concat(catalog?.Chips ?? Array.Empty<MapChipInfo>());
            var matches = new List<MapChipInfo>();
            int total = 0;
            foreach (MapChipInfo chip in candidates)
            {
                if (chip.Path.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                total++;
                if (matches.Count < SearchLimit) matches.Add(chip);
            }
            items = matches;
            caption = total > matches.Count
                ? "Showing first " + matches.Count + " of " + total + " matches; refine the search"
                : total + " matches for \"" + query + "\"";
        }
        else if (_directory == ModDirectory)
        {
            // Res 下的全部图，不依赖原版目录（没提取时也能列）。
            items = _modImages?.List() ?? Array.Empty<MapChipInfo>();
            caption = items.Count > 0
                ? items.Count + " images in the project's Res folder"
                : "No images yet. Click Import image... to add one.";
        }
        else if (catalog != null)
        {
            if (_directory != null) items = catalog.InDirectory(_directory);
            caption = items.Count + " chips in " + (string.IsNullOrEmpty(_directory) ? "(root)" : _directory);
        }
        else
        {
            caption = "";
        }

        var rows = new List<PaletteRow>();
        for (int i = 0; i < items.Count; i += _perRow)
        {
            var cells = new List<PaletteCell>();
            for (int j = i; j < Math.Min(i + _perRow, items.Count); j++)
                cells.Add(new PaletteCell(items[j], LoadThumb));
            rows.Add(new PaletteRow(cells));
        }

        ChipList.ItemsSource = rows;
        GridStatus.Text = caption;
    }

    private void UpdateRecent()
    {
        bool any = _recent.Count > 0;
        RecentLabel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        RecentList.Visibility = RecentLabel.Visibility;
        RecentList.ItemsSource = _recent.Select(c => new PaletteCell(c, LoadThumb)).ToList();
    }

    private void UpdateBrushStatus()
    {
        MapEditSession? session = _session;
        MapChipInfo? brush = session?.BrushChip;
        BrushStatus.Text = session == null || brush == null
            ? "Brush: none"
            : "Brush: " + brush.Path + "   (" + session.Tool + ")";
    }

    private void OnCellClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PaletteCell cell) Pick(cell.Chip);
    }

    /// <summary>右键时记下点中的缩略图，并按是否在搜索中设置「Show in directory」是否可用。</summary>
    private void OnCellRightButtonDown(object sender, MouseButtonEventArgs e)
        => PrepareCellMenu(FindAncestor<Button>(e.OriginalSource as DependencyObject));

    /// <summary>记下右键点中的缩略图（button 为 null 时菜单全部禁用），并设置各菜单项的可用状态。</summary>
    private void PrepareCellMenu(Button? button)
    {
        _menuCell = button?.DataContext as PaletteCell;

        ContextMenu? menu = CellMenu;
        if (menu == null) return;
        foreach (MenuItem item in menu.Items.OfType<MenuItem>())
        {
            bool needsSearch = (string?)item.Tag == "dir";
            item.IsEnabled = _menuCell != null && (!needsSearch || IsSearching);
        }
    }

    private void OnCellMenuUseBrush(object sender, RoutedEventArgs e)
    {
        if (_menuCell != null) Pick(_menuCell.Chip);
    }

    private void OnCellMenuCopyPath(object sender, RoutedEventArgs e)
    {
        if (_menuCell == null) return;
        try
        {
            Clipboard.SetText(_menuCell.Chip.Path);
        }
        catch (ExternalException)
        {
            // 剪贴板被其它程序占用，放弃。
        }
    }

    private void OnCellMenuShowInDirectory(object sender, RoutedEventArgs e)
    {
        if (_menuCell == null || !IsSearching) return;
        ShowInDirectory(_menuCell.Chip);
    }

    /// <summary>清空搜索，切到芯片所在目录，并滚动到它所在的那一行。</summary>
    private void ShowInDirectory(MapChipInfo chip)
    {
        _directory = chip.Directory;
        _directoryIsDefault = false;
        SearchBox.Text = "";

        _suspendDirectorySelection = true;
        try
        {
            DirectoryRow? row = DirectoryList.Items.OfType<DirectoryRow>().FirstOrDefault(r => r.Dir == chip.Directory);
            DirectoryList.SelectedItem = row;
            if (row != null) DirectoryList.ScrollIntoView(row);
        }
        finally
        {
            _suspendDirectorySelection = false;
        }

        RebuildChips();
        PaletteRow? target = ChipList.Items.OfType<PaletteRow>().FirstOrDefault(r => r.Cells.Any(c => c.Chip.Path == chip.Path));
        if (target != null) ChipList.ScrollIntoView(target);
    }

    private void Pick(MapChipInfo chip)
    {
        if (_session == null) return;

        _recent.RemoveAll(c => c.Path == chip.Path);
        _recent.Insert(0, chip);
        if (_recent.Count > RecentLimit) _recent.RemoveRange(RecentLimit, _recent.Count - RecentLimit);
        UpdateRecent();

        _session.BrushChip = chip;
        _session.Tool = MapTool.Brush;
    }

    private ImageSource? LoadThumb(MapChipInfo chip) => _images?.Get(chip);

    private static T? FindAncestor<T>(DependencyObject? start) where T : DependencyObject
    {
        DependencyObject? current = start;
        while (current != null && current is not T)
        {
            if (current is not Visual) return null;
            current = VisualTreeHelper.GetParent(current);
        }
        return current as T;
    }

    /// <summary>元素页的一行。Group 决定分组标题；Tip 是悬停提示。</summary>
    private sealed class ElementRow
    {
        private ImageSource? _thumb;
        private bool _thumbLoaded;

        public ElementRow(MapElementKind kind, string group)
        {
            Kind = kind;
            Group = group;
            Title = kind.Name;
            Prefix = kind.PrefixText;
            Usage = kind.LpCount.ToString(CultureInfo.InvariantCulture);
            Initial = kind.Name.Length == 0 ? "?" : kind.Name.Substring(0, 1).ToUpperInvariant();
            Tip = BuildTip(kind);
        }

        public MapElementKind Kind { get; }

        public string Group { get; }

        public string Title { get; }

        public string Prefix { get; }

        public string Usage { get; }

        public string Tip { get; }

        /// <summary>首字母，色块里显示。</summary>
        public string Initial { get; }

        /// <summary>预览图；第一次被绑定时才生成（原版行没有预览）。生成失败为 null。</summary>
        public ImageSource? Thumb
        {
            get
            {
                if (!_thumbLoaded)
                {
                    _thumb = Kind.IsMod ? ModElementPreview.Load(Kind) : null;
                    _thumbLoaded = true;
                }
                return _thumb;
            }
        }

        public Visibility IconVisibility => Kind.IsMod ? Visibility.Visible : Visibility.Collapsed;

        public Visibility ThumbVisibility => Kind.IsMod && Thumb != null ? Visibility.Visible : Visibility.Collapsed;

        public Visibility FallbackVisibility => Kind.IsMod && Thumb == null ? Visibility.Visible : Visibility.Collapsed;

        private static string BuildTip(MapElementKind kind)
        {
            var sb = new StringBuilder(kind.Description);
            if (kind.Requirements.Count > 0)
            {
                sb.Append("\n\nRequires:");
                foreach (string requirement in kind.Requirements) sb.Append("\n- ").Append(requirement);
            }
            if (kind.IsMod)
            {
                sb.Append("\n\nCustom element from the project (").Append(kind.Group).Append(")");
                return sb.ToString();
            }
            sb.Append("\n\nVanilla: ").Append(kind.LpCount.ToString(CultureInfo.InvariantCulture))
                .Append(" LP in ").Append(kind.MapCount.ToString(CultureInfo.InvariantCulture)).Append(" maps");
            return sb.ToString();
        }
    }

    private sealed class DirectoryRow
    {
        public DirectoryRow(string dir, int count, string? title = null)
        {
            Dir = dir;
            Label = (title ?? (dir.Length == 0 ? "(root)" : dir)) + "   " + count;
        }

        public string Dir { get; }

        public string Label { get; }
    }

    private sealed class PaletteRow
    {
        public PaletteRow(IReadOnlyList<PaletteCell> cells) => Cells = cells;

        public IReadOnlyList<PaletteCell> Cells { get; }
    }

    private sealed class PaletteCell
    {
        private readonly Func<MapChipInfo, ImageSource?> _load;
        private ImageSource? _thumb;
        private bool _loaded;

        public PaletteCell(MapChipInfo chip, Func<MapChipInfo, ImageSource?> load)
        {
            Chip = chip;
            _load = load;
            Tip = chip.Path + "\n" + chip.Width + " x " + chip.Height + " px";
        }

        public MapChipInfo Chip { get; }

        public string Tip { get; }

        /// <summary>第一次被绑定时才解码（由 MapChipImages 缓存），虚拟化滚出去的行不会读图。</summary>
        public ImageSource? Thumb
        {
            get
            {
                if (!_loaded)
                {
                    _thumb = _load(Chip);
                    _loaded = true;
                }
                return _thumb;
            }
        }
    }
}
