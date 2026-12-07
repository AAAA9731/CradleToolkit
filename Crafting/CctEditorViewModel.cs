using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CradleLoader.Crafting.Authoring;
using CradleToolkit.Map.Connections;
using CradleToolkit.Localization;

namespace CradleToolkit.Crafting;

/// <summary>An item in a combo box: Value is an enum or string, Label is the English shown in the UI.</summary>
public sealed class CctOption
{
    public CctOption(object value, string label)
    {
        Value = value;
        Label = label;
    }

    public object Value { get; }

    public string Label { get; }
}

/// <summary>
/// Editor state. All numbers are kept as text (an empty box means not written) and converted to <see cref="CctDocument"/> only when saving and validating,
/// so half-typed numbers are not lost and errors can be listed directly.
/// </summary>
public abstract class CctEditable : ObservableObject
{
    protected CctEditable(CctEditorViewModel owner)
    {
        Owner = owner;
    }

    protected CctEditorViewModel Owner { get; }

    /// <summary>Changes only when the value really changes: records an undo point in the editor first, changes, then revalidates. Returns false when the value is unchanged.</summary>
    protected bool Edit<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        Owner.BeginEdit();
        field = value;
        OnPropertyChanged(name);
        Owner.Refresh();
        return true;
    }
}

/// <summary>An ingredient (required, or an option in a choice group).</summary>
public sealed class CctIngredientEditor : CctEditable
{
    private CctTargetKind targetKind = CctTargetKind.Item;
    private string target = "";
    private string need = "1";
    private string extra = "0";
    private bool noOverfillPenalty;
    private string influence = "";
    private string grade = "0";
    private string nameRule = "";

    public CctIngredientEditor(CctEditorViewModel owner) : base(owner)
    {
    }

    public CctTargetKind TargetKind
    {
        get => targetKind;
        set => Edit(ref targetKind, value);
    }

    /// <summary>Item key, category, item categories (joined with <c>|</c>) or recipe Id, depending on <see cref="TargetKind"/>.</summary>
    public string Target
    {
        get => target;
        set => Edit(ref target, (value ?? "").Trim());
    }

    public string Need
    {
        get => need;
        set => Edit(ref need, value ?? "");
    }

    public string Extra
    {
        get => extra;
        set => Edit(ref extra, value ?? "");
    }

    public bool NoOverfillPenalty
    {
        get => noOverfillPenalty;
        set => Edit(ref noOverfillPenalty, value);
    }

    public string Influence
    {
        get => influence;
        set => Edit(ref influence, value ?? "");
    }

    public string Grade
    {
        get => grade;
        set => Edit(ref grade, value ?? "");
    }

    public string NameRule
    {
        get => nameRule;
        set => Edit(ref nameRule, value ?? "");
    }

    /// <summary>Whether the target uses multi-select categories (Category, ItemCategory).</summary>
    public bool IsCategory => TargetKind == CctTargetKind.Category || TargetKind == CctTargetKind.ItemCategory;

    /// <summary>Target name shown in the row, with categories written as readable English.</summary>
    public string TargetDisplay => CctLabels.TargetText(TargetKind, Target);

    internal void NotifyTarget()
    {
        OnPropertyChanged(nameof(IsCategory));
        OnPropertyChanged(nameof(TargetDisplay));
    }

    internal CctIngredient ToModel(List<string> readErrors, string recipeId)
    {
        string what = string.Format(Strings.Crafting_IngredientDescription, TargetKindName(TargetKind), Target);
        return new CctIngredient
        {
            TargetKind = TargetKind,
            Target = Target,
            Need = ReadInt(Need, 1, Strings.Crafting_Need, readErrors, recipeId, what),
            Extra = ReadInt(Extra, 0, Strings.Crafting_Extra, readErrors, recipeId, what),
            NoOverfillPenalty = NoOverfillPenalty,
            Influence = ReadFloat(Influence, Strings.Crafting_Influence, readErrors, recipeId, what),
            Grade = ReadInt(Grade, 0, Strings.Crafting_Grade, readErrors, recipeId, what),
            NameRule = ReadOptionalInt(NameRule, Strings.Crafting_NameRule2, readErrors, recipeId, what),
        };
    }

