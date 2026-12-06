using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.Map.Connections;
using CradleLoader.Crafting.Authoring;

namespace CradleToolkit.Crafting;

/// <summary>
/// 编辑页里"..."弹出的选择框：物品（原版图标 + 本项目 .citem）、类别（多选）、配方（本文件 + 原版）。
/// 只负责列表和搜索；数据由 <see cref="PickItem"/> 等静态方法准备。
/// </summary>
public partial class CctPickerWindow : Window
{
    private readonly bool multi;
    private readonly List<CctPickEntry> all = new List<CctPickEntry>();
    private readonly HashSet<string> initial;

    // 重建列表时会触发 SelectionChanged：这期间不能把"已选"改成当前列表里看得见的那部分。
    private bool filtering;

    private CctPickerWindow(string title, string caption, bool multi, string current)
    {
        InitializeComponent();
        this.multi = multi;
        Title = title;
        TitleText.Text = title;
        CaptionText.Text = caption;
        EntryList.SelectionMode = multi ? SelectionMode.Multiple : SelectionMode.Single;
        initial = new HashSet<string>(multi ? CctCategories.Split(current) : new[] { current.Trim() }, StringComparer.Ordinal);
    }

    /// <summary>选中的一个 key（单选）。</summary>
    public string Result { get; private set; } = "";

    /// <summary>多选时选中的 key，按列表顺序。</summary>
    public IReadOnlyList<string> Results { get; private set; } = Array.Empty<string>();

    /// <summary>用于定位 Owner、显示状态文字。</summary>
    private void SetEntries(IEnumerable<CctPickEntry> entries)
    {
        all.Clear();
        all.AddRange(entries);
        ApplyFilter();
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyFilter()
    {
        string query = SearchBox.Text.Trim();
        Placeholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        IEnumerable<CctPickEntry> shown = query.Length == 0
            ? all
            : all.Where(e => e.SearchText.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        var list = shown.ToList();
        EntryList.Tag = all.Any(entry => entry.Image != null);
        EntryList.ItemsSource = list;

        // 换列表后把原来选中的项选回来（多选时保留选择，搜索不丢已选的）。
        filtering = true;
        try
        {
            // 单选模式下 ListBox 不许改 SelectedItems（会抛 InvalidOperationException），只能设 SelectedItem。
            if (multi)
            {
                EntryList.SelectedItems.Clear();
                foreach (CctPickEntry entry in list)
                {
                    if (initial.Contains(entry.Key)) EntryList.SelectedItems.Add(entry);
                }
            }
            else
            {
                EntryList.SelectedItem = list.FirstOrDefault(entry => initial.Contains(entry.Key));
                if (EntryList.SelectedItem != null) EntryList.ScrollIntoView(EntryList.SelectedItem);
            }
        }
        finally
        {
            filtering = false;
        }
        OkButton.IsEnabled = initial.Count > 0;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void EntryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 记下用户的选择：搜索时重建列表会用 initial 选回来。
        if (filtering) return;
        initial.Clear();
        foreach (object item in EntryList.SelectedItems)
        {
            if (item is CctPickEntry entry) initial.Add(entry.Key);
        }

        OkButton.IsEnabled = initial.Count > 0;
    }

    private void EntryList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!multi && EntryList.SelectedItem != null) Ok_Click(sender, e);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // 只看 initial：搜索过滤后 SelectedItems 只含当前列表里的项，initial 才是全部已选。
        if (multi)
        {
            Results = all.Where(entry => initial.Contains(entry.Key)).Select(entry => entry.Key).ToList();
        }
        else
        {
            Result = EntryList.SelectedItem is CctPickEntry picked ? picked.Key : "";
        }

        DialogResult = true;
    }

    // ---------- 物品：原版图标（按需提取、后台加载）+ 本项目 .citem ----------

    /// <summary>选一个物品 key。<paramref name="filePath"/> 是正在编辑的 .cct，用来找项目和游戏目录。取消时返回 null。</summary>
    public static string? PickItem(Window owner, string filePath, string current)
    {
        var window = new CctPickerWindow("Pick an item",
            "Original items come from the game's icon set; items marked mod are from this project's .citem files.",
            multi: false, current) { Owner = owner };
        window.SetEntries(ProjectItems(CmapcProject.FindDirectory(filePath)));

        string? gameDirectory = GameIconCache.FindGameDirectory(filePath);
        if (gameDirectory == null)
        {
            window.ShowStatus("No game folder was found for this project, so only the project's items are listed. You can also type an item key into the box.");
        }
        else
        {
            window.ShowStatus("Loading the game's icons…");
            window.StartGameLoad(gameDirectory, window.AddGameItems);
        }

        return window.ShowDialog() == true && window.Result.Length > 0 ? window.Result : null;
    }

