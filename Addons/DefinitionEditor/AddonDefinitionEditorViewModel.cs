using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.Cui.CuiVisualEditor;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Addons.DefinitionEditor;

/// <summary>
/// .citem/.cplugin/.cskill 共用的编辑器：字段 ↔ 定义文档，每个字段下面的提示和顶部预览都在这里算。
/// 打开文件、跳到回调这类要碰 VS 的事由控件做（<see cref="AddonDefinitionEditorControl"/>）。
/// </summary>
public sealed partial class AddonDefinitionEditorViewModel : ObservableObject
{
    // 这些属性变了不算改动。
    private static readonly HashSet<string> Untracked = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IsDirty), nameof(StatusMessage), nameof(IsReadOnly), nameof(IsEditable),
        nameof(OwnerItems), nameof(SelectedOwner), nameof(CanUndo), nameof(CanRedo),
        nameof(IsRecordingTrigger), nameof(TriggerBoxText),
    };

    private ClangKeyCatalog? texts; // 文件路径定了才有
    private CradleResourceCatalog? images;
    private string filePath = string.Empty;
    private int suspend;
    // 录触发键的状态，不进文档：本次按下过的键（按顺序）、当前还按着的键、最近一次录制的错误。
    private readonly HashSet<string> heldKeys = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<string> pressedKeys = new List<string>();
    private string recordProblem = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsItem), nameof(IsPlugin), nameof(IsSkill), nameof(IsFacet), nameof(KindLabel), nameof(CallbackName),
        nameof(NameLabel), nameof(IconHint), nameof(CallbackHint), nameof(OwnerLabel))]
    private AddonDocumentKind kind;

    [ObservableProperty] private string id = string.Empty;
    [ObservableProperty] private string name = string.Empty;
    [ObservableProperty] private string description = string.Empty;
    [ObservableProperty] private string icon = string.Empty;
    [ObservableProperty] private string color = string.Empty;
    [ObservableProperty] private string price = "0";
    [ObservableProperty] private string stackLimit = "1";
    [ObservableProperty] private string cost = "1";
    [ObservableProperty] private string itemId = string.Empty;
    [ObservableProperty] private AddonUnlockOption? selectedUnlock;
    [ObservableProperty] private AddonTabOption? selectedTab;
    [ObservableProperty] private string triggerKey = string.Empty; // 触发键的写法，如 ba+z、Ctrl+G；空串是被动技能。
    [ObservableProperty] private bool isRecordingTrigger;
    [ObservableProperty] private bool hasCallback;
    [ObservableProperty] private bool isDirty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    private bool isReadOnly;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private IReadOnlyList<AddonProjectItem> ownerItems = Array.Empty<AddonProjectItem>();
    [ObservableProperty] private AddonProjectItem? selectedOwner;

    /// <summary>分类里认不出的那部分（手写的、拼错的），存的时候原样带上。</summary>
    private readonly List<string> unknownCategories = new List<string>();

    // 撤消、重做：每一步是整份文档的 XML 文本，连续打字合成一步。
    private const int MaxUndoSteps = 200;
    private readonly List<string> undoStack = new List<string>();
    private readonly List<string> redoStack = new List<string>();
    private string current = string.Empty; // 当前状态的快照
    private string saved = string.Empty; // 上次读入或存盘时的快照
    private string? lastProperty; // 上一次记录的改动属性
    private DateTime lastChange;

    public AddonDefinitionEditorViewModel()
    {
        foreach (AddonCategoryOption option in Categories)
        {
            option.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CategorySummary));
        }

        PropertyChanged += OnAnyPropertyChanged;
    }

    public string FilePath => filePath;

    public bool IsItem => Kind == AddonDocumentKind.Item;

    public bool IsPlugin => Kind == AddonDocumentKind.Plugin;

    public bool IsSkill => Kind == AddonDocumentKind.Skill;

    public bool IsFacet => !IsItem;

    public bool IsEditable => !IsReadOnly;

    public string KindLabel => Kind switch
    {
        AddonDocumentKind.Item => "Item",
        AddonDocumentKind.Plugin => "Plugin",
        _ => "Skill",
    };

    public string NameLabel => IsItem ? "Name" : "Title";

    public string OwnerLabel => IsPlugin ? "Comes with item" : "Learned from item";

    // 运行时：物品和技能书按 MTR.AItemIcon 的编号取图（技能的图标画在技能书上），插件按 enhancer_icon 的帧名取；写 Res 图片 id 时，运行时另把图放进图标图集（见 AddonIcons）。
    public string IconHint => Kind switch
    {
        AddonDocumentKind.Item => "The id of a Res image (like Icons.Potion, the same id CUI's Image uses; add pictures with a .cres file), or the number of a game item icon. Leave empty to use the icon of the first category.",
        AddonDocumentKind.Plugin => "The id of a Res image (like Icons.Charm, the same id CUI's Image uses; add pictures with a .cres file), or the name of a game enhancer icon frame. Leave empty for the default.",
        _ => "The id of a Res image (like Icons.Book, the same id CUI's Image uses; add pictures with a .cres file), or the number of a game item icon. Shown on the skill book and as the skill's picture in the Skills menu. Leave empty for the default book icon.",
    };

    private CradleImageResource? IconResource => images == null ? null : AddonIcons.Find(images, Icon);

    /// <summary>Icon 是 Res 里的图时，字段下面那一行：图在哪。</summary>
    public string IconResolved
    {
        get
        {
            CradleImageResource? image = IconResource;
            return image == null ? string.Empty : "→ Res image " + image.DisplayName + ": " + image.Detail;
        }
    }

    public ImageSource? IconThumbnail => IconResource?.FullImage;

    public bool HasIconThumbnail => IconThumbnail != null;

    public IReadOnlyList<AddonCategoryOption> Categories { get; } = AddonCategoryOption.CreateAll();

    public IReadOnlyList<AddonUnlockOption> UnlockOptions => AddonUnlockOption.All;

    public IReadOnlyList<AddonTabOption> TabOptions => AddonTabOption.All;

    public bool HasTrigger => IsSkill && Trim(TriggerKey).Length > 0;

    /// <summary>显示用的组合，如 ↓ + Z、Ctrl + G。</summary>
    public string TriggerText => HasTrigger ? AddonSkillKeys.Display(Trim(TriggerKey)) : string.Empty;

    /// <summary>触发键框里的文字：录制中显示已按下的键，否则显示当前的触发键。</summary>
    public string TriggerBoxText => IsRecordingTrigger
        ? (pressedKeys.Count == 0 ? "Press the keys…" : string.Join(" + ", pressedKeys.Select(AddonKeyRecorder.Label)) + " …")
        : (HasTrigger ? TriggerText : "None (click to record keys)");

    /// <summary>录出的键组合不能用，或文件里的写法不对时的提示；没有问题时为空串。</summary>
    public string TriggerError => recordProblem.Length > 0 ? recordProblem
        : HasTrigger && !AddonSkillKeys.IsValidOptional(Trim(TriggerKey))
            ? "\"" + Trim(TriggerKey) + "\" isn't a valid trigger. Click the box and press the keys again."
        : string.Empty;

    /// <summary>和游戏重复的按键提示（有触发键且写法没错时）。</summary>
    public string TriggerOverlap => HasTrigger && TriggerError.Length == 0 ? AddonGameKeys.Overlaps(Trim(TriggerKey)) : string.Empty;

    /// <summary>触发键框下面的说明：录制中、有触发键、被动三种。</summary>
    public string TriggerHint
    {
        get
        {
            if (IsRecordingTrigger)
            {
                return "Hold the keys together, then let go; Esc cancels. Z X C A S D, Left Shift and the arrow keys are recorded as game buttons, which follow the player's key config and gamepad. "
                    + "With Ctrl, Alt or any other key, the whole combination is recorded as keyboard keys.";
            }

            if (!HasTrigger)
            {
                return "Passive: the skill only has OnEnable. Click the box and press keys to also run OnTrigger when the player presses them.";
            }

            const string first = "While the skill is on, pressing these keys together runs OnTrigger once.";
            if (!AddonSkillKeys.TryParse(Trim(TriggerKey), out string[] gameButtons, out AddonKeyModifiers modifiers, out string[] keys))
            {
                return first;
            }

            bool hasButtons = gameButtons.Length > 0;
            bool hasKeys = keys.Length > 0 || modifiers != AddonKeyModifiers.None;
            string kind = hasButtons && hasKeys
                ? "Game buttons follow the player's key config and gamepad; Ctrl, Shift and Alt must match exactly."
                : hasButtons
                    ? "They're game buttons: they follow the player's key config and gamepad, and the game still does its own action for them."
                    : "They're keyboard keys: Ctrl, Shift and Alt must match exactly.";
            return first + " " + kind + " The Skills menu shows the keys.";
        }
    }

    public string TriggerButtonLabel => "Go to " + SkillDefinitionDocument.TriggerCallbackName;

    /// <summary>点触发键框开始录；按住的键全部松开时定下（见 <see cref="RecordKey"/>）。</summary>
    public void BeginRecording()
    {
        if (!IsSkill || IsReadOnly)
        {
            return;
        }

        heldKeys.Clear();
        pressedKeys.Clear();
        recordProblem = string.Empty;
        IsRecordingTrigger = true;
        NotifyRecorder();
    }

    /// <summary>录制中一个键按下或松开；同一个键重复按下没有影响。</summary>
    public void RecordKey(string name, bool down)
    {
        if (!IsRecordingTrigger)
        {
            return;
        }

        if (down)
        {
            heldKeys.Add(name);
            if (!pressedKeys.Contains(name))
            {
                pressedKeys.Add(name);
            }

            NotifyRecorder();
        }
        else if (heldKeys.Remove(name) && heldKeys.Count == 0 && pressedKeys.Count > 0)
        {
            FinishRecording();
        }
    }

    /// <summary>所有键都松开后定下写法；组合不能用时保留原来的触发键，提示错误。</summary>
    private void FinishRecording()
    {
        IsRecordingTrigger = false;
        if (AddonSkillKeys.TryFromPressed(pressedKeys, out string spec, out string error))
        {
            recordProblem = string.Empty;
            TriggerKey = spec;
        }
        else
        {
            recordProblem = error;
        }

        heldKeys.Clear();
        pressedKeys.Clear();
        NotifyRecorder();
    }

    /// <summary>取消录制（Esc、焦点离开），触发键不变。</summary>
    public void CancelRecording()
    {
        if (!IsRecordingTrigger)
        {
            return;
        }

        IsRecordingTrigger = false;
        heldKeys.Clear();
        pressedKeys.Clear();
        NotifyRecorder();
    }

    /// <summary>清掉触发键，技能变成被动。</summary>
    public void ClearTrigger()
    {
        CancelRecording();
        recordProblem = string.Empty;
        TriggerKey = string.Empty;
        NotifyRecorder();
    }

    private void NotifyRecorder()
    {
        OnPropertyChanged(nameof(TriggerBoxText));
        OnPropertyChanged(nameof(TriggerHint));
        OnPropertyChanged(nameof(TriggerError));
        OnPropertyChanged(nameof(TriggerOverlap));
        OnPropertyChanged(nameof(HasTrigger));
        OnPropertyChanged(nameof(TriggerText));
    }

    public string CallbackName => AddonCodeBehind.CallbackNameOf(Kind);

    public string CallbackFileName => Path.GetFileName(AddonCodeBehind.PathOf(filePath));

    public string IdError
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Id))
            {
                return "Required. Other files and your code refer to this " + KindLabel.ToLowerInvariant() + " by its id.";
            }

            return AddonIdentifier.IsValidId(Id)
                ? string.Empty
                : "Use lowercase letters and digits, with a dot between parts, for example mymod.potion.";
        }
    }

    public string IdHint => "Keep it stable once players have saves: saves refer to this id.";

    public string NameResolved => AddonText.Resolution(Name, texts, out _);

    public bool NameMissing
    {
        get
        {
            AddonText.Resolution(Name, texts, out bool missing);
            return missing;
        }
    }

    public string DescriptionResolved => AddonText.Resolution(Description, texts, out _);

    public bool DescriptionMissing
    {
        get
        {
            AddonText.Resolution(Description, texts, out bool missing);
            return missing;
        }
    }

    public string TextHint => "Type the text, or &&key to use a key from a .clang file.";

    /// <summary>Icon 写的名字在 Res 里对上的所有图（不同命名空间可能同名）。</summary>
    private IReadOnlyList<CradleImageResource> IconMatches => images == null ? Array.Empty<CradleImageResource>() : AddonIcons.Matches(images, Icon);

    public string IconError
    {
        get
        {
            IReadOnlyList<CradleImageResource> matches = IconMatches;
            if (matches.Count > 1)
            {
                return "Several Res images are called " + Trim(Icon) + " (" + string.Join(", ", matches.Select(image => image.Reference)) + "). Write the full name.";
            }

            return !IsPlugin && !string.IsNullOrWhiteSpace(Icon) && !AddonIcons.IsGameIconNumber(Icon) && IconResource == null
                ? "No Res image has this id, and it isn't a game icon number."
                : string.Empty;
        }
    }

    public string ColorError => AddonColor.IsValidOptional(Color) ? string.Empty : "Use #RRGGBB or #AARRGGBB.";

    public Brush? ColorSwatch => AddonColor.TryParse(Color, out uint argb)
        ? Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)))
        : null;

    public bool HasColorSwatch => ColorSwatch != null;

    public string PriceError => TryInt(Price, out int value) && value >= 0 ? string.Empty : "Must be 0 or more.";

    public string StackLimitError => TryInt(StackLimit, out int value) && value >= 1 ? string.Empty : "Must be 1 or more.";

    public string CostError => TryInt(Cost, out int value) && value >= 0 ? string.Empty : "Must be 0 or more.";

    /// <summary>有数字没写对，存盘会被挡住：返回要给用户看的原因；没有问题时为空串。</summary>
    public string SaveProblem
    {
        get
        {
            if (IsItem)
            {
                if (PriceError.Length > 0)
                {
                    return "Price: " + PriceError;
                }

                if (StackLimitError.Length > 0)
                {
                    return "Stack limit: " + StackLimitError;
                }
            }
            else if (IsPlugin && CostError.Length > 0)
            {
                return "Slot cost: " + CostError;
            }

            return string.Empty;
        }
    }

    public string CategorySummary
    {
        get
        {
            var labels = Categories.Where(c => c.IsSelected).Select(c => c.Label).ToList();
            labels.AddRange(unknownCategories.Select(c => c + " (unknown)"));
            return labels.Count == 0 ? "Other" : string.Join(", ", labels);
        }
    }

    public string OwnerError
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ItemId))
            {
                return OwnerItems.Count == 0
                    ? "Pick the item this " + KindLabel.ToLowerInvariant() + " belongs to. This project has no .citem files yet: add an Item Definition first."
                    : "Pick the item this " + KindLabel.ToLowerInvariant() + " belongs to.";
            }

            if (!AddonIdentifier.IsValidId(ItemId))
            {
                return "\"" + ItemId + "\" isn't a valid item id.";
            }

            return string.Empty;
        }
    }

    /// <summary>引用的物品在项目里找不到：可能是别的模组定义的，只是提示，不算错。</summary>
    public string OwnerNote => OwnerError.Length == 0 && !OwnerInProject
        ? "No .citem in this project has the id \"" + ItemId + "\". That's fine if another mod defines it."
        : string.Empty;

    private bool OwnerInProject => OwnerItems.Any(o => o.Path.Length > 0 && string.Equals(o.Id, ItemId, StringComparison.Ordinal));

    public bool CanOpenOwner => SelectedOwner != null && SelectedOwner.Path.Length > 0;

    public string UnlockHint => SelectedUnlock?.Hint ?? string.Empty;

    public string CallbackButtonLabel => (HasCallback ? "Go to " : "Add ") + CallbackName;

    public string CallbackHint => Kind switch
    {
        AddonDocumentKind.Item => HasCallback
            ? "OnUse runs when the player uses this item."
            : "Without OnUse the item does nothing when used. Add it to write what happens.",
        AddonDocumentKind.Plugin => HasCallback
            ? "OnEquip runs while the plugin is equipped."
            : "Without OnEquip the plugin only takes up a slot. Add it to write what it does.",
        _ => HasCallback
            ? "OnEnable runs while the skill is turned on."
            : HasTrigger
                ? "Without OnEnable nothing runs when the skill is turned on; OnTrigger below still runs on its key."
                : "Without OnEnable the skill does nothing. Add it to write what it does.",
    };

    public string PreviewTitle
    {
        get
        {
            string text = AddonText.Display(Name, texts);
            return text.Length == 0 ? "(No " + NameLabel.ToLowerInvariant() + ")" : text;
        }
    }

    public string PreviewDescription => AddonText.Display(Description, texts);

    public bool HasPreviewDescription => PreviewDescription.Length > 0;

    public string PreviewDetails
    {
        get
        {
            var parts = new List<string>();
            switch (Kind)
            {
                case AddonDocumentKind.Item:
                    parts.Add(CategorySummary);
                    if (TryInt(Price, out int priceValue))
                    {
                        parts.Add("Price " + priceValue.ToString(CultureInfo.InvariantCulture));
                    }

                    if (TryInt(StackLimit, out int stackValue))
                    {
                        parts.Add("Stacks to " + stackValue.ToString(CultureInfo.InvariantCulture));
                    }

                    break;
                case AddonDocumentKind.Plugin:
                    parts.Add(OwnerSummary);
                    if (TryInt(Cost, out int costValue))
                    {
                        parts.Add(costValue == 1 ? "1 slot" : costValue.ToString(CultureInfo.InvariantCulture) + " slots");
                    }

                    break;
                default:
                    parts.Add(OwnerSummary);
                    if (SelectedUnlock != null)
                    {
                        parts.Add("Learned " + SelectedUnlock.Label.ToLowerInvariant());
                    }

                    if (SelectedTab != null)
                    {
                        parts.Add(SelectedTab.Label + " tab");
                    }

                    parts.Add(HasTrigger ? "Key " + TriggerText : "Passive");

                    break;
            }

            return string.Join("  ·  ", parts.Where(p => p.Length > 0));
        }
    }

    private string OwnerSummary
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ItemId))
            {
                return "No item";
            }

            AddonProjectItem? owner = OwnerItems.FirstOrDefault(o => o.Path.Length > 0 && string.Equals(o.Id, ItemId, StringComparison.Ordinal));
            return "From " + (owner?.Name ?? ItemId);
        }
    }

    public void LoadFromFile(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        suspend++;
        try
        {
            SetPath(path);
            Kind = AddonDocumentFiles.TryKindOf(path, out AddonDocumentKind k)
                ? k
                : throw new AddonFormatException("Unsupported Addons file extension '" + Path.GetExtension(path) + "'.");
            try
            {
                string xml = File.Exists(path) ? File.ReadAllText(path) : AddonDocumentFiles.ToXml(AddonDocumentFiles.Template(Kind));
                Apply(AddonDocumentFiles.Parse(Kind, xml));
                IsReadOnly = false;
                StatusMessage = string.Empty;
            }
            // IO 错误（被占用、没权限）和格式错误一样处理：设为只读，原因放进 StatusMessage。
            catch (Exception ex) when (ex is AddonFormatException || ex is IOException || ex is UnauthorizedAccessException)
            {
                IsReadOnly = true;
                StatusMessage = ex.Message;
            }

            RefreshProject();
            // 读进来的内容是撤消的起点；只读的不记。
            undoStack.Clear();
            redoStack.Clear();
            lastProperty = null;
            if (!IsReadOnly)
            {
                current = saved = Snapshot();
            }
        }
        finally
        {
            suspend--;
            IsDirty = false;
        }

        RefreshAll();
    }

    public void SaveToFile(string path)
    {
        if (IsReadOnly)
        {
            return;
        }

        File.WriteAllText(path, AddonDocumentFiles.ToXml(BuildDocument()), new UTF8Encoding(false));
        saved = current;
        IsDirty = false;
    }

    public bool CanUndo => undoStack.Count > 0 && !IsReadOnly;

    public bool CanRedo => redoStack.Count > 0 && !IsReadOnly;

    /// <summary>撤消一步：当前状态进重做栈，恢复撤消栈顶的快照。</summary>
    public void Undo()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!CanUndo)
        {
            return;
        }

        redoStack.Add(current);
        string text = undoStack[undoStack.Count - 1];
        undoStack.RemoveAt(undoStack.Count - 1);
        Restore(text);
    }

    /// <summary>重做一步，和 <see cref="Undo"/> 对称。</summary>
    public void Redo()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!CanRedo)
        {
            return;
        }

        undoStack.Add(current);
        string text = redoStack[redoStack.Count - 1];
        redoStack.RemoveAt(redoStack.Count - 1);
        Restore(text);
    }

    private string Snapshot() => AddonDocumentFiles.ToXml(BuildDocument());

    /// <summary>把快照文本读回字段；不记撤消，脏标记按和存盘时的快照比。</summary>
    private void Restore(string text)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        suspend++;
        try
        {
            Apply(AddonDocumentFiles.Parse(Kind, text));
            RefreshProject();
        }
        finally
        {
            suspend--;
        }

        current = text;
        lastProperty = null;
        IsDirty = current != saved;
        RefreshAll();
    }

    /// <summary>路径变了（另存为、改名）之后，重新找 .clang 和 Res 图片清单。</summary>
    public void SetPath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        filePath = path ?? string.Empty;
        texts = ClangKeyCatalog.ForCuiFile(filePath);
        images = AddonIcons.CatalogFor(filePath);
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(CallbackFileName));
    }

    /// <summary>重新扫项目里的 .citem，供选所属物品。不记撤消，也不算改动。</summary>
    public void RefreshProject()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string? projectDir = CuiProjectLocator.ResolveProjectDir(filePath);
        List<AddonProjectItem> items = IsFacet ? AddonProjectItem.Scan(projectDir, texts) : new List<AddonProjectItem>();
        string current = ItemId ?? string.Empty;
        if (current.Length > 0 && !items.Any(o => string.Equals(o.Id, current, StringComparison.Ordinal)))
        {
            items.Insert(0, new AddonProjectItem(current, current, "Not in this project", string.Empty));
        }

        suspend++;
        try
        {
            // 换列表时 ComboBox 会先把选中项写成 null；挂起期间的这类变化不写回 ItemId。
            OwnerItems = items;
            SelectedOwner = items.FirstOrDefault(o => string.Equals(o.Id, current, StringComparison.Ordinal));
        }
        finally
        {
            suspend--;
        }

        RefreshAll();
    }

    /// <summary>回调开关：按钮"Add"时打开，× 关掉；回调文件里的代码不动。</summary>
    public void SetCallback(bool value)
    {
        if (IsEditable)
        {
            HasCallback = value;
        }
    }

    partial void OnSelectedOwnerChanged(AddonProjectItem? value)
    {
        if (suspend == 0 && value != null && !string.Equals(ItemId, value.Id, StringComparison.Ordinal))
        {
            ItemId = value.Id;
        }

        OnPropertyChanged(nameof(CanOpenOwner));
    }

    private AddonDefinitionDocument BuildDocument()
    {
        switch (Kind)
        {
            case AddonDocumentKind.Item:
                return new ItemDefinitionDocument
                {
                    Version = AddonFormatVersion.Current,
                    Id = Trim(Id),
                    NameKey = Name ?? string.Empty,
                    DescriptionKey = Description ?? string.Empty,
                    Icon = Trim(Icon),
                    Color = Trim(Color),
                    Price = TryInt(Price, out int priceValue) ? priceValue : 0,
                    StackLimit = TryInt(StackLimit, out int stackValue) ? stackValue : 1,
                    Category = CategoryText(),
                    HasCallback = HasCallback,
                };
            case AddonDocumentKind.Plugin:
                return new PluginDefinitionDocument
                {
                    Version = AddonFormatVersion.Current,
                    Id = Trim(Id),
                    ItemId = Trim(ItemId),
                    TitleKey = Name ?? string.Empty,
                    DescriptionKey = Description ?? string.Empty,
                    Icon = Trim(Icon),
                    Cost = TryInt(Cost, out int costValue) ? costValue : 1,
                    HasCallback = HasCallback,
                };
            default:
                return new SkillDefinitionDocument
                {
                    Version = AddonFormatVersion.Current,
                    Id = Trim(Id),
                    ItemId = Trim(ItemId),
                    TitleKey = Name ?? string.Empty,
                    DescriptionKey = Description ?? string.Empty,
                    Icon = Trim(Icon),
                    Unlock = SelectedUnlock?.Policy ?? AddonSkillUnlockPolicy.ConsumeOwnerItem,
                    Tab = SelectedTab?.Tab ?? AddonSkillTab.Attack,
                    // 写法不对也原样存，生成时报错。
                    TriggerKey = Trim(TriggerKey),
                    HasCallback = HasCallback,
                };
        }
    }

    private void Apply(AddonDefinitionDocument document)
    {
        Id = document.Id;
        HasCallback = document.HasCallback;
        Color = string.Empty;
        ItemId = string.Empty;
        switch (document)
        {
            case ItemDefinitionDocument item:
                Name = item.NameKey;
                Description = item.DescriptionKey;
                Icon = item.Icon;
                Color = item.Color;
                Price = item.Price.ToString(CultureInfo.InvariantCulture);
                StackLimit = item.StackLimit.ToString(CultureInfo.InvariantCulture);
                ApplyCategory(item.Category);
                break;
            case PluginDefinitionDocument plugin:
                ItemId = plugin.ItemId;
                Name = plugin.TitleKey;
                Description = plugin.DescriptionKey;
                Icon = plugin.Icon;
                Cost = plugin.Cost.ToString(CultureInfo.InvariantCulture);
                break;
            case SkillDefinitionDocument skill:
                ItemId = skill.ItemId;
                Name = skill.TitleKey;
                Description = skill.DescriptionKey;
                Icon = skill.Icon;
                SelectedUnlock = UnlockOptions.FirstOrDefault(o => o.Policy == skill.Unlock) ?? UnlockOptions[1];
                SelectedTab = TabOptions.FirstOrDefault(o => o.Tab == skill.Tab) ?? TabOptions[0];
                // 换上文件里的写法前先停掉录制。
                CancelRecording();
                recordProblem = string.Empty;
                TriggerKey = skill.TriggerKey ?? string.Empty;
                break;
        }
    }

    /// <summary>按原版 <c>NelItem.calcCateg</c> 的写法解析：枚举名用 | 连，这里不分大小写；OTHER 或空表示没有分类。</summary>
    private void ApplyCategory(string text)
    {
        unknownCategories.Clear();
        foreach (AddonCategoryOption option in Categories)
        {
            option.IsSelected = false;
        }

        foreach (string part in (text ?? string.Empty).Split('|'))
        {
            string flag = part.Trim();
            if (flag.Length == 0 || string.Equals(flag, "OTHER", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AddonCategoryOption? option = Categories.FirstOrDefault(c => string.Equals(c.Flag, flag, StringComparison.OrdinalIgnoreCase));
            if (option != null)
            {
                option.IsSelected = true;
            }
            else
            {
                unknownCategories.Add(flag);
            }
        }
    }

    private string CategoryText()
    {
        var flags = Categories.Where(c => c.IsSelected).Select(c => c.Flag).Concat(unknownCategories).ToList();
        return flags.Count == 0 ? "OTHER" : string.Join("|", flags);
    }

    private void OnAnyPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        string? property = args.PropertyName;
        if (property == null || Untracked.Contains(property) || IsDerived(property))
        {
            return;
        }

        if (suspend == 0 && !IsReadOnly)
        {
            string now = Snapshot();
            if (now != current)
            {
                // 同一属性一秒内接着改（打字），合成一步撤消，不再压栈。
                bool merge = property == lastProperty && DateTime.UtcNow - lastChange < TimeSpan.FromSeconds(1);
                if (!merge)
                {
                    undoStack.Add(current);
                    if (undoStack.Count > MaxUndoSteps)
                    {
                        undoStack.RemoveAt(0);
                    }
                }

                redoStack.Clear();
                current = now;
                lastProperty = property;
                lastChange = DateTime.UtcNow;
            }

            IsDirty = current != saved;
        }

        RefreshAll();
    }

    private static bool IsDerived(string property) => property.EndsWith("Error", StringComparison.Ordinal)
        || property.EndsWith("Resolved", StringComparison.Ordinal) || property.EndsWith("Missing", StringComparison.Ordinal)
        || property.StartsWith("Preview", StringComparison.Ordinal) || property.StartsWith("HasPreview", StringComparison.Ordinal)
        || property.StartsWith("Callback", StringComparison.Ordinal) || property.StartsWith("Can", StringComparison.Ordinal)
        || property is nameof(ColorSwatch) or nameof(HasColorSwatch) or nameof(IconThumbnail) or nameof(HasIconThumbnail)
            or nameof(TriggerBoxText) or nameof(HasTrigger) or nameof(TriggerHint) or nameof(TriggerButtonLabel) or nameof(TriggerText) or nameof(TriggerOverlap) or nameof(UnlockHint) or nameof(IsItem) or nameof(IsPlugin)
            or nameof(IsSkill) or nameof(IsFacet) or nameof(KindLabel) or nameof(NameLabel) or nameof(IconHint) or nameof(OwnerLabel)
            or nameof(FilePath) or nameof(OwnerNote);

    /// <summary>派生的提示和预览一起刷新；量很小，不必逐个追依赖。</summary>
    private void RefreshAll()
    {
        foreach (string property in new[]
        {
            nameof(IdError), nameof(NameResolved), nameof(NameMissing), nameof(DescriptionResolved), nameof(DescriptionMissing),
            nameof(IconError), nameof(IconResolved), nameof(IconThumbnail), nameof(HasIconThumbnail), nameof(ColorError), nameof(ColorSwatch), nameof(HasColorSwatch), nameof(PriceError),
            nameof(StackLimitError), nameof(CostError), nameof(OwnerError), nameof(OwnerNote), nameof(CanOpenOwner), nameof(UnlockHint),
            nameof(CallbackButtonLabel), nameof(CallbackHint), nameof(HasTrigger), nameof(TriggerBoxText), nameof(TriggerHint), nameof(TriggerText), nameof(TriggerError), nameof(TriggerOverlap), nameof(PreviewTitle), nameof(PreviewDescription),
            nameof(HasPreviewDescription), nameof(PreviewDetails),
        })
        {
            OnPropertyChanged(property);
        }
    }

    private static string Trim(string? value) => (value ?? string.Empty).Trim();

    private static bool TryInt(string? value, out int result) =>
        int.TryParse((value ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);

    private static Brush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
