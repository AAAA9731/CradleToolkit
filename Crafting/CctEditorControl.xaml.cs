using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CradleLoader.Crafting.Authoring;
using CradleToolkit.Editors;
using CradleToolkit.Localization;

namespace CradleToolkit.Crafting;

/// <summary>
/// .cct editor page: recipe list on the left, details of the selected recipe on the right, problem list below. UI text is English; all logic is in <see cref="CctEditorViewModel"/>.
/// Saving, undo and the Save button are forwarded from here to the view model or VS (like .cres, saving goes through VS and the generator runs with it).
/// </summary>
public partial class CctEditorControl : UserControl
{
    public CctEditorControl()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    public CctEditorViewModel ViewModel { get; } = new CctEditorViewModel();

    /// <summary>The toolbar's Save: <see cref="CctEditorPane"/> hands it to VS to save, same as Ctrl+S.</summary>
    public event EventHandler? SaveRequested;

    /// <summary>Reads the file (<paramref name="isReload"/> as in <see cref="CctEditorViewModel.LoadFromFile"/>). Throws when a reload fails, leaving the editor unchanged.</summary>
    public void LoadFromFile(string path, bool isReload) => ViewModel.LoadFromFile(path, isReload);

    /// <summary>Saves (called by <see cref="CctEditorPane"/> when VS saves). A text box that still has focus commits first, otherwise the last cell's edit would be lost.</summary>
    public void SaveToFile(string path)
    {
        Keyboard.ClearFocus();
        if (ViewModel.HasReadErrors)
        {
            throw new InvalidOperationException(Strings.Crafting_SomeNumbersCanTBeRead);
        }

        SafeFile.WriteAllText(path, ViewModel.ToXml());
        ViewModel.MarkSaved(path);
    }

    public void UpdateFilePath(string path) => ViewModel.UpdateFilePath(path);

    public void Close()
    {
    }

    // ---------- Toolbar ----------

    private void AddRecipe_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        ViewModel.AddRecipe();
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        ViewModel.DuplicateSelected();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        ViewModel.DeleteSelected();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        ViewModel.MoveSelected(-1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        ViewModel.MoveSelected(1);
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        ViewModel.Undo();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        ViewModel.Redo();
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    private void CopyKey_Click(object sender, RoutedEventArgs e)
    {
        string key = ViewModel.GameKeyText;
        if (key.Length == 0) return;
        try
        {
            Clipboard.SetText(key);
            ViewModel.StatusMessage = Strings.Crafting_Copied + key;
        }
        catch (ExternalException)
        {
            // When another program holds the clipboard, do not block editing; copy again next time.
            ViewModel.StatusMessage = Strings.Crafting_TheClipboardIsBusyTryCopy;
        }
    }

    // ---------- Ingredients ----------

    private void AddIngredient_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        if (ViewModel.SelectedRecipe != null) ViewModel.AddIngredient(ViewModel.SelectedRecipe.Ingredients);
    }

