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
/// Picker opened by "..." on the editor page: items (vanilla icons + this project's .citem), categories (multi-select), recipes (this file + vanilla).
/// Handles only the list and search; data is prepared by static methods such as <see cref="PickItem"/>.
/// </summary>
public partial class CctPickerWindow : Window
{
    private readonly bool multi;
    private readonly List<CctPickEntry> all = new List<CctPickEntry>();
    private readonly HashSet<string> initial;

    // Rebuilding the list fires SelectionChanged: meanwhile "selected" must not shrink to the part visible in the current list.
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

    /// <summary>The selected key (single select).</summary>
    public string Result { get; private set; } = "";

    /// <summary>Keys selected in multi-select, in list order.</summary>
    public IReadOnlyList<string> Results { get; private set; } = Array.Empty<string>();

    /// <summary>Used to position relative to Owner and show status text.</summary>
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

        // Reselect the previously selected items after the list changes (multi-select keeps its selection, so searching does not lose it).
        filtering = true;
        try
        {
            // In single-select mode ListBox does not allow changing SelectedItems (throws InvalidOperationException); only SelectedItem can be set.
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
        // Record the user's selection: rebuilding the list during search reselects from initial.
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
        // Only look at initial: after search filtering SelectedItems holds only items in the current list; initial is everything selected.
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

    // ---------- Items: vanilla icons (extracted on demand, loaded in the background) + this project's .citem ----------

    /// <summary>Picks an item key. <paramref name="filePath"/> is the .cct being edited, used to find the project and game folder. Returns null when canceled.</summary>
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

    /// <summary>Reads the icon cache in the background (extracting from the game first if missing), then hands it to <paramref name="apply"/> on the UI thread.</summary>
    private void StartGameLoad(string gameDirectory, Action<GameIconSet> apply)
    {
        Task<GameIconSet> load = GameIconCache.IsReady(gameDirectory)
            ? Task.Run(() => GameIconCache.Load(GameIconCache.RootFor(gameDirectory)))
            : GameIconCache.EnsureAsync(gameDirectory, CancellationToken.None);

        // Continue on the UI thread (the window is modal and ShowDialog pumps messages). Failures only show in the status line and are not thrown back to VS.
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

#pragma warning disable VSTHRD002 // The task is already complete here (IsFaulted and IsCanceled checked above), so reading the result does not wait
        GameIconSet set = task.Result;
#pragma warning restore VSTHRD002
        apply(set);
        ShowStatus("");
        ApplyFilter();
    }

    /// <summary>Vanilla items (listed by icon users) follow the project's items.</summary>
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

        // Project items first, vanilla after; when both have the same key (rare), keep both and let the author tell them apart.
        all.RemoveAll(e => !e.IsMod);
        all.AddRange(entries);
    }

    /// <summary>This project's .citem items. key is the Id in the file; unreadable files are skipped.</summary>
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
                // An unreadable .citem reports its error in its own editor page; it does not block the list here.
            }
        }

        return result;
    }

    // ---------- Categories (multi-select) ----------

    /// <summary>
    /// Picks categories (ingredient or item categories). Returns them joined with <c>|</c>; null when canceled.
    /// Ingredient categories show the game's icons (<paramref name="filePath"/> is used to find the game folder; no icons when not found); item categories have no vanilla icons.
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
                // Replace with new entries that have icons; order and selection (kept by key in initial) are unchanged.
                var withIcons = window.all.Select(entry => new CctPickEntry(entry.Key, entry.Name, entry.Detail,
                    set.FindItem(CctLabels.RecipeCategoryIcon(entry.Key))?.Image)).ToList();
                window.all.Clear();
                window.all.AddRange(withIcons);
            });
        }

        if (window.ShowDialog() != true) return null;
        return string.Join("|", window.Results);
    }

    // ---------- Recipes ----------

    /// <summary>Picks recipes: recipe Ids in this file and vanilla recipe keys. Returns null when canceled.</summary>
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
