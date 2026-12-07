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
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor;

/// <summary>Chip panel: browse chips by folder or search; clicking one sets it as the brush and switches to the Brush tool.</summary>
public partial class MapPalettePanel : UserControl
{
    /// <summary>Limit on search results; the folder list has no limit and relies on row virtualization.</summary>
    private const int SearchLimit = 500;

    private const int RecentLimit = 12;

    /// <summary>Thumbnail cells are 56 px with no gap between cells; 5 cells fit exactly in a 320 px panel (minus the scroll bar).</summary>
    private const double CellStride = 56;

    /// <summary>Order of groups on the Elements page: the first five are common ones, the rest go into the last group, sorted within groups by vanilla LP count descending.</summary>
    private static readonly string[] CommonGroups = { "Spawn", "Doors", "Events", "Walk-decline", "Camera" };

    private const string OtherGroup = "Other, by vanilla usage";

    /// <summary>Dir of the mod images folder row, same as the prefix of the image string (res:).</summary>
    private const string ModDirectory = CradleLoader.Map.Authoring.CmapImageSource.ModPrefix;

    private MapEditSession? _session;
    private MapChipImages? _images;
    private string? _filePath;
    private string? _directory;
    /// <summary>_directory was chosen automatically (not clicked by the user). The editor sets the session before the asset catalog, so when assets arrive the default rule picks again.</summary>
    private bool _directoryIsDefault;
    private MapModImages? _modImages;
    private bool _suspendDirectorySelection;
    private int _perRow = 5;
    private readonly List<MapChipInfo> _recent = new List<MapChipInfo>();

    /// <summary>The thumbnail last right-clicked; used when a menu item runs. null when the right-click missed thumbnails.</summary>
    private PaletteCell? _menuCell;

    public MapPalettePanel()
    {
        InitializeComponent();
        // The session may be set before the panel is shown; ScrollIntoView then only takes effect after loading.
        Loaded += (s, e) => ScrollDirectoryIntoView();

        ChipsTab.Checked += (s, e) => ShowTab(elements: false);
        ElementsTab.Checked += (s, e) => ShowTab(elements: true);
        ChipsTab.IsChecked = true;
        RebuildElementList();
        UpdateElementStatus();
    }

    /// <summary>Path of the current .cmap: used to find mod elements in its project. When null, only vanilla is listed.</summary>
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

    /// <summary>Thumbnail source; reassign after switching to a new <see cref="MapChipImages"/> (rebuilds the grid).</summary>
    public MapChipImages? Images
    {
        get => _images;
        set
        {
            _images = value;
            RebuildChips();
        }
    }

    /// <summary>The project's mod images (images under Res); when null, no mod images folder is listed and the import button is hidden. Setting it rebuilds the folders and grid.</summary>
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
        // Mod images come first; the row is needed even when catalog is null (vanilla chips not extracted).
        if (_modImages != null)
            rows.Add(new DirectoryRow(ModDirectory, _modImages.List().Count, Strings.Map_ModImagesResFolder));
        if (catalog != null)
        {
            foreach (string dir in catalog.Directories)
                rows.Add(new DirectoryRow(dir, catalog.InDirectory(dir).Count));
        }

        // When the current folder isn't in the list or was chosen automatically, pick the first vanilla folder by default; pick the mod images row only when it is the only one.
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

