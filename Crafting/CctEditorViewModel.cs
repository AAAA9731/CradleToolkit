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

namespace CradleToolkit.Crafting;

/// <summary>下拉框里的一项：Value 是枚举或字符串，Label 是界面上的英文。</summary>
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
/// 编辑器里的状态。所有数值都以文字保存（空框就是没写），存盘和校验时才转成 <see cref="CctDocument"/>，
/// 这样输到一半的数字不会丢，错误也能直接列出来。
/// </summary>
public abstract class CctEditable : ObservableObject
{
    protected CctEditable(CctEditorViewModel owner)
    {
        Owner = owner;
    }

    protected CctEditorViewModel Owner { get; }

    /// <summary>值真的变了才改：先让编辑器记下撤销点，再改，最后重新校验。返回 false 表示值没变。</summary>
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

/// <summary>一条材料（普通材料，或任选组里的一个选项）。</summary>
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

    /// <summary>物品 key、类别、物品分类（<c>|</c> 连）或配方 Id，看 <see cref="TargetKind"/>。</summary>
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

    /// <summary>目标是否要用类别多选（Category、ItemCategory）。</summary>
    public bool IsCategory => TargetKind == CctTargetKind.Category || TargetKind == CctTargetKind.ItemCategory;

    /// <summary>一行里显示的目标名字，类别写成可读英文。</summary>
    public string TargetDisplay => CctLabels.TargetText(TargetKind, Target);

    internal void NotifyTarget()
    {
        OnPropertyChanged(nameof(IsCategory));
        OnPropertyChanged(nameof(TargetDisplay));
    }

    internal CctIngredient ToModel(List<string> readErrors, string recipeId)
    {
        string what = "ingredient " + TargetKind + " '" + Target + "'";
        return new CctIngredient
        {
            TargetKind = TargetKind,
            Target = Target,
            Need = ReadInt(Need, 1, "Need", readErrors, recipeId, what),
            Extra = ReadInt(Extra, 0, "Extra", readErrors, recipeId, what),
            NoOverfillPenalty = NoOverfillPenalty,
            Influence = ReadFloat(Influence, "Influence", readErrors, recipeId, what),
            Grade = ReadInt(Grade, 0, "Grade", readErrors, recipeId, what),
            NameRule = ReadOptionalInt(NameRule, "NameRule", readErrors, recipeId, what),
        };
    }

    internal static int ReadInt(string text, int fallback, string field, List<string> errors, string recipeId, string what)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return fallback;
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) return value;
        errors.Add(RecipeLabel(recipeId) + WhatLabel(what) + field + " must be a whole number, not '" + t + "'.");
        return fallback;
    }

    internal static int? ReadOptionalInt(string text, string field, List<string> errors, string recipeId, string what)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) return value;
        errors.Add(RecipeLabel(recipeId) + WhatLabel(what) + field + " must be a whole number, not '" + t + "'.");
        return null;
    }

    internal static float? ReadFloat(string text, string field, List<string> errors, string recipeId, string what)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        if (float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) return value;
        errors.Add(RecipeLabel(recipeId) + WhatLabel(what) + field + " must be a number, not '" + t + "'.");
        return null;
    }

    internal static string RecipeLabel(string recipeId) => string.IsNullOrEmpty(recipeId) ? "" : recipeId + ": ";

    /// <summary>材料的写法（"ingredient Item 'x'"）后面接冒号；配方级的数字（Cost 之类）没有前缀。</summary>
    internal static string WhatLabel(string what) => string.IsNullOrEmpty(what) || what == "recipe" ? "" : what + ": ";
}

/// <summary>任选一组：每组里有一样就行。</summary>
public sealed class CctChoiceEditor : ObservableObject
{
    public CctChoiceEditor()
    {
    }

    public ObservableCollection<CctIngredientEditor> Options { get; } = new ObservableCollection<CctIngredientEditor>();

    private int number;