    internal static int ReadInt(string text, int fallback, string field, List<string> errors, string recipeId, string what)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return fallback;
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) return value;
        errors.Add(RecipeLabel(recipeId) + WhatLabel(what) + field + Strings.Crafting_MustBeAWholeNumberNot + t + Strings.Crafting_Symbol4);
        return fallback;
    }

    internal static int? ReadOptionalInt(string text, string field, List<string> errors, string recipeId, string what)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) return value;
        errors.Add(RecipeLabel(recipeId) + WhatLabel(what) + field + Strings.Crafting_MustBeAWholeNumberNot + t + Strings.Crafting_Symbol4);
        return null;
    }

    internal static float? ReadFloat(string text, string field, List<string> errors, string recipeId, string what)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        if (float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) return value;
        errors.Add(RecipeLabel(recipeId) + WhatLabel(what) + field + Strings.Crafting_MustBeANumberNot + t + Strings.Crafting_Symbol4);
        return null;
    }

    /// <summary>Kind name in ingredient descriptions: the enum name in English, the Chinese label in zh-cn.</summary>
    private static string TargetKindName(CctTargetKind kind) => kind switch
    {
        CctTargetKind.Item => Strings.Crafting_Item,
        CctTargetKind.Category => Strings.Crafting_Category,
        CctTargetKind.ItemCategory => Strings.Crafting_ItemCategoryKind,
        CctTargetKind.Recipe => Strings.Crafting_Recipe,
        _ => kind.ToString(),
    };

    internal static string RecipeLabel(string recipeId) => string.IsNullOrEmpty(recipeId) ? "" : recipeId + ": ";

    /// <summary>The ingredient's description ("ingredient Item 'x'") followed by a colon; recipe-level numbers (Cost and the like) have no prefix.</summary>
    internal static string WhatLabel(string what) => string.IsNullOrEmpty(what) || what == "recipe" ? "" : what + ": ";
}

/// <summary>A choice group: any one item in the group is enough.</summary>
public sealed class CctChoiceEditor : ObservableObject
{
    public CctChoiceEditor()
    {
    }

    public ObservableCollection<CctIngredientEditor> Options { get; } = new ObservableCollection<CctIngredientEditor>();

    private int number;

    /// <summary>Group number shown in the UI (from 1); renumbered by the view model after groups are removed or added.</summary>
    public int Number
    {
        get => number;
        internal set => SetProperty(ref number, value);
    }
}

/// <summary>Edit state of one recipe.</summary>
public sealed class CctRecipeEditor : CctEditable
{
    private string id = "";
    private CctRecipeKind kind = CctRecipeKind.Cook;
    private CctUnlock unlock = CctUnlock.Book;
    private string bookPrice = "";
    private string cost = "";
    private string afterPrice = "";
    private string costReduceRatio = "";
    private string stockable = "";
    private bool doNotRot;
    private bool isWater;
    private bool edibleInBattle;
    private string title = "";
    private string description = "";
    private string resultItem = "";
    private string resultCount = "1";

    public CctRecipeEditor(CctEditorViewModel owner) : base(owner)
    {
        Ingredients.CollectionChanged += (_, _) => Owner.Refresh();
        Choices.CollectionChanged += (_, _) => Owner.Refresh();
    }

    public string Id
    {
        get => id;
        set => Edit(ref id, (value ?? "").Trim());
    }

    public CctRecipeKind Kind
    {
        get => kind;
        set
        {
            if (Edit(ref kind, value))
            {
                OnPropertyChanged(nameof(IsAlchemy));
                OnPropertyChanged(nameof(KindLabel));
                OnPropertyChanged(nameof(IsTitleEnabled));
            }
        }
    }

