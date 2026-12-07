using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.Cui.CuiVisualEditor;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.DefinitionEditor;

/// <summary>
/// Icon field for items, plugins and skills: a text box (a Res image id, or a game icon index or frame name can be typed directly) followed by a few buttons.
/// Choose… picks from the project's Res images (search and list follow the CUI Image picker); Game icon… picks from the game's own vanilla icons (see GameIconCache);
/// Import PNG… imports a PNG into Res\Icons. The small preview left of the text box shows when Value matches a vanilla icon.
/// </summary>
public partial class AddonIconPicker : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(AddonIconPicker),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));

    /// <summary>The project's image catalog; the list is empty when null.</summary>
    public static readonly DependencyProperty CatalogProperty = DependencyProperty.Register(
        nameof(Catalog), typeof(CradleResourceCatalog), typeof(AddonIconPicker),
        new FrameworkPropertyMetadata(null, OnCatalogChanged));

    /// <summary>Path of the definition file being edited, used to find the project when importing a PNG; the import button is disabled when empty.</summary>
    public static readonly DependencyProperty DefinitionPathProperty = DependencyProperty.Register(
        nameof(DefinitionPath), typeof(string), typeof(AddonIconPicker),
        new FrameworkPropertyMetadata(string.Empty, OnDefinitionPathChanged));

    /// <summary>
    /// Vanilla icon kind: Item is an item icon index (written in decimal), Enhancer is a plugin enhancer icon frame name.
    /// Determined by the definition kind (Enhancer for plugins, Item otherwise); the grid and preview pick images by it.
    /// </summary>
    public static readonly DependencyProperty GameIconKindProperty = DependencyProperty.Register(
        nameof(GameIconKind), typeof(string), typeof(AddonIconPicker),
        new FrameworkPropertyMetadata(GameIconKindItem, OnGameIconKindChanged));

    private const string GameIconKindItem = "Item";
    private const string GameIconKindEnhancer = "Enhancer";

    private readonly ObservableCollection<CradleImageResource> _results = new ObservableCollection<CradleImageResource>();
    private CradleResourceCatalog? _catalog;

    // Vanilla icons: _gameDirectory and _gameRoot follow the definition file; both null means there is no game folder.
    // _gameSet is valid only when _gameRoot matches; _gameLoad is the extraction and load in progress (or just failed), and closing the Popup does not cancel it.
    private string? _gameDirectory;
    private string? _gameRoot;
    private GameIconSet? _gameSet;
    private Task<GameIconSet>? _gameLoad;
    private string? _gameLoadRoot;
    private List<GameIconTile> _allGameTiles = new List<GameIconTile>();
    private readonly ObservableCollection<GameIconTile> _gameResults = new ObservableCollection<GameIconTile>();

    // Popup and status line text; action names in hints (Main.cminfo, Game icon…) match the button text in the UI.
    private static readonly string NoGameFolderText = Strings.Addons_SetTheGameFolderInMain;
    private static readonly string NoGameIconsText = Strings.Addons_NoGameIconsOfThisKind;
    private static readonly string NoMatchText = Strings.Addons_NoIconMatchesTheSearch;
    private static readonly string ExtractingText = Strings.Addons_ExtractingIconsFromTheGame;
    private static readonly string LoadingText = Strings.Addons_LoadingTheGameSIcons;
    private static readonly string LoadFailedText = Strings.Addons_CouldnTReadTheGameS;
    private const int MaxUsersInToolTip = 6;

    public AddonIconPicker()
    {
        InitializeComponent();
        ResultList.ItemsSource = _results;
        GameList.ItemsSource = _gameResults;
        UpdateImportEnabled();
        // The catalog is a static per-project instance: subscribe only while shown, so closed editors are not kept referenced by it.
        Loaded += (_, _) => Subscribe(true);
        Unloaded += (_, _) => Subscribe(false);
    }

    /// <summary>Text written in the Icon field.</summary>
    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    internal CradleResourceCatalog? Catalog
    {
        get => (CradleResourceCatalog?)GetValue(CatalogProperty);
        set => SetValue(CatalogProperty, value);
    }

    public string DefinitionPath
    {
        get => (string)GetValue(DefinitionPathProperty);
        set => SetValue(DefinitionPathProperty, value);
    }

    /// <summary>Vanilla icon kind, see <see cref="GameIconKindProperty"/>.</summary>
    public string GameIconKind
    {
        get => (string)GetValue(GameIconKindProperty);
        set => SetValue(GameIconKindProperty, value);
    }

    private static void OnCatalogChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (AddonIconPicker)d;
        picker.Subscribe(false);
        picker._catalog = e.NewValue as CradleResourceCatalog;
        picker.Subscribe(picker.IsLoaded);
    }

    private static void OnDefinitionPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (AddonIconPicker)d;
        picker.UpdateImportEnabled();
        picker.ResolveGameDirectory();
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((AddonIconPicker)d).UpdatePreview();

    private static void OnGameIconKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((AddonIconPicker)d).UpdatePreview();

    private void UpdateImportEnabled() => ImportButton.IsEnabled = !string.IsNullOrEmpty(DefinitionPath);

    private void Subscribe(bool on)
    {
        if (_catalog == null)
        {
            return;
        }

        _catalog.Changed -= Catalog_Changed;
        if (on)
        {
            _catalog.Changed += Catalog_Changed;
        }
    }

    // The callback runs on a thread-pool thread; switch back to the UI thread and refilter with the new catalog if the Popup is open.
    private void Catalog_Changed(object? sender, EventArgs e)
    {
        // Notifications may arrive off the main thread; queue on the UI thread (an exception here would take down all of VS).
#pragma warning disable VSTHRD001, VSTHRD110 // only queues, does not wait; uses Dispatcher instead of JoinableTaskFactory so it also runs in offline regression (no VS)
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (DropDown.IsOpen)
            {
                ApplyFilter();
            }
        }));
