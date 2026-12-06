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

namespace CradleToolkit.Addons.DefinitionEditor;

/// <summary>
/// 物品、插件、技能的图标字段：一个文本框（可以直接写 Res 图片的 id，或游戏图标的编号或帧名），后面几个按钮。
/// Choose… 从项目的 Res 图片里选（搜索和列表照 CUI 的 Image 选择器）；Game icon… 从游戏自带的原版图标里选（见 GameIconCache）；
/// Import PNG… 把一张 PNG 导入 Res\Icons。文本框左边的小预览在 Value 对得上一个原版图标时显示。
/// </summary>
public partial class AddonIconPicker : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(AddonIconPicker),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));

    /// <summary>项目的图片清单；为 null 时列表是空的。</summary>
    public static readonly DependencyProperty CatalogProperty = DependencyProperty.Register(
        nameof(Catalog), typeof(CradleResourceCatalog), typeof(AddonIconPicker),
        new FrameworkPropertyMetadata(null, OnCatalogChanged));

    /// <summary>正在编辑的定义文件路径，导入 PNG 时按它找项目；为空时导入按钮不可用。</summary>
    public static readonly DependencyProperty DefinitionPathProperty = DependencyProperty.Register(
        nameof(DefinitionPath), typeof(string), typeof(AddonIconPicker),
        new FrameworkPropertyMetadata(string.Empty, OnDefinitionPathChanged));

    /// <summary>
    /// 原版图标的种类：Item 是物品的图标编号（写成十进制），Enhancer 是插件 enhancer 图标的帧名。
    /// 由定义的种类决定（插件是 Enhancer，其它是 Item），网格和预览都按它取图。
    /// </summary>
    public static readonly DependencyProperty GameIconKindProperty = DependencyProperty.Register(
        nameof(GameIconKind), typeof(string), typeof(AddonIconPicker),
        new FrameworkPropertyMetadata(GameIconKindItem, OnGameIconKindChanged));

    private const string GameIconKindItem = "Item";
    private const string GameIconKindEnhancer = "Enhancer";

    private readonly ObservableCollection<CradleImageResource> _results = new ObservableCollection<CradleImageResource>();
    private CradleResourceCatalog? _catalog;

    // 原版图标：_gameDirectory 和 _gameRoot 跟着定义文件走，都为 null 表示没有游戏目录。
    // _gameSet 只在 _gameRoot 对得上时有效；_gameLoad 是正在进行（或刚失败）的提取和加载，关 Popup 不取消它。
    private string? _gameDirectory;
    private string? _gameRoot;
    private GameIconSet? _gameSet;
    private Task<GameIconSet>? _gameLoad;
    private string? _gameLoadRoot;
    private List<GameIconTile> _allGameTiles = new List<GameIconTile>();
    private readonly ObservableCollection<GameIconTile> _gameResults = new ObservableCollection<GameIconTile>();

    // 弹出框和状态行的文字；提示里的动作名（Main.cminfo、Game icon…）和界面上的按钮文字一致。
    private const string NoGameFolderText = "Set the game folder in Main.cminfo to browse the game's icons.";
    private const string NoGameIconsText = "No game icons of this kind were found.";
    private const string NoMatchText = "No icon matches the search.";
    private const string ExtractingText = "Extracting icons from the game…";
    private const string LoadingText = "Loading the game's icons…";
    private const string LoadFailedText = "Couldn't read the game's icons: ";
    private const int MaxUsersInToolTip = 6;

    public AddonIconPicker()
    {
        InitializeComponent();
        ResultList.ItemsSource = _results;
        GameList.ItemsSource = _gameResults;
        UpdateImportEnabled();
        // 目录是按项目缓存的静态实例：只在显示着的时候订阅，关掉的编辑器不会被它一直引用着。
        Loaded += (_, _) => Subscribe(true);
        Unloaded += (_, _) => Subscribe(false);
    }

    /// <summary>写在 Icon 字段里的文字。</summary>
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

    /// <summary>原版图标的种类，见 <see cref="GameIconKindProperty"/>。</summary>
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

    // 回调在线程池线程上，切回界面线程；Popup 开着就按新的清单重筛。
    private void Catalog_Changed(object? sender, EventArgs e)
    {
        // 通知不一定在主线程上来，回到界面线程再排队（这里出异常会带崩整个 VS）。
#pragma warning disable VSTHRD001, VSTHRD110 // 只排队、不等结果；用 Dispatcher 不用 JoinableTaskFactory，离线回归（没有 VS）里也能跑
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
        // Popup 刚打开时直接 Focus() 拿不到焦点，排到界面空闲时再给，打开就能在搜索框里打字。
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
            ? "No Res images yet. Use Import PNG… to add one, or list pictures in a .cres file."
            : "No Res image matches the search.";
    }

    // 每个词都要在显示名或字段引用里出现（忽略大小写）；没有词时全部都算。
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

    // 点选用 PreviewMouseLeftButtonUp，不用 SelectionChanged：上下键移动高亮也会触发后者。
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

    // 写进 Icon 的 id：类名.字段名（引用的最后两段）在项目里只对上这一张时写短名，否则写全名（不同命名空间可能有同名字段）。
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

        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "PNG picture (*.png)|*.png" };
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
                MessageBoxResult answer = MessageBox.Show("Replace Res\\Icons\\" + Path.GetFileName(target) + "?",
                    "Addon Definition Editor", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            Value = AddonIcons.Import(definitionPath, picturePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't add the picture: " + ex.Message,
                "Addon Definition Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---------- 原版图标 ----------

    // 定义文件变了：游戏目录和缓存根目录跟着变。找目录只读几个小文件，在界面线程上做没有问题。
    private void ResolveGameDirectory()
    {
        _gameDirectory = string.IsNullOrEmpty(DefinitionPath) ? null : GameIconCache.FindGameDirectory(DefinitionPath);
        _gameRoot = _gameDirectory == null ? null : GameIconCache.RootFor(_gameDirectory);
        // 换了项目就不能再用上一个游戏的图标。
        if (_gameSet != null && !string.Equals(_gameSet.Root, _gameRoot, StringComparison.OrdinalIgnoreCase))
        {
            _gameSet = null;
        }

        UpdatePreview();

        // 缓存已经提取好的，后台读一次让预览能出来；没有提取过就不做，提取只在打开网格时开始。
        if (_gameSet == null && _gameDirectory != null && _gameRoot != null && GameIconCache.IsReady(_gameDirectory))
        {
            string root = _gameRoot;
            _ = Task.Run(() => GameIconCache.Load(root)).ContinueWith(task => OnBackgroundFinished(task), TaskScheduler.Default);
        }
    }

    // 预览：Value 对得上一个原版图标、而且缓存已经加载过才显示，否则折叠。图标按整数倍放大到放得下 20 像素，放不下就 1 倍。
    private void UpdatePreview()
    {
        ImageSource? image = _gameSet == null ? null : FindGameIcon(_gameSet, GameIconKind, Value);
        if (image == null)
        {
            PreviewBorder.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            return;
        }

        // 缓存里的图都是 BitmapImage，像素尺寸就是 png 的尺寸。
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

    // Value 的写法：Item 是十进制编号，Enhancer 是帧名。写的不对（不是数字、找不到）就没有图。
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

    // 打开网格时调用。已经加载过就直接显示；没有就找提取或加载，已经在进行中的不另起一次。
    private void GamePopup_Opened(object? sender, EventArgs e)
    {
        // 先按最新的图标重建格子，再清搜索框：清空时 TextChanged 会用这些格子重筛，不会露出上一次的旧格子。
        RefreshGamePopup();
        GameSearchBox.Text = string.Empty;
        FocusWhenIdle(GameSearchBox);
    }

    private void GameIconButton_Click(object sender, RoutedEventArgs e) => GamePopup.IsOpen = !GamePopup.IsOpen;

    private void GameRetryButton_Click(object sender, RoutedEventArgs e) => RefreshGamePopup();

    // 按当前状态决定弹出框显示什么：有图就出网格；没有就找游戏目录、提取或加载。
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

        // 上一次的提取或加载失败了，或者根本没有开始过：重新来。正在进行的就接着等。
        if (_gameLoad == null || _gameLoadRoot != _gameRoot || _gameLoad.IsCompleted)
        {
            StartGameLoad(_gameDirectory);
        }
        else
        {
            ShowGameStatus(LoadingTextFor(_gameDirectory), progress: true, retry: false);
        }
    }

    // 没有缓存时提取，有缓存时只加载。关 Popup 不取消：下次打开直接接着用。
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

    // 线程池上：把结果交回界面线程。Dispatcher.BeginInvoke 只排队，不等结果，所以不用 JoinableTaskFactory。
#pragma warning disable VSTHRD001, VSTHRD110 // 只排队、不等结果；用 Dispatcher 不用 JoinableTaskFactory，离线回归（没有 VS）里也能跑
    private void OnBackgroundFinished(Task<GameIconSet> task)
    {
        Dispatcher.BeginInvoke(new Action(() => ApplyLoaded(task)));
    }
#pragma warning restore VSTHRD001, VSTHRD110

    // 界面线程：加载或提取完成。任何异常都接住显示在弹出框里，不能抛回 VS。
    private void ApplyLoaded(Task<GameIconSet> task)
    {
        try
        {
            if (task.IsFaulted || task.IsCanceled)
            {
                // 预览的后台加载失败就算了（预览保持折叠）；网格这次的失败要告诉用户。
                if (ReferenceEquals(task, _gameLoad) && GamePopup.IsOpen)
                {
                    string message = task.IsFaulted ? task.Exception!.GetBaseException().Message : "The load was canceled.";
                    ShowGameStatus(LoadFailedText + message, progress: false, retry: true);
                }

                return;
            }

#pragma warning disable VSTHRD002 // 走到这里时 task 已经完成（IsFaulted、IsCanceled 都判过），取结果不会等待
            GameIconSet set = task.Result;
#pragma warning restore VSTHRD002
            // 加载期间项目可能已经换了，这份图标不是当前项目的。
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

    // 状态行：说明文字、可选的不确定进度条、可选的 Retry。出现状态行时网格隐藏。
    private void ShowGameStatus(string text, bool progress, bool retry)
    {
        GameStatusText.Text = text;
        GameProgress.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        GameRetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        GameStatusPanel.Visibility = Visibility.Visible;
        GameList.Visibility = Visibility.Collapsed;
    }

    // 每一格：没有图的编号（file 为 null）不列出。格子的值写进 Value：Item 是十进制编号，Enhancer 是帧名。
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
                    "Enhancer icon " + icon.Name, icon.Name, isCurrent));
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
            // 搜索的范围：编号、使用者的 key 和各语言的名字。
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

    // 提示：编号，然后是用它的物品（最多列 MaxUsersInToolTip 个，多了写个数）。
    private static string ItemToolTip(GameItemIcon icon)
    {
        string header = "Item icon " + icon.Index.ToString(CultureInfo.InvariantCulture);
        if (icon.UsedBy.Count == 0)
        {
            return header + Environment.NewLine + "Not used by any item";
        }

        string users = string.Join(", ", icon.UsedBy.Take(MaxUsersInToolTip)
            .Select(usage => GameIconSet.DisplayName(usage) + " (" + usage.Key + ")"));
        if (icon.UsedBy.Count > MaxUsersInToolTip)
        {
            users += ", and " + (icon.UsedBy.Count - MaxUsersInToolTip).ToString(CultureInfo.InvariantCulture) + " more";
        }

        return header + Environment.NewLine + "Used by: " + users;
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
        // 当前值对应的那格选中，方便键盘接着走；不在结果里就什么都不选。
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

    // 每行几格：数第一行里和第一格同一高度的格子。拿不到容器时按 1 格算。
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

    /// <summary>选中一格：Value 写成它的值，关 Popup。鼠标、键盘和离线测试都走这里。</summary>
    internal void ChooseGameIcon(GameIconTile tile)
    {
        GamePopup.IsOpen = false;
        Value = tile.Value;
    }

    /// <summary>离线测试入口：直接用这份图标（不找目录、不提取）并打开网格。</summary>
    internal void ShowGameIcons(GameIconSet set)
    {
        _gameSet = set;
        _gameRoot = set.Root;
        UpdatePreview();
        GamePopup.IsOpen = true;
        RefreshGamePopup();
    }

    /// <summary>离线测试入口：网格里现在显示的格子；弹出框关着或网格没显示时是空的。</summary>
    internal IReadOnlyList<GameIconTile> VisibleGameIconTiles
        => GamePopup.IsOpen && GameList.Visibility == Visibility.Visible ? _gameResults.ToList() : new List<GameIconTile>();

    // 焦点要等弹出框真正显示出来再给，排到界面空闲时，免得打开后拿不到焦点。只排队，不等结果。
#pragma warning disable VSTHRD001, VSTHRD110 // 同上：用 Dispatcher 排队，不用 JoinableTaskFactory
    private void FocusWhenIdle(UIElement element)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => element.Focus()));
    }
#pragma warning restore VSTHRD001, VSTHRD110
}

/// <summary>原版图标网格里的一格。Value 是选中后写进 Icon 的值；DisplayWidth、DisplayHeight 是按整数倍放大后的尺寸。</summary>
internal sealed class GameIconTile
{
    // 格子 36×36，去掉 2 像素边框还剩 32；图标放得下两倍就放大两倍，放不下就 1 倍。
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

    /// <summary>搜索时匹配的文字（编号、帧名、使用者的 key 和名字），各项之间用换行分开。</summary>
    public string SearchText { get; }

    /// <summary>Value 就是当前 Icon 的值，这一格加强调边框。</summary>
    public bool IsCurrent { get; }
}