    /// <summary>Scrolls the selected folder into view; forces a layout first, otherwise ScrollIntoView does nothing before layout.</summary>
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
        // New images may have been put into Res from outside: clear the cache first when the mod images folder is selected, then rebuild the grid.
        if (row.Dir == ModDirectory) ModImages?.Refresh();
        RebuildChips();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildChips();
    }

    /// <summary>
    /// Copies the selected PNG/JPG files into the project's Res\MapImages, then switches to the mod images folder; the last imported image becomes the brush.
    /// Failed files are summed up in one message.
    /// </summary>
    private void OnImportImageClick(object sender, RoutedEventArgs e)
    {
        MapModImages? images = _modImages;
        if (images == null) return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Strings.Map_ImagesPngJpgJpegPngJpg,
            Multiselect = true,
            Title = Strings.Map_ImportImagesIntoTheModProject,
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

        // Clear the search, switch to the mod images folder, and rebuild the folder rows and grid.
        SearchBox.Text = "";
        _directory = ModDirectory;
        _directoryIsDefault = false;
        Rebuild();

        if (lastImage != null && images.Resolve(lastImage) is MapChipInfo chip) Pick(chip);

        if (errors.Count > 0)
            MessageBox.Show(string.Join(Environment.NewLine, errors), Strings.Map_ImportImage2, MessageBoxButton.OK, MessageBoxImage.Warning);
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
    /// Filters kinds by search (name, prefix, description), then groups and sorts. Mod elements come first (groups alphabetical), then the vanilla groups.
    /// Plain LP has no prefix and isn't listed.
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
        ElementCaption.Text = rows.Count + Strings.Map_Of + keyed.Count + Strings.Map_KindsCountsAreLPTotalsIn;
    }

    private static bool MatchesQuery(MapElementKind kind, string query)
        => kind.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
            || kind.PrefixText.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
            || kind.Description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Refresh rereads the mod DLL and textures, so the preview cache is cleared first; otherwise the preview stays old after textures change.</summary>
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

    /// <summary>Clicking a row: sets it as the marker template and switches to the LabelPoint tool.</summary>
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
            ElementStatus.Text = Strings.Map_NoMapLoaded2;
        else if (template == null)
            ElementStatus.Text = Strings.Map_LabelTemplateNoneTheLabelPoint;
        else
            ElementStatus.Text = Strings.Map_LabelTemplate + template.Name + Strings.Map_Symbol9 + template.PrefixText + Strings.Map_TheLabelPointToolLPlaces;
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
            // Mod images come before vanilla results; both share the limit and total.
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
                ? string.Format(Strings.Map_ShowingFirstOfMatches, matches.Count, total)
                : string.Format(Strings.Map_MatchesForQuery, total, query);
        }
        else if (_directory == ModDirectory)
        {
            // All images under Res, independent of the vanilla catalog (listed even when not extracted).
            items = _modImages?.List() ?? Array.Empty<MapChipInfo>();
            caption = items.Count > 0
                ? items.Count + Strings.Map_ImagesInTheProjectSRes
                : Strings.Map_NoImagesYetClickImportImage;
        }
        else if (catalog != null)
        {
            if (_directory != null) items = catalog.InDirectory(_directory);
            caption = items.Count + Strings.Map_ChipsIn + (string.IsNullOrEmpty(_directory) ? Strings.Map_Root : _directory);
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
            ? Strings.Map_BrushNone
            : Strings.Map_Brush3 + brush.Path + "   (" + session.Tool + ")";
    }

    private void OnCellClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PaletteCell cell) Pick(cell.Chip);
    }

    /// <summary>Records the right-clicked thumbnail on right-click and enables "Show in directory" depending on whether a search is active.</summary>
    private void OnCellRightButtonDown(object sender, MouseButtonEventArgs e)
        => PrepareCellMenu(FindAncestor<Button>(e.OriginalSource as DependencyObject));

    /// <summary>Records the right-clicked thumbnail (all menu items disabled when button is null) and sets each menu item's availability.</summary>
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
            // The clipboard is held by another program; give up.
        }
    }

    private void OnCellMenuShowInDirectory(object sender, RoutedEventArgs e)
    {
        if (_menuCell == null || !IsSearching) return;
        ShowInDirectory(_menuCell.Chip);
    }

    /// <summary>Clears the search, switches to the chip's folder, and scrolls to its row.</summary>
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

    /// <summary>One row of the Elements page. Group decides the group heading; Tip is the hover tooltip.</summary>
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

        /// <summary>Initial letter, shown in the color block.</summary>
        public string Initial { get; }

        /// <summary>Preview image; generated only on first binding (vanilla rows have no preview). null when generation fails.</summary>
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
                sb.Append(Strings.Map_Requires);
                foreach (string requirement in kind.Requirements) sb.Append("\n- ").Append(requirement);
            }
            if (kind.IsMod)
            {
                sb.Append(Strings.Map_CustomElementFromTheProject).Append(kind.Group).Append(Strings.Map_Symbol10);
                return sb.ToString();
            }
            sb.Append(Strings.Map_Vanilla).Append(kind.LpCount.ToString(CultureInfo.InvariantCulture))
                .Append(Strings.Map_LPIn).Append(kind.MapCount.ToString(CultureInfo.InvariantCulture)).Append(Strings.Map_Maps);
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

        /// <summary>Decoded only on first binding (cached by MapChipImages), so rows virtualized out of view don't read images.</summary>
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