#pragma warning restore VSTHRD001, VSTHRD110
    }

    private void ChooseButton_Click(object sender, RoutedEventArgs e) => DropDown.IsOpen = !DropDown.IsOpen;

    private void DropDown_Opened(object? sender, EventArgs e)
    {
        SearchBox.Text = string.Empty;
        ApplyFilter();
        SelectCurrentInList();
        // Focus() right after the Popup opens does not get focus; give it when the UI is idle so typing in the search box works right away.
        _ = ThreadHelper.JoinableTaskFactory.StartOnIdle(() => { SearchBox.Focus(); });
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        string[] terms = SplitTerms(SearchBox.Text);
        IReadOnlyList<CradleImageResource> all = _catalog?.Images ?? Array.Empty<CradleImageResource>();

        _results.Clear();
        foreach (CradleImageResource image in all)
        {
            if (Matches(image, terms))
            {
                _results.Add(image);
            }
        }

        if (_results.Count > 0)
        {
            EmptyHint.Visibility = Visibility.Collapsed;
            if (ResultList.SelectedIndex < 0)
            {
                ResultList.SelectedIndex = 0;
            }
            return;
        }

        EmptyHint.Visibility = Visibility.Visible;
        EmptyHint.Text = all.Count == 0
            ? Strings.Addons_NoResImagesYetUseImport
            : Strings.Addons_NoResImageMatchesTheSearch;
    }

    // Every word must appear in the display name or the field reference (case-insensitive); with no words everything matches.
    private static bool Matches(CradleImageResource image, string[] terms) => terms.All(term =>
        image.DisplayName.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0
        || image.Reference.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);

    private static string[] SplitTerms(string search) => search.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

    private void SelectCurrentInList()
    {
        CradleImageResource? current = _catalog == null ? null : AddonIcons.Find(_catalog, Value);
        int index = current == null ? -1 : _results.IndexOf(current);
        if (index >= 0)
        {
            ResultList.SelectedIndex = index;
            ResultList.ScrollIntoView(_results[index]);
        }
    }

    // Pick with PreviewMouseLeftButtonUp, not SelectionChanged: moving the highlight with Up/Down also fires the latter.
    private void ResultList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder(e.OriginalSource as DependencyObject) is CradleImageResource image)
        {
            Commit(image);
            e.Handled = true;
        }
    }

    private static object? ItemUnder(DependencyObject? source)
    {
        while (source != null && source is not ListBoxItem)
        {
            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }

        return (source as ListBoxItem)?.DataContext;
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                CommitSelected();
                e.Handled = true;
                break;
            case Key.Escape:
                DropDown.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void ResultList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DropDown.IsOpen = false;
            e.Handled = true;
        }
    }

    private void MoveSelection(int delta)
    {
        if (_results.Count == 0)
        {
            return;
        }

        int index = ResultList.SelectedIndex + delta;
        if (index < 0)
        {
            index = 0;
        }
        if (index >= _results.Count)
        {
            index = _results.Count - 1;
        }

        ResultList.SelectedIndex = index;
        ResultList.ScrollIntoView(_results[index]);
    }

    private void CommitSelected()
    {
        if (ResultList.SelectedItem is CradleImageResource image)
        {
            Commit(image);
        }
    }

    private void Commit(CradleImageResource image)
    {
        DropDown.IsOpen = false;
        Value = IdFor(image);
    }

    // Id written to Icon: the short name (Class.Field, the last two parts of the reference) when only this image matches in the project, otherwise the full name (different namespaces may have fields with the same name).
    private string IdFor(CradleImageResource image)
    {
        string reference = image.Reference;
        int last = reference.LastIndexOf('.');
        int secondLast = last > 0 ? reference.LastIndexOf('.', last - 1) : -1;
        string shortName = secondLast >= 0 ? reference.Substring(secondLast + 1) : reference;
        return _catalog != null && AddonIcons.Matches(_catalog, shortName).Count == 1 ? shortName : reference;
    }

    private void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string definitionPath = DefinitionPath;
        if (string.IsNullOrEmpty(definitionPath))
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Strings.Addons_PNGPicturePngPng };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        string picturePath = dialog.FileName;
        try
        {
            string target = AddonIcons.PictureFor(definitionPath);
            bool samePicture = string.Equals(
                Path.GetFullPath(target), Path.GetFullPath(picturePath), StringComparison.OrdinalIgnoreCase);
            if (File.Exists(target) && !samePicture)
            {
                MessageBoxResult answer = MessageBox.Show(Strings.Addons_ReplaceResIcons + Path.GetFileName(target) + Strings.Addons_Symbol2,
                    Strings.Addons_AddonDefinitionEditor, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            Value = AddonIcons.Import(definitionPath, picturePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Strings.Addons_CouldnTAddThePicture + ex.Message,
                Strings.Addons_AddonDefinitionEditor, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---------- Vanilla icons ----------

    // The definition file changed: the game folder and cache root follow. Finding the folder reads only a few small files, so doing it on the UI thread is fine.
    private void ResolveGameDirectory()
    {
        _gameDirectory = string.IsNullOrEmpty(DefinitionPath) ? null : GameIconCache.FindGameDirectory(DefinitionPath);
        _gameRoot = _gameDirectory == null ? null : GameIconCache.RootFor(_gameDirectory);
        // After switching projects, the previous game's icons can no longer be used.
        if (_gameSet != null && !string.Equals(_gameSet.Root, _gameRoot, StringComparison.OrdinalIgnoreCase))
        {
            _gameSet = null;
        }

        UpdatePreview();

        // If the cache is already extracted, load it once in the background so the preview can show; if not, do nothing: extraction starts only when the grid opens.
        if (_gameSet == null && _gameDirectory != null && _gameRoot != null && GameIconCache.IsReady(_gameDirectory))
        {
            string root = _gameRoot;
            _ = Task.Run(() => GameIconCache.Load(root)).ContinueWith(task => OnBackgroundFinished(task), TaskScheduler.Default);
        }
    }

    // Preview: shown only when Value matches a vanilla icon and the cache has been loaded, otherwise collapsed. The icon is scaled by an integer factor to fit 20 pixels, or 1× if it does not fit.
    private void UpdatePreview()
    {
        ImageSource? image = _gameSet == null ? null : FindGameIcon(_gameSet, GameIconKind, Value);
        if (image == null)
        {
            PreviewBorder.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            return;
        }

        // Images in the cache are all BitmapImage; the pixel size is the png size.
        var pixels = image as BitmapSource;
        if (pixels == null)
        {
            PreviewBorder.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            return;
        }

        int scale = Math.Max(pixels.PixelWidth, pixels.PixelHeight) * 2 <= PreviewBoxSize ? 2 : 1;
        PreviewImage.Source = pixels;
        PreviewImage.Width = pixels.PixelWidth * scale;
        PreviewImage.Height = pixels.PixelHeight * scale;
        PreviewBorder.Visibility = Visibility.Visible;
    }

    private const int PreviewBoxSize = 20;

    // Value notation: decimal index for Item, frame name for Enhancer. Wrong notation (not a number, not found) has no image.
    private static ImageSource? FindGameIcon(GameIconSet set, string kind, string? value)
    {
        string text = (value ?? string.Empty).Trim();
        if (kind == GameIconKindEnhancer)
        {
            return set.FindEnhancer(text)?.Image;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            ? set.FindItem(index)?.Image
            : null;
    }

    // Called when the grid opens. If already loaded, show it directly; otherwise find, extract or load, without starting another run if one is in progress.
    private void GamePopup_Opened(object? sender, EventArgs e)
    {
        // Rebuild the cells from the latest icons before clearing the search box: clearing fires TextChanged, which refilters these cells, so old cells from last time never show.
        RefreshGamePopup();
        GameSearchBox.Text = string.Empty;
        FocusWhenIdle(GameSearchBox);
    }

    private void GameIconButton_Click(object sender, RoutedEventArgs e) => GamePopup.IsOpen = !GamePopup.IsOpen;

    private void GameRetryButton_Click(object sender, RoutedEventArgs e) => RefreshGamePopup();

    // Decide what the popup shows for the current state: the grid if there are images; otherwise find the game folder, extract or load.
    private void RefreshGamePopup()
    {
        if (_gameSet != null)
        {
            _allGameTiles = BuildGameTiles(_gameSet, GameIconKind, Value);
            ApplyGameFilter();
            return;
        }

        if (_gameDirectory == null || _gameRoot == null)
        {
            ShowGameStatus(NoGameFolderText, progress: false, retry: false);
            return;
        }

        // The last extraction or load failed, or never started: start again. If one is in progress, keep waiting.
        if (_gameLoad == null || _gameLoadRoot != _gameRoot || _gameLoad.IsCompleted)
        {
            StartGameLoad(_gameDirectory);
        }
        else
        {
            ShowGameStatus(LoadingTextFor(_gameDirectory), progress: true, retry: false);
        }
    }

    // Extract when there is no cache, only load when there is. Closing the Popup does not cancel: the next open continues with it.
    private void StartGameLoad(string gameDirectory)
    {
        Task<GameIconSet> load = GameIconCache.EnsureAsync(gameDirectory, CancellationToken.None);
        _gameLoad = load;
        _gameLoadRoot = _gameRoot;
        ShowGameStatus(LoadingTextFor(gameDirectory), progress: true, retry: false);
        _ = load.ContinueWith(task => OnBackgroundFinished(task), TaskScheduler.Default);
    }

    private static string LoadingTextFor(string gameDirectory)
        => GameIconCache.IsReady(gameDirectory) ? LoadingText : ExtractingText;

    // On the thread pool: hand the result back to the UI thread. Dispatcher.BeginInvoke only queues and does not wait, so JoinableTaskFactory is not needed.
#pragma warning disable VSTHRD001, VSTHRD110 // only queues, does not wait; uses Dispatcher instead of JoinableTaskFactory so it also runs in offline regression (no VS)
    private void OnBackgroundFinished(Task<GameIconSet> task)
    {
        Dispatcher.BeginInvoke(new Action(() => ApplyLoaded(task)));
    }
#pragma warning restore VSTHRD001, VSTHRD110

    // UI thread: load or extraction finished. Any exception is caught and shown in the popup; it must not propagate to VS.
    private void ApplyLoaded(Task<GameIconSet> task)
    {
        try
        {
            if (task.IsFaulted || task.IsCanceled)
            {
                // A failed background load for the preview is ignored (the preview stays collapsed); a failure for the grid is reported to the user.
                if (ReferenceEquals(task, _gameLoad) && GamePopup.IsOpen)
                {
                    string message = task.IsFaulted ? task.Exception!.GetBaseException().Message : Strings.Addons_TheLoadWasCanceled;
                    ShowGameStatus(LoadFailedText + message, progress: false, retry: true);
                }

                return;
            }

#pragma warning disable VSTHRD002 // the task has completed by now (IsFaulted and IsCanceled were checked), so reading the result does not wait
            GameIconSet set = task.Result;
#pragma warning restore VSTHRD002
            // The project may have changed during loading, so these icons are not the current project's.
            if (!string.Equals(set.Root, _gameRoot, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _gameSet = set;
            UpdatePreview();
            if (GamePopup.IsOpen)
            {
                RefreshGamePopup();
            }
        }
        catch (Exception ex)
        {
            if (GamePopup.IsOpen)
            {
                ShowGameStatus(LoadFailedText + ex.Message, progress: false, retry: true);
            }
        }
    }

    // Status line: message, optional indeterminate progress bar, optional Retry. The grid is hidden while the status line shows.
    private void ShowGameStatus(string text, bool progress, bool retry)
    {
        GameStatusText.Text = text;
        GameProgress.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        GameRetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        GameStatusPanel.Visibility = Visibility.Visible;
        GameList.Visibility = Visibility.Collapsed;
    }

    // One cell per index; indices without an image (file is null) are not listed. The cell value goes into Value: decimal index for Item, frame name for Enhancer.
    private static List<GameIconTile> BuildGameTiles(GameIconSet set, string kind, string? value)
    {
        var tiles = new List<GameIconTile>();
        string current = (value ?? string.Empty).Trim();
        if (kind == GameIconKindEnhancer)
        {
            foreach (GameEnhancerIcon icon in set.Enhancers)
            {
                if (icon.Image == null)
                {
                    continue;
                }

                bool isCurrent = string.Equals(current, icon.Name, StringComparison.Ordinal);
                tiles.Add(new GameIconTile(icon.Name, icon.Image, icon.Width, icon.Height,
                    Strings.Addons_EnhancerIcon + icon.Name, icon.Name, isCurrent));
            }

            return tiles;
        }

        foreach (GameItemIcon icon in set.Items)
        {
            if (icon.Image == null)
            {
                continue;
            }

            string number = icon.Index.ToString(CultureInfo.InvariantCulture);
            bool isItemCurrent = int.TryParse(current, NumberStyles.None, CultureInfo.InvariantCulture, out int typed) && typed == icon.Index;
            // Search covers the index, users' keys and the names in each language.
            var search = new StringBuilder(number);
            foreach (GameIconUsage usage in icon.UsedBy)
            {
                search.Append('\n').Append(usage.Key);
                foreach (string name in usage.Names.Values)
                {
                    search.Append('\n').Append(name);
                }
            }

            tiles.Add(new GameIconTile(number, icon.Image, icon.Width, icon.Height, ItemToolTip(icon), search.ToString(), isItemCurrent));
        }

        return tiles;
    }

    // Tooltip: the index, then the items using it (at most MaxUsersInToolTip, with a count for the rest).
    private static string ItemToolTip(GameItemIcon icon)
    {
        string header = Strings.Addons_ItemIcon + icon.Index.ToString(CultureInfo.InvariantCulture);
        if (icon.UsedBy.Count == 0)
        {
            return header + Environment.NewLine + Strings.Addons_NotUsedByAnyItem;
        }

        string users = string.Join(", ", icon.UsedBy.Take(MaxUsersInToolTip)
            .Select(usage => GameIconSet.DisplayName(usage) + " (" + usage.Key + ")"));
        if (icon.UsedBy.Count > MaxUsersInToolTip)
        {
            users += Strings.Addons_And + (icon.UsedBy.Count - MaxUsersInToolTip).ToString(CultureInfo.InvariantCulture) + Strings.Addons_More;
        }

        return header + Environment.NewLine + Strings.Addons_UsedBy + users;
    }

    private void ApplyGameFilter()
    {
        string[] terms = SplitTerms(GameSearchBox.Text);
        _gameResults.Clear();
        foreach (GameIconTile tile in _allGameTiles)
        {
            if (terms.All(term => tile.SearchText.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                _gameResults.Add(tile);
            }
        }

        if (_gameResults.Count == 0)
        {
            ShowGameStatus(_allGameTiles.Count == 0 ? NoGameIconsText : NoMatchText, progress: false, retry: false);
            return;
        }

        GameStatusPanel.Visibility = Visibility.Collapsed;
        GameList.Visibility = Visibility.Visible;
        // Select the cell for the current value so keyboard navigation continues from it; select nothing if it is not in the results.
        int current = -1;
        for (int i = 0; i < _gameResults.Count; i++)
        {
            if (_gameResults[i].IsCurrent)
            {
                current = i;
                break;
            }
        }

        GameList.SelectedIndex = current;
        if (current >= 0)
        {
            GameList.ScrollIntoView(_gameResults[current]);
        }
    }

    private void GameSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_gameSet != null)
        {
            ApplyGameFilter();
        }
    }

    private void GameSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                if (_gameResults.Count > 0 && GameList.Visibility == Visibility.Visible)
                {
                    if (GameList.SelectedIndex < 0)
                    {
                        GameList.SelectedIndex = 0;
                    }

                    GameList.ScrollIntoView(_gameResults[GameList.SelectedIndex]);
                    GameList.Focus();
                    e.Handled = true;
                }

                break;
            case Key.Enter:
                CommitGameSelected();
                e.Handled = true;
                break;
            case Key.Escape:
                GamePopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void GameList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left:
                MoveGameSelection(-1);
                e.Handled = true;
                break;
            case Key.Right:
                MoveGameSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveGameSelection(-GameColumns());
                e.Handled = true;
                break;
            case Key.Down:
                MoveGameSelection(GameColumns());
                e.Handled = true;
                break;
            case Key.Enter:
                CommitGameSelected();
                e.Handled = true;
                break;
            case Key.Escape:
                GamePopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void MoveGameSelection(int delta)
    {
        if (_gameResults.Count == 0)
        {
            return;
        }

        int index = GameList.SelectedIndex < 0 ? 0 : GameList.SelectedIndex + delta;
        index = Math.Max(0, Math.Min(_gameResults.Count - 1, index));
        GameList.SelectedIndex = index;
        GameList.ScrollIntoView(_gameResults[index]);
    }

    // Cells per row: count the cells in the first row at the same height as the first cell. Counts as 1 when the container is unavailable.
    private int GameColumns()
    {
        double top = GameTileTop(0);
        int columns = 0;
        for (int i = 0; i < _gameResults.Count; i++)
        {
            double y = GameTileTop(i);
            if (double.IsNaN(y) || Math.Abs(y - top) > 0.5)
            {
                break;
            }

            columns++;
        }

        return Math.Max(1, columns);
    }

    private double GameTileTop(int index)
        => GameList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement item
            ? item.TranslatePoint(new Point(0, 0), GameList).Y
            : double.NaN;

    private void GameList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder(e.OriginalSource as DependencyObject) is GameIconTile tile)
        {
            ChooseGameIcon(tile);
            e.Handled = true;
        }
    }

    private void CommitGameSelected()
    {
        if (GameList.SelectedItem is GameIconTile tile)
        {
            ChooseGameIcon(tile);
        }
    }

    /// <summary>Selects a cell: writes its value to Value and closes the Popup. Mouse, keyboard and offline tests all go through here.</summary>
    internal void ChooseGameIcon(GameIconTile tile)
    {
        GamePopup.IsOpen = false;
        Value = tile.Value;
    }

    /// <summary>Offline test entry: uses these icons directly (no folder lookup, no extraction) and opens the grid.</summary>
    internal void ShowGameIcons(GameIconSet set)
    {
        _gameSet = set;
        _gameRoot = set.Root;
        UpdatePreview();
        GamePopup.IsOpen = true;
        RefreshGamePopup();
    }

    /// <summary>Offline test entry: the cells currently shown in the grid; empty when the popup is closed or the grid is not shown.</summary>
    internal IReadOnlyList<GameIconTile> VisibleGameIconTiles
        => GamePopup.IsOpen && GameList.Visibility == Visibility.Visible ? _gameResults.ToList() : new List<GameIconTile>();

    // Give focus once the popup is actually shown, queued for when the UI is idle, so focus is not lost after opening. Only queues, does not wait.
#pragma warning disable VSTHRD001, VSTHRD110 // same as above: queue with Dispatcher, not JoinableTaskFactory
    private void FocusWhenIdle(UIElement element)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => element.Focus()));
    }
#pragma warning restore VSTHRD001, VSTHRD110
}

/// <summary>One cell of the vanilla icon grid. Value is what goes into Icon when selected; DisplayWidth and DisplayHeight are the size after integer scaling.</summary>
internal sealed class GameIconTile
{
    // Cells are 36×36, leaving 32 inside the 2-pixel border; the icon is scaled 2× if that fits, otherwise 1×.
    private const int ImageBoxSize = 32;

    public GameIconTile(string value, ImageSource image, int width, int height, string toolTip, string searchText, bool isCurrent)
    {
        Value = value;
        Image = image;
        int scale = Math.Max(width, height) * 2 <= ImageBoxSize ? 2 : 1;
        DisplayWidth = width * scale;
        DisplayHeight = height * scale;
        ToolTipText = toolTip;
        SearchText = searchText;
        IsCurrent = isCurrent;
    }

    public string Value { get; }

    public ImageSource Image { get; }

    public double DisplayWidth { get; }

    public double DisplayHeight { get; }

    public string ToolTipText { get; }

    /// <summary>Text matched when searching (index, frame name, users' keys and names), separated by newlines.</summary>
    public string SearchText { get; }

    /// <summary>Value equals the current Icon value, so this cell gets the accent border.</summary>
    public bool IsCurrent { get; }
}