    public CctUnlock Unlock
    {
        get => unlock;
        set
        {
            if (Edit(ref unlock, value)) OnPropertyChanged(nameof(UnlockNote));
        }
    }

    public string BookPrice
    {
        get => bookPrice;
        set => Edit(ref bookPrice, value ?? "");
    }

    public string Cost
    {
        get => cost;
        set => Edit(ref cost, value ?? "");
    }

    public string AfterPrice
    {
        get => afterPrice;
        set => Edit(ref afterPrice, value ?? "");
    }

    public string CostReduceRatio
    {
        get => costReduceRatio;
        set => Edit(ref costReduceRatio, value ?? "");
    }

    public string Stockable
    {
        get => stockable;
        set => Edit(ref stockable, value ?? "");
    }

    public bool DoNotRot
    {
        get => doNotRot;
        set => Edit(ref doNotRot, value);
    }

    public bool IsWater
    {
        get => isWater;
        set => Edit(ref isWater, value);
    }

    public bool EdibleInBattle
    {
        get => edibleInBattle;
        set => Edit(ref edibleInBattle, value);
    }

    public string Title
    {
        get => title;
        set => Edit(ref title, value ?? "");
    }

    public string Description
    {
        get => description;
        set => Edit(ref description, value ?? "");
    }

    /// <summary>Item key of the alchemy output; unused for other kinds.</summary>
    public string ResultItem
    {
        get => resultItem;
        set => Edit(ref resultItem, (value ?? "").Trim());
    }

    public string ResultCount
    {
        get => resultCount;
        set => Edit(ref resultCount, value ?? "");
    }

    public ObservableCollection<CctIngredientEditor> Ingredients { get; } = new ObservableCollection<CctIngredientEditor>();

    public ObservableCollection<CctChoiceEditor> Choices { get; } = new ObservableCollection<CctChoiceEditor>();

    public bool IsAlchemy => Kind == CctRecipeKind.Alchemy;

    /// <summary>Alchemy recipe names come from the output item, so the text box is disabled.</summary>
    public bool IsTitleEnabled => !IsAlchemy;

    public string KindLabel => CctLabels.KindLabel(Kind);

    public string UnlockNote => Unlock == CctUnlock.Start
        ? Strings.Crafting_KnownFromTheStartOfA
        : Strings.Crafting_ThePlayerMustGetTheRecipe;

    /// <summary>The recipe key in the game, computed by the view model from the mod Id. null when there is no mod Id.</summary>
    public string GameKey { get; internal set; } = "";

    internal void Reset(CctRecipe recipe)
    {
        // Assign fields directly instead of going through Edit: loading should not record undo points.
        id = recipe.Id ?? "";
        kind = recipe.Kind;
        unlock = recipe.Unlock;
        bookPrice = Num(recipe.BookPrice);
        cost = Num(recipe.Cost);
        afterPrice = Num(recipe.AfterPrice);
        costReduceRatio = recipe.CostReduceRatio?.ToString("R", CultureInfo.InvariantCulture) ?? "";
        stockable = Num(recipe.Stockable);
        doNotRot = recipe.DoNotRot;
        isWater = recipe.IsWater;
        edibleInBattle = recipe.EdibleInBattle;
        title = recipe.Title ?? "";
        description = recipe.Description ?? "";
        resultItem = recipe.ResultItem ?? "";
        resultCount = recipe.ResultCount.ToString(CultureInfo.InvariantCulture);
        Ingredients.Clear();
        foreach (CctIngredient ingredient in recipe.Ingredients) Ingredients.Add(FromModel(ingredient));
        Choices.Clear();
        foreach (CctChoice choice in recipe.Choices)
        {
            var group = new CctChoiceEditor();
            foreach (CctIngredient option in choice.Options) group.Options.Add(FromModel(option));
            Choices.Add(group);
        }
        RenumberChoices();
    }