    /// <summary>界面上的组号（1 起），删组、加组后由视图模型重排。</summary>
    public int Number
    {
        get => number;
        internal set => SetProperty(ref number, value);
    }
}

/// <summary>一条配方的编辑状态。</summary>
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

    /// <summary>炼金产出的物品 key；其它种类不用。</summary>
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

    /// <summary>炼金类的名字由产出物品决定，文本框禁用。</summary>
    public bool IsTitleEnabled => !IsAlchemy;

    public string KindLabel => CctLabels.KindLabel(Kind);

    public string UnlockNote => Unlock == CctUnlock.Start
        ? "Known from the start of a game: the recipe book is put in the player's inventory when the save is first loaded."
        : "The player must get the recipe book first (an event command, a chest prize or the C# API).";

    /// <summary>游戏里的配方 key，由视图模型按模组 Id 算。没有模组 Id 时为 null。</summary>
    public string GameKey { get; internal set; } = "";

    internal void Reset(CctRecipe recipe)
    {
        // 直接用字段赋值，不走 Edit：载入时不应该记撤销点。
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

    /// <summary>转成模型。数字读不懂的写进 readErrors，并用原版默认值占位。</summary>
    internal CctRecipe ToModel(List<string> readErrors)
    {
        var recipe = new CctRecipe
        {
            Id = Id,
            Kind = Kind,
            Unlock = Unlock,
            BookPrice = ReadOpt(BookPrice, "BookPrice"),
            Cost = ReadOpt(Cost, "Cost"),
            AfterPrice = ReadOpt(AfterPrice, "AfterPrice"),
            CostReduceRatio = ReadOptFloat(CostReduceRatio, "CostReduceRatio"),
            Stockable = ReadOpt(Stockable, "Stockable"),
            DoNotRot = DoNotRot,
            IsWater = IsWater,
            EdibleInBattle = EdibleInBattle,
            Title = IsAlchemy || string.IsNullOrWhiteSpace(Title) ? null : Title.Trim(),
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
            ResultItem = IsAlchemy && ResultItem.Length > 0 ? ResultItem : null,
            ResultCount = CctIngredientEditor.ReadInt(ResultCount, 1, "Result count", readErrors, Id, ""),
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

/// <summary>问题列表的一行。点它就选中出问题的配方。</summary>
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

    /// <summary>出问题的配方 Id；配方没 Id 或与文件无关时为空串。</summary>
    public string RecipeId { get; }

    public string Marker => IsError ? "Error" : "Warning";
}

/// <summary>
/// .cct 编辑页的视图模型：配方列表、选中配方、撤销重做、问题列表、存盘和读盘。
/// 撤销用整份文件的快照（存成 .cct 文本）：文件小，回退时直接重新解析，不用逐个字段记。
/// </summary>
public sealed class CctEditorViewModel : ObservableObject
{
    private const int UndoLimit = 200;

    // 用 List 当栈：撤销要限制长度，Stack 不能从底下删。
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

    // 下拉框的选项，界面用绑定读取。
    public IReadOnlyList<CctOption> KindOptions => CctLabels.KindOptions;

    public IReadOnlyList<CctOption> UnlockOptions => CctLabels.UnlockOptions;

    public IReadOnlyList<CctOption> TargetKindOptions => CctLabels.TargetKindOptions;

    public ObservableCollection<CctProblem> Problems { get; } = new ObservableCollection<CctProblem>();

    /// <summary>数字框读不懂的错误；存盘前必须为空。每次 ToModel 都会重新填。</summary>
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

    /// <summary>打开时读不懂的文件转为只读，免得存盘覆盖原文。</summary>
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

    /// <summary>模组 Id 读不到（没有 Main.cminfo）时为 null。</summary>
    public string? ModId => modId;

    /// <summary>选中配方的游戏内 key 的显示文字；没有模组 Id 时提示。</summary>
    public string GameKeyText
    {
        get
        {
            if (selectedRecipe == null || selectedRecipe.Id.Length == 0) return "";
            return modId == null ? "<mod id>__" + selectedRecipe.Id : CctDocument.RuntimeKey(modId, selectedRecipe.Id);
        }
    }

    public string ModHint => modId == null
        ? "No Main.cminfo was found in the project folder, so the mod Id isn't known yet; the key shows a placeholder."
        : "Use this key for CL_RECIPE_UNLOCK and CLAPI.Crafting.";

    public string Summary
    {
        get
        {
            string text = Recipes.Count == 1 ? "1 recipe" : Recipes.Count + " recipes";
            if (errorCount > 0) text += errorCount == 1 ? " · 1 error" : " · " + errorCount + " errors";
            if (warningCount > 0) text += warningCount == 1 ? " · 1 warning" : " · " + warningCount + " warnings";
            return text;
        }
    }

    /// <summary>项目文件夹（含 *.csproj 的目录），找不到时为 null；物品和配方列表用它。</summary>
    public string? ProjectDirectory => projectDirectory;

    // ---------- 读写 ----------

    /// <summary>读文件。首次打开读不懂转只读（和 .cres 一样）；重新载入读不懂就抛出，编辑器保持原样。</summary>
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

    /// <summary>另存为或改名后：路径和项目都可能变。</summary>
    public void UpdateFilePath(string path)
    {
        filePath = path;
        projectDirectory = CmapcProject.FindDirectory(path);
        modId = ReadModId(projectDirectory);
        RefreshGameKeys();
        OnPropertyChanged(nameof(GameKeyText));
        OnPropertyChanged(nameof(ModHint));
    }

    /// <summary>存盘的文本。数字读不懂时不该调用（先看 <see cref="HasReadErrors"/>）。</summary>
    public string ToXml() => Build().ToXml();

    /// <summary>存盘成功后调。</summary>
    public void MarkSaved(string path)
    {
        filePath = path;
        IsDirty = false;
        StatusMessage = "Saved " + Path.GetFileName(path) + " - " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public bool HasReadErrors
    {
        get
        {
            Build();
            return ReadErrors.Count > 0;
        }
    }

    /// <summary>把编辑器里的状态转成模型，同时收集数字错误。</summary>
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

    // ---------- 撤销 ----------

    /// <summary>改动之前调：把现在的状态记成一个撤销点。编辑器内部的改动都先走这里。</summary>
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
        // 快照不能因为某个数字读不懂就失败：读不懂的当作没写，撤销回来的是能存的版本。
        CctDocument document = Build();
        return document.ToXml();
    }

    // ---------- 配方列表 ----------

    /// <summary>建新的编辑对象时用：初始化属性不该各记一个撤销点。</summary>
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

    /// <summary>新 Id：不和本文件里的已有 Id 重复，冲突时加 _2、_3……（复制用的是 _copy、_copy2……，见调用处）。</summary>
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

    // ---------- 材料和任选组 ----------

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

    /// <summary>把材料移到另一个列表：普通材料 ↔ 任选组，或组和组之间。放到末尾。</summary>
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

    /// <summary>把材料移进任选组（组里的选项）。</summary>
    public void MoveIngredientToChoice(ObservableCollection<CctIngredientEditor> from, CctIngredientEditor item, CctChoiceEditor group)
        => MoveIngredientTo(from, item, group.Options);

    // ---------- 校验 ----------

    /// <summary>重新算问题列表和计数。每次编辑后都调。</summary>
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

    /// <summary>问题里带的配方 Id：只能从消息开头猜（"Id: 消息"），猜不到返回空串。</summary>
    private static string RecipeIdOf(string message)
    {
        int colon = message.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 ? message.Substring(0, colon) : "";
    }

    /// <summary>问题列表点选时调：找到出问题的配方并选中。</summary>
    public void SelectProblem(CctProblem problem)
    {
        CctRecipeEditor? target = Recipes.FirstOrDefault(r => r.Id == problem.RecipeId);
        if (target != null) SelectedRecipe = target;
    }

    // ---------- 模组 Id ----------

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