    /// <summary>后台读图标缓存（没有就先从游戏里提取），读完在界面线程上交给 <paramref name="apply"/>。</summary>
    private void StartGameLoad(string gameDirectory, Action<GameIconSet> apply)
    {
        Task<GameIconSet> load = GameIconCache.IsReady(gameDirectory)
            ? Task.Run(() => GameIconCache.Load(GameIconCache.RootFor(gameDirectory)))
            : GameIconCache.EnsureAsync(gameDirectory, CancellationToken.None);

        // 继续在界面线程上跑（窗口是模态的，ShowDialog 里会泵消息）。失败时只显示在状态行里，不抛回 VS。
        _ = load.ContinueWith(task => OnGameLoaded(task, apply), TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void OnGameLoaded(Task<GameIconSet> task, Action<GameIconSet> apply)
    {
        if (task.IsFaulted || task.IsCanceled)
        {
            string message = task.IsFaulted ? task.Exception!.GetBaseException().Message : "The load was canceled.";
            ShowStatus("Couldn't load the game's icons: " + message);
            return;
        }

#pragma warning disable VSTHRD002 // 走到这里时 task 已经完成（上面判过 IsFaulted、IsCanceled），取结果不会等待
        GameIconSet set = task.Result;
#pragma warning restore VSTHRD002
        apply(set);
        ShowStatus("");
        ApplyFilter();
    }

    /// <summary>原版物品（按图标的使用者列出）接在项目物品后面。</summary>
    private void AddGameItems(GameIconSet set)
    {
        var entries = new List<CctPickEntry>();
        foreach (GameItemIcon item in set.Items)
        {
            foreach (GameIconUsage usage in item.UsedBy)
            {
                entries.Add(new CctPickEntry(usage.Key, GameIconSet.DisplayName(usage), "item " + item.Index, item.Image));
            }
        }

        // 项目里的物品放在前面，原版的接在后面；两边 key 相同时（很少见）都留着，让作者自己分辨。
        all.RemoveAll(e => !e.IsMod);
        all.AddRange(entries);
    }

    /// <summary>本项目的 .citem 物品。key 取文件里的 Id；读不懂的文件跳过。</summary>
    private static List<CctPickEntry> ProjectItems(string? projectDirectory)
    {
        var result = new List<CctPickEntry>();
        if (projectDirectory == null) return result;
        foreach (string file in CmapcProject.Files(projectDirectory, ".citem"))
        {
            try
            {
                ItemDefinitionDocument item = ItemDefinitionDocument.Parse(File.ReadAllText(file));
                if (item.Id.Length == 0) continue;
                string name = item.NameKey.Length > 0 ? item.NameKey : item.Id;
                result.Add(new CctPickEntry(item.Id, name, "mod · " + Path.GetFileName(file), null, isMod: true));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException || ex is System.Xml.XmlException)
            {
                // 读不懂的 .citem 由它自己的编辑页报错，这里不挡列表。
            }
        }

        return result;
    }

    // ---------- 类别（多选） ----------

    /// <summary>
    /// 选类别（食材或物品分类）。返回用 <c>|</c> 连起来的写法；取消时返回 null。
    /// 食材类别配游戏里的图标（<paramref name="filePath"/> 用来找游戏目录，找不到就不显示图标）；物品分类原版没有图标。
    /// </summary>
    public static string? PickCategories(Window owner, string filePath, bool itemCategory, string current)
    {
        string title = itemCategory ? "Pick item categories" : "Pick ingredient categories";
        string caption = itemCategory
            ? "The ingredient must match all the categories you pick (for example Tool and Food for a kitchen tool)."
            : "The ingredient can be any of the categories you pick (for example Vegetable or Fruit).";
        var window = new CctPickerWindow(title, caption, multi: true, current) { Owner = owner };
        string[] names = itemCategory ? CctCategories.ItemCategories : CctCategories.RecipeCategories;
        window.SetEntries(names.Select(key => new CctPickEntry(key,
            itemCategory ? CctLabels.ItemCategoryName(key) : CctLabels.RecipeCategoryName(key), key)));
        string? gameDirectory = itemCategory ? null : GameIconCache.FindGameDirectory(filePath);
        if (gameDirectory != null)
        {
            window.ShowStatus("Loading the game's icons…");
            window.StartGameLoad(gameDirectory, set =>
            {
                // 换成带图标的新项；顺序和选中状态（按 key 记在 initial 里）不变。
                var withIcons = window.all.Select(entry => new CctPickEntry(entry.Key, entry.Name, entry.Detail,
                    set.FindItem(CctLabels.RecipeCategoryIcon(entry.Key))?.Image)).ToList();
                window.all.Clear();
                window.all.AddRange(withIcons);
            });
        }

        if (window.ShowDialog() != true) return null;
        return string.Join("|", window.Results);
    }

    // ---------- 配方 ----------

    /// <summary>选配方：本文件的配方 Id，以及原版配方 key。取消时返回 null。</summary>
    public static string? PickRecipe(Window owner, IEnumerable<string> localIds, string current)
    {
        var window = new CctPickerWindow("Pick a recipe",
            "Recipes in this file come first; the others are the game's own recipes.", multi: false, current) { Owner = owner };
        var entries = new List<CctPickEntry>();
        foreach (string id in localIds.Where(id => id.Length > 0))
        {
            entries.Add(new CctPickEntry(id, id, "this file"));
        }

        foreach (CctVanillaRecipe recipe in CctVanillaRecipes.All)
        {
            entries.Add(new CctPickEntry(recipe.Key, recipe.Key, "original · " + CctLabels.KindLabel(recipe.Kind)));
        }

        window.SetEntries(entries);
        return window.ShowDialog() == true && window.Result.Length > 0 ? window.Result : null;
    }
}