    internal CctIngredientEditor FromModel(CctIngredient ingredient) => new CctIngredientEditor(Owner)
    {
        TargetKind = ingredient.TargetKind,
        Target = ingredient.Target ?? "",
        Need = ingredient.Need.ToString(CultureInfo.InvariantCulture),
        Extra = ingredient.Extra.ToString(CultureInfo.InvariantCulture),
        NoOverfillPenalty = ingredient.NoOverfillPenalty,
        Influence = ingredient.Influence?.ToString("R", CultureInfo.InvariantCulture) ?? "",
        Grade = ingredient.Grade.ToString(CultureInfo.InvariantCulture),
        NameRule = ingredient.NameRule?.ToString(CultureInfo.InvariantCulture) ?? "",
    };

    internal void RenumberChoices()
    {
        for (int i = 0; i < Choices.Count; i++) Choices[i].Number = i + 1;
    }

    /// <summary>Converts to the model. Unreadable numbers go to readErrors, with vanilla defaults as placeholders.</summary>
    internal CctRecipe ToModel(List<string> readErrors)
    {
        var recipe = new CctRecipe
        {
            Id = Id,
            Kind = Kind,
            Unlock = Unlock,
            BookPrice = ReadOpt(BookPrice, "BookPrice"),
            Cost = ReadOpt(Cost, Strings.Crafting_Cost),
            AfterPrice = ReadOpt(AfterPrice, "AfterPrice"),
            CostReduceRatio = ReadOptFloat(CostReduceRatio, "CostReduceRatio"),
            Stockable = ReadOpt(Stockable, Strings.Crafting_Stockable),
            DoNotRot = DoNotRot,
            IsWater = IsWater,
            EdibleInBattle = EdibleInBattle,
            Title = IsAlchemy || string.IsNullOrWhiteSpace(Title) ? null : Title.Trim(),
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
            ResultItem = IsAlchemy && ResultItem.Length > 0 ? ResultItem : null,
            ResultCount = CctIngredientEditor.ReadInt(ResultCount, 1, Strings.Crafting_ResultCount, readErrors, Id, ""),
        };
        foreach (CctIngredientEditor ingredient in Ingredients) recipe.Ingredients.Add(ingredient.ToModel(readErrors, Id));
        foreach (CctChoiceEditor group in Choices)
        {
            var choice = new CctChoice();
            foreach (CctIngredientEditor option in group.Options) choice.Options.Add(option.ToModel(readErrors, Id));
            recipe.Choices.Add(choice);
        }
        return recipe;
    }

    private int? ReadOpt(string text, string field) => CctIngredientEditor.ReadOptionalInt(text, field, Owner.ReadErrors, Id, "");

    private float? ReadOptFloat(string text, string field) => CctIngredientEditor.ReadFloat(text, field, Owner.ReadErrors, Id, "");

    private static string Num(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
}

/// <summary>A row in the problem list. Clicking it selects the recipe with the problem.</summary>
public sealed class CctProblem
{
    public CctProblem(bool isError, string text, string recipeId)
    {
        IsError = isError;
        Text = text;
        RecipeId = recipeId;
    }

    public bool IsError { get; }

    public string Text { get; }

    /// <summary>Id of the recipe with the problem; empty string when the recipe has no Id or the problem is not about a recipe.</summary>
    public string RecipeId { get; }

    public string Marker => IsError ? "Error" : "Warning";
}

/// <summary>
/// View model of the .cct editor page: recipe list, selected recipe, undo/redo, problem list, saving and loading.
/// Undo uses snapshots of the whole file (stored as .cct text): the file is small, so undoing just reparses instead of tracking each field.
/// </summary>
public sealed class CctEditorViewModel : ObservableObject
{
    private const int UndoLimit = 200;