    private void RemoveIngredient_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        if (DataContextOf<CctIngredientEditor>(sender) is { } item && ListOf(item) is { } list)
        {
            ViewModel.RemoveIngredient(list, item);
        }
    }

    private void MoveIngredientUp_Click(object sender, RoutedEventArgs e) => MoveIngredient(sender, -1);

    private void MoveIngredientDown_Click(object sender, RoutedEventArgs e) => MoveIngredient(sender, 1);

    private void MoveIngredient(object sender, int delta)
    {
        Keyboard.ClearFocus();
        if (DataContextOf<CctIngredientEditor>(sender) is { } item && ListOf(item) is { } list)
        {
            ViewModel.MoveIngredient(list, item, delta);
        }
    }

    /// <summary>"Move to…": lists the required ingredients and each choice group; picking one moves it there.</summary>
    private void MoveIngredientTo_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        CctIngredientEditor? item = DataContextOf<CctIngredientEditor>(sender);
        CctRecipeEditor? recipe = ViewModel.SelectedRecipe;
        if (item == null || recipe == null || !(sender is Button button)) return;
        ObservableCollection<CctIngredientEditor>? from = ListOf(item);
        if (from == null) return;

        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        CradleTheme.Apply(menu);
        if (!ReferenceEquals(from, recipe.Ingredients))
        {
            AddMoveItem(menu, Strings.Crafting_MainList, () => ViewModel.MoveIngredientTo(from, item, recipe.Ingredients));
        }

        foreach (CctChoiceEditor group in recipe.Choices)
        {
            if (ReferenceEquals(from, group.Options)) continue;
            CctChoiceEditor target = group;
            AddMoveItem(menu, Strings.Crafting_ChoiceGroup + group.Number, () => ViewModel.MoveIngredientToChoice(from, item, target));
        }

        if (menu.Items.Count == 0)
        {
            AddMoveItem(menu, Strings.Crafting_NoOtherPlaceToMoveTo, () => { });
            ((MenuItem)menu.Items[0]).IsEnabled = false;
        }

        menu.IsOpen = true;
    }

    private static void AddMoveItem(ContextMenu menu, string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void PickTarget_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        CctIngredientEditor? ingredient = DataContextOf<CctIngredientEditor>(sender);
        if (ingredient == null) return;
        Window? owner = Window.GetWindow(this);
        string? picked = null;
        switch (ingredient.TargetKind)
        {
            case CctTargetKind.Item:
                picked = CctPickerWindow.PickItem(owner!, ViewModel.FilePath, ingredient.Target);
                break;
            case CctTargetKind.Category:
            case CctTargetKind.ItemCategory:
                picked = CctPickerWindow.PickCategories(owner!, ViewModel.FilePath, ingredient.TargetKind == CctTargetKind.ItemCategory, ingredient.Target);
                break;
            case CctTargetKind.Recipe:
                picked = CctPickerWindow.PickRecipe(owner!, ViewModel.Recipes.Select(r => r.Id), ingredient.Target);
                break;
        }

        if (picked != null) ingredient.Target = picked;
    }

    // ---------- Choice groups ----------

    private void AddChoice_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        if (ViewModel.SelectedRecipe != null) ViewModel.AddChoice(ViewModel.SelectedRecipe);
    }

    private void AddOption_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        if (DataContextOf<CctChoiceEditor>(sender) is { } group) ViewModel.AddIngredient(group.Options);
    }

    private void RemoveChoice_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        if (ViewModel.SelectedRecipe != null && DataContextOf<CctChoiceEditor>(sender) is { } group)
        {
            ViewModel.RemoveChoice(ViewModel.SelectedRecipe, group);
        }
    }

    private void MoveChoiceUp_Click(object sender, RoutedEventArgs e) => MoveChoice(sender, -1);

    private void MoveChoiceDown_Click(object sender, RoutedEventArgs e) => MoveChoice(sender, 1);

    private void MoveChoice(object sender, int delta)
    {
        Keyboard.ClearFocus();
        if (ViewModel.SelectedRecipe != null && DataContextOf<CctChoiceEditor>(sender) is { } group)
        {
            ViewModel.MoveChoice(ViewModel.SelectedRecipe, group, delta);
        }
    }

    // ---------- Results, problem list ----------

    private void PickResult_Click(object sender, RoutedEventArgs e)
    {
        Keyboard.ClearFocus();
        CctRecipeEditor? recipe = ViewModel.SelectedRecipe;
        if (recipe == null) return;
        string? picked = CctPickerWindow.PickItem(Window.GetWindow(this)!, ViewModel.FilePath, recipe.ResultItem);
        if (picked != null) recipe.ResultItem = picked;
    }

    private void ProblemList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ProblemList.SelectedItem is CctProblem problem) ViewModel.SelectProblem(problem);
    }

    // ---------- Helpers ----------

    /// <summary>Data of the row holding the button (DataContext inside the DataTemplate).</summary>
    private static T? DataContextOf<T>(object sender) where T : class
        => (sender as FrameworkElement)?.DataContext as T;

    /// <summary>The list holding an ingredient: required ingredients, or a choice group's options. Returns null when not found.</summary>
    private ObservableCollection<CctIngredientEditor>? ListOf(CctIngredientEditor item)
    {
        CctRecipeEditor? recipe = ViewModel.SelectedRecipe;
        if (recipe == null) return null;
        if (recipe.Ingredients.Contains(item)) return recipe.Ingredients;
        return recipe.Choices.Select(group => group.Options).FirstOrDefault(options => options.Contains(item));
    }
}