    // A List used as a stack: undo depth is limited, and a Stack cannot remove from the bottom.
    private readonly List<string> undo = new List<string>();
    private readonly List<string> redo = new List<string>();
    private int suspended;
    private CctRecipeEditor? selectedRecipe;
    private bool isDirty;
    private bool isReadOnly;
    private string statusMessage = "";
    private string? projectDirectory;
    private string? modId;
    private string filePath = "";
    private int errorCount;
    private int warningCount;

    public CctEditorViewModel()
    {
        Recipes.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsEmpty));
            Refresh();
        };
    }

    public ObservableCollection<CctRecipeEditor> Recipes { get; } = new ObservableCollection<CctRecipeEditor>();

    // Combo box options, read by bindings in the UI.
    public IReadOnlyList<CctOption> KindOptions => CctLabels.KindOptions;

    public IReadOnlyList<CctOption> UnlockOptions => CctLabels.UnlockOptions;

    public IReadOnlyList<CctOption> TargetKindOptions => CctLabels.TargetKindOptions;

    public ObservableCollection<CctProblem> Problems { get; } = new ObservableCollection<CctProblem>();

    /// <summary>Errors from unreadable number boxes; must be empty before saving. Refilled on every ToModel.</summary>
    internal List<string> ReadErrors { get; } = new List<string>();

    public CctRecipeEditor? SelectedRecipe
    {
        get => selectedRecipe;
        set
        {
            if (SetProperty(ref selectedRecipe, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(GameKeyText));
                OnPropertyChanged(nameof(ModHint));
                OnPropertyChanged(nameof(CanMoveUp));
                OnPropertyChanged(nameof(CanMoveDown));
            }
        }
    }

    public bool HasSelection => selectedRecipe != null;

    public bool IsEmpty => Recipes.Count == 0;

    public bool IsDirty
    {
        get => isDirty;
        private set => SetProperty(ref isDirty, value);
    }

    /// <summary>A file that could not be read when opened becomes read-only, so saving does not overwrite the original.</summary>
    public bool IsReadOnly
    {
        get => isReadOnly;
        private set => SetProperty(ref isReadOnly, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        set => SetProperty(ref statusMessage, value ?? "");
    }

    public string FilePath => filePath;

    public bool CanUndo => undo.Count > 0 && !IsReadOnly;

    public bool CanRedo => redo.Count > 0 && !IsReadOnly;

    public bool CanMoveUp => selectedRecipe != null && Recipes.IndexOf(selectedRecipe) > 0;

    public bool CanMoveDown => selectedRecipe != null && Recipes.IndexOf(selectedRecipe) < Recipes.Count - 1;

    /// <summary>null when the mod Id cannot be read (no Main.cminfo).</summary>
    public string? ModId => modId;

    /// <summary>Display text of the selected recipe's in-game key; a hint when there is no mod Id.</summary>
    public string GameKeyText
    {
        get
        {
            if (selectedRecipe == null || selectedRecipe.Id.Length == 0) return "";
            return modId == null ? "<mod id>__" + selectedRecipe.Id : CctDocument.RuntimeKey(modId, selectedRecipe.Id);
        }
    }

    public string ModHint => modId == null
        ? Strings.Crafting_NoMainCminfoWasFoundIn
        : Strings.Crafting_UseThisKeyForCLRECIPE;

    public string Summary
    {
        get
        {
            string text = string.Format(Recipes.Count == 1 ? Strings.Crafting_RecipeCountSingular : Strings.Crafting_RecipeCountPlural, Recipes.Count);
            if (errorCount > 0) text += " · " + string.Format(errorCount == 1 ? Strings.Crafting_ErrorCountSingular : Strings.Crafting_ErrorCountPlural, errorCount);
            if (warningCount > 0) text += " · " + string.Format(warningCount == 1 ? Strings.Crafting_WarningCountSingular : Strings.Crafting_WarningCountPlural, warningCount);
            return text;
        }
    }

    /// <summary>The project folder (containing *.csproj); null when not found. Used for the item and recipe lists.</summary>
    public string? ProjectDirectory => projectDirectory;

    // ---------- Reading and writing ----------

    /// <summary>Reads the file. An unreadable file on first open becomes read-only (like .cres); an unreadable file on reload throws, leaving the editor unchanged.</summary>
    public void LoadFromFile(string path, bool isReload)
    {
        CctDocument document;
        string? readError = null;
        string text = File.ReadAllText(path);
        try
        {
            document = CctDocument.Parse(text, Path.GetFileName(path));
        }
        catch (Exception ex) when (!isReload && (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException))
        {
            document = new CctDocument();
            readError = ex.Message;
        }

        filePath = path;
        projectDirectory = CmapcProject.FindDirectory(path);
        modId = ReadModId(projectDirectory);
        Load(document);
        IsReadOnly = readError != null;
        StatusMessage = readError ?? "";
        IsDirty = false;
        undo.Clear();
        redo.Clear();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        RefreshGameKeys();
    }

    /// <summary>After Save As or rename: both the path and the project may change.</summary>
    public void UpdateFilePath(string path)
    {
        filePath = path;
        projectDirectory = CmapcProject.FindDirectory(path);
        modId = ReadModId(projectDirectory);
        RefreshGameKeys();
        OnPropertyChanged(nameof(GameKeyText));
        OnPropertyChanged(nameof(ModHint));
    }

    /// <summary>Text to save. Should not be called when numbers are unreadable (check <see cref="HasReadErrors"/> first).</summary>
    public string ToXml() => Build().ToXml();

    /// <summary>Called after a successful save.</summary>
    public void MarkSaved(string path)
    {
        filePath = path;
        IsDirty = false;
        StatusMessage = Strings.Crafting_Saved + Path.GetFileName(path) + " - " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public bool HasReadErrors
    {
        get
        {
            Build();
            return ReadErrors.Count > 0;
        }
    }

    /// <summary>Converts the editor state to the model, collecting number errors.</summary>
    internal CctDocument Build()
    {
        ReadErrors.Clear();
        var document = new CctDocument();
        foreach (CctRecipeEditor recipe in Recipes) document.Recipes.Add(recipe.ToModel(ReadErrors));
        return document;
    }

    private void Load(CctDocument document)
    {
        suspended++;
        try
        {
            Recipes.Clear();
            foreach (CctRecipe recipe in document.Recipes)
            {
                var editor = new CctRecipeEditor(this);
                editor.Reset(recipe);
                Recipes.Add(editor);
            }
            SelectedRecipe = Recipes.FirstOrDefault();
        }
        finally
        {
            suspended--;
        }
        Refresh();
    }

    // ---------- Undo ----------

    /// <summary>Called before a change: records the current state as an undo point. All changes inside the editor go through here first.</summary>
    internal void BeginEdit()
    {
        if (suspended > 0) return;
        undo.Add(ToXmlQuietly());
        if (undo.Count > UndoLimit) undo.RemoveAt(0);
        redo.Clear();
        IsDirty = true;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public void Undo() => Restore(undo, redo);

    public void Redo() => Restore(redo, undo);

    private void Restore(List<string> from, List<string> to)
    {
        if (from.Count == 0 || IsReadOnly) return;
        string current = ToXmlQuietly();
        string target = from[from.Count - 1];
        from.RemoveAt(from.Count - 1);
        to.Add(current);
        int index = selectedRecipe == null ? -1 : Recipes.IndexOf(selectedRecipe);
        Load(CctDocument.Parse(target));
        if (index >= 0 && Recipes.Count > 0) SelectedRecipe = Recipes[Math.Min(index, Recipes.Count - 1)];
        IsDirty = true;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private string ToXmlQuietly()
    {
        // A snapshot must not fail because a number is unreadable: unreadable values count as not written, so undo returns a savable version.
        CctDocument document = Build();
        return document.ToXml();
    }

    // ---------- Recipe list ----------

    /// <summary>Used when building new edit objects: initializing properties should not record an undo point each.</summary>
    private T Quiet<T>(Func<T> create)
    {
        suspended++;
        try
        {
            return create();
        }
        finally
        {
            suspended--;
        }
    }

    public void AddRecipe()
    {
        BeginEdit();
        var recipe = Quiet(() => new CctRecipeEditor(this) { Id = UniqueId("NewRecipe") });
        Recipes.Add(recipe);
        SelectedRecipe = recipe;
        Refresh();
    }

    public void DuplicateSelected()
    {
        if (selectedRecipe == null) return;
        BeginEdit();
        CctRecipe source = selectedRecipe.ToModel(new List<string>());
        CctRecipeEditor copy = Quiet(() =>
        {
            var editor = new CctRecipeEditor(this);
            editor.Reset(source);
            editor.Id = UniqueId(selectedRecipe.Id + "_copy");
            return editor;
        });
        int at = Recipes.IndexOf(selectedRecipe);
        Recipes.Insert(at + 1, copy);
        SelectedRecipe = copy;
        Refresh();
    }

    public void DeleteSelected()
    {
        if (selectedRecipe == null) return;
        BeginEdit();
        int at = Recipes.IndexOf(selectedRecipe);
        Recipes.Remove(selectedRecipe);
        SelectedRecipe = Recipes.Count == 0 ? null : Recipes[Math.Min(at, Recipes.Count - 1)];
        Refresh();
    }

    public void MoveSelected(int delta)
    {
        if (selectedRecipe == null) return;
        int from = Recipes.IndexOf(selectedRecipe);
        int to = from + delta;
        if (to < 0 || to >= Recipes.Count) return;
        BeginEdit();
        Recipes.Move(from, to);
        Refresh();
    }

    /// <summary>A new Id not used in this file; on conflict appends _2, _3… (copies use _copy, _copy2…, see the callers).</summary>
    private string UniqueId(string preferred)
    {
        var taken = new HashSet<string>(Recipes.Select(r => r.Id), StringComparer.Ordinal);
        if (!taken.Contains(preferred)) return preferred;
        for (int i = 2; ; i++)
        {
            string candidate = preferred.EndsWith("_copy", StringComparison.Ordinal) ? preferred + i : preferred + "_" + i;
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    // ---------- Ingredients and choice groups ----------

    public void AddIngredient(ObservableCollection<CctIngredientEditor> list, CctTargetKind kind = CctTargetKind.Item)
    {
        BeginEdit();
        list.Add(Quiet(() => new CctIngredientEditor(this) { TargetKind = kind }));
        Refresh();
    }

    public void RemoveIngredient(ObservableCollection<CctIngredientEditor> list, CctIngredientEditor item)
    {
        BeginEdit();
        list.Remove(item);
        Refresh();
    }

    public void MoveIngredient(ObservableCollection<CctIngredientEditor> list, CctIngredientEditor item, int delta)
    {
        int from = list.IndexOf(item);
        int to = from + delta;
        if (from < 0 || to < 0 || to >= list.Count) return;
        BeginEdit();
        list.Move(from, to);
        Refresh();
    }

    /// <summary>Moves an ingredient to another list: required ingredients ↔ choice group, or between groups. Appended at the end.</summary>
    public void MoveIngredientTo(ObservableCollection<CctIngredientEditor> from, CctIngredientEditor item, ObservableCollection<CctIngredientEditor> to)
    {
        if (ReferenceEquals(from, to) || !from.Contains(item)) return;
        BeginEdit();
        from.Remove(item);
        to.Add(item);
        Refresh();
    }

    public void AddChoice(CctRecipeEditor recipe)
    {
        BeginEdit();
        CctChoiceEditor group = Quiet(() =>
        {
            var editor = new CctChoiceEditor();
            editor.Options.Add(new CctIngredientEditor(this));
            editor.Options.Add(new CctIngredientEditor(this));
            return editor;
        });
        recipe.Choices.Add(group);
        recipe.RenumberChoices();
        Refresh();
    }

    public void RemoveChoice(CctRecipeEditor recipe, CctChoiceEditor group)
    {
        BeginEdit();
        recipe.Choices.Remove(group);
        recipe.RenumberChoices();
        Refresh();
    }

    public void MoveChoice(CctRecipeEditor recipe, CctChoiceEditor group, int delta)
    {
        int from = recipe.Choices.IndexOf(group);
        int to = from + delta;
        if (from < 0 || to < 0 || to >= recipe.Choices.Count) return;
        BeginEdit();
        recipe.Choices.Move(from, to);
        recipe.RenumberChoices();
        Refresh();
    }

    /// <summary>Moves an ingredient into a choice group (as an option in the group).</summary>
    public void MoveIngredientToChoice(ObservableCollection<CctIngredientEditor> from, CctIngredientEditor item, CctChoiceEditor group)
        => MoveIngredientTo(from, item, group.Options);

    // ---------- Validation ----------

    /// <summary>Recomputes the problem list and counts. Called after every edit.</summary>
    internal void Refresh()
    {
        if (suspended > 0) return;
        Problems.Clear();
        ReadErrors.Clear();
        CctDocument document = Build();
        var problems = new List<CctProblem>();
        foreach (string message in ReadErrors) problems.Add(new CctProblem(true, message, RecipeIdOf(message)));
        foreach (CctDiagnostic diagnostic in document.Validate())
        {
            problems.Add(new CctProblem(diagnostic.Severity == CctSeverity.Error, diagnostic.Message, diagnostic.RecipeId ?? ""));
        }

        foreach (CctProblem problem in problems) Problems.Add(problem);
        errorCount = problems.Count(p => p.IsError);
        warningCount = problems.Count - errorCount;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(CanMoveUp));
        OnPropertyChanged(nameof(CanMoveDown));
        OnPropertyChanged(nameof(IsEmpty));
        RefreshGameKeys();
        OnPropertyChanged(nameof(GameKeyText));
        NotifyTargets();
    }

    private void NotifyTargets()
    {
        foreach (CctRecipeEditor recipe in Recipes)
        {
            foreach (CctIngredientEditor ingredient in recipe.Ingredients) ingredient.NotifyTarget();
            foreach (CctChoiceEditor group in recipe.Choices)
            {
                foreach (CctIngredientEditor option in group.Options) option.NotifyTarget();
            }
        }
    }

    private void RefreshGameKeys()
    {
        foreach (CctRecipeEditor recipe in Recipes)
        {
            recipe.GameKey = modId == null || recipe.Id.Length == 0 ? "" : CctDocument.RuntimeKey(modId, recipe.Id);
        }
    }

    /// <summary>The recipe Id in a problem: can only be guessed from the start of the message ("Id: message"); returns an empty string when it cannot.</summary>
    private static string RecipeIdOf(string message)
    {
        int colon = message.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 ? message.Substring(0, colon) : "";
    }

    /// <summary>Called when a problem is clicked: finds and selects the recipe with the problem.</summary>
    public void SelectProblem(CctProblem problem)
    {
        CctRecipeEditor? target = Recipes.FirstOrDefault(r => r.Id == problem.RecipeId);
        if (target != null) SelectedRecipe = target;
    }

    // ---------- Mod Id ----------

    private static string? ReadModId(string? directory)
    {
        if (directory == null) return null;
        try
        {
            return CradleToolkit.Mod.ModAbout.Load(CradleToolkit.Mod.ModProject.InfoPathIn(directory))?.Id is { Length: > 0 } id ? id : null;
        }
        catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException)
        {
            return null;
        }
    }
}
