using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
        nameof(IsRecordingTrigger), nameof(TriggerBoxText), nameof(ShowAdvancedStaffStats),
    };

    private ClangKeyCatalog? texts; // 文件路径定了才有
    private CradleResourceCatalog? images;
    private bool imageCatalogWatched; // 编辑器显示着时为 true，这时才订阅 images.Changed
    private System.Windows.Threading.Dispatcher? uiDispatcher; // AttachImageCatalog 时记下界面线程，images.Changed 回到这里刷新
    private string filePath = string.Empty;
    private int suspend;
    // 录触发键的状态，不进文档：本次按下过的键（按顺序）、当前还按着的键、最近一次录制的错误。
    private readonly HashSet<string> heldKeys = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<string> pressedKeys = new List<string>();
    private string recordProblem = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsItem), nameof(IsPlugin), nameof(IsSkill), nameof(IsFacet), nameof(KindLabel), nameof(CallbackName),
        nameof(NameLabel), nameof(IconHint), nameof(GameIconKind), nameof(CallbackHint), nameof(OwnerLabel), nameof(IsPlainItem), nameof(IsStaff), nameof(ShowCode),
        nameof(IsChest), nameof(IsFood), nameof(ShowStackLimit), nameof(ShowIconAndColor), nameof(ShowIcon))]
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
    // 用途的数字，空串表示没用；HP、MP 裂痕、MP、EP 可以为负。
    [ObservableProperty] private string useHp = string.Empty;
    [ObservableProperty] private string useMpCrack = string.Empty;
    [ObservableProperty] private string useMp = string.Empty;
    [ObservableProperty] private string useEp = string.Empty;
    [ObservableProperty] private string useStrength = "1";
    [ObservableProperty] private string useGradeMultiplier = "3";
    [ObservableProperty] private AddonFlagOption? selectedCookingType; // 为 null 时，认不出的手写类型在 unknownCookingType 里。
    [ObservableProperty] private string cookingFullness = "1";

    // 物品种类；选 Staff 时显示法杖卡片，选 Grenade、Chest、Food 时显示对应的卡片。
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStaff), nameof(IsGrenade), nameof(IsChest), nameof(IsFood), nameof(IsPlainItem), nameof(ShowCode),
        nameof(ShowStackLimit), nameof(ShowIconAndColor), nameof(ShowIcon), nameof(KindLabel), nameof(IconHint), nameof(GameIconKind), nameof(CallbackName))]
    private AddonItemKindOption? selectedItemKind;

    // 法杖的数值、光球和外观图。Look 是 Res 图片的 id，空串用默认法杖的图。
    [ObservableProperty] private string staffColor = string.Empty;
    [ObservableProperty] private string staffHeadX = "0";
    [ObservableProperty] private string staffHeadY = "0";
    [ObservableProperty] private string staffGlowPath = string.Empty;
    [ObservableProperty] private bool showAdvancedStaffStats;
    [ObservableProperty] private string staffLook = string.Empty;

    // 法杖部分有没有填过值：读物品文件时清空为 false，第一次选 Staff 时填默认法杖。
    private bool staffFilled;

    // 手雷的类型、颜色。类型认不出时 SelectedGrenadeType 为 null，手写的类型名在 unknownGrenadeType 里。
    [ObservableProperty] private AddonGrenadeTypeOption? selectedGrenadeType;
    [ObservableProperty] private string grenadeColor = string.Empty;

    // 手雷部分有没有填过值：读物品文件时清空为 false，第一次选 Grenade 时填默认手雷。
    private bool grenadeFilled;
    private string unknownGrenadeType = string.Empty;

    // 箱子的开关和颜色（空串是默认色）；奖品行在 ChestPrizes 里。
    [ObservableProperty] private bool chestRare;
    [ObservableProperty] private string chestColor = string.Empty;

    // 箱子部分有没有填过值：读物品文件时清空为 false，第一次选 Chest 时填默认值。
    private bool chestFilled;

    // 食物的饱腹、喝、战斗中能吃、会变质、消化速度；效果行在 FoodEffectRows 里。
    [ObservableProperty] private string foodFullness = "1";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KindLabel), nameof(EdibleInBattleEnabled))]
    private bool foodDrink;
    [ObservableProperty] private bool foodEdibleInBattle;
    [ObservableProperty] private bool foodRots;
    [ObservableProperty] private string foodDigestRate = "1";

    // 食物部分有没有填过值：同法杖，第一次选 Food 时填默认值。
    private bool foodFilled;

    /// <summary>分类里认不出的那部分（手写的、拼错的），存的时候原样带上。</summary>
    private readonly List<string> unknownCategories = new List<string>();

    // 用途和食材里认不出的手写值：存盘时原样带回去，界面上报错。
    private readonly List<string> unknownCures = new List<string>();
    private readonly List<string> unknownCauses = new List<string>();
    private string unknownCookingType = string.Empty;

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

        WatchChips(CureOptions, nameof(CureOptions), unknownCures);
        WatchChips(CauseOptions, nameof(CauseOptions), unknownCauses);
        foreach (AddonStaffStatRow row in StaffStats)
        {
            row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(StaffStats));
        }

        GrenadeStats = new[] { GrenadeDamage, GrenadeMpDamage, GrenadeRadius };
        foreach (AddonGrenadeStatRow row in GrenadeStats)
        {
            row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(GrenadeStats));
        }

        MainStaffStats = StaffStats.Where(row => !row.Advanced).ToList();
        AdvancedStaffStats = StaffStats.Where(row => row.Advanced).ToList();
        PropertyChanged += OnAnyPropertyChanged;
    }

    public string FilePath => filePath;

    public bool IsItem => Kind == AddonDocumentKind.Item;

    public bool IsPlugin => Kind == AddonDocumentKind.Plugin;

    public bool IsSkill => Kind == AddonDocumentKind.Skill;

    public bool IsFacet => !IsItem;

    /// <summary>物品的种类是法杖。</summary>
    public bool IsStaff => IsItem && SelectedItemKind?.Kind == AddonItemKind.Staff;

    /// <summary>物品的种类是手雷。</summary>
    public bool IsGrenade => IsItem && SelectedItemKind?.Kind == AddonItemKind.Grenade;

    /// <summary>物品的种类是箱子。</summary>
    public bool IsChest => IsItem && SelectedItemKind?.Kind == AddonItemKind.Chest;

    /// <summary>物品的种类是食物。</summary>
    public bool IsFood => IsItem && SelectedItemKind?.Kind == AddonItemKind.Food;

    /// <summary>普通物品：显示分类、用途和食材。法杖、手雷、箱子和食物不显示这些。</summary>
    public bool IsPlainItem => IsItem && !IsStaff && !IsGrenade && !IsChest && !IsFood;

    /// <summary>法杖和箱子没有 OnUse，不显示代码卡片；手雷的回调是 OnExplode，食物是 OnEat，照常显示。</summary>
    public bool ShowCode => !IsStaff && !IsChest;

    /// <summary>箱子总是堆叠 1，不显示堆叠上限。</summary>
    public bool ShowStackLimit => !IsChest;

    /// <summary>箱子不显示图标和物品颜色（箱子的颜色在箱子卡片里）。</summary>
    public bool ShowIconAndColor => !IsChest;

    /// <summary>图标那一栏要显示：物品（箱子除外）、插件和技能都有图标。</summary>
    public bool ShowIcon => IsFacet || ShowIconAndColor;

    /// <summary>喝的食物在战斗中照常能喝，所以勾了"喝"就不能改"战斗中能吃"。</summary>
    public bool EdibleInBattleEnabled => !FoodDrink;

    public bool IsEditable => !IsReadOnly;

    public string KindLabel => IsStaff ? "Staff" : IsGrenade ? "Grenade" : IsChest ? "Chest" : IsFood ? (FoodDrink ? "Drink" : "Food") : Kind switch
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
        AddonDocumentKind.Item when IsStaff => "Choose a Res image or import a PNG (it is copied to Res\\Icons), or pick one of the game's icons with Game icon… (or type its number). Leave empty to use the game's staff icon.",
        AddonDocumentKind.Item => "Choose a Res image or import a PNG (it is copied to Res\\Icons), or pick one of the game's icons with Game icon… (or type its number). Leave empty to use the icon of the first category.",
        AddonDocumentKind.Plugin => "Choose a Res image or import a PNG (it is copied to Res\\Icons), or pick one of the game's icons with Game icon… (or type its frame name). Leave empty for the default.",
        _ => "Choose a Res image or import a PNG (it is copied to Res\\Icons), or pick one of the game's icons with Game icon… (or type its number). Shown on the skill book and as the skill's picture in the Skills menu. Leave empty for the default book icon.",
    };

    /// <summary>图标选择器里"原版图标"用的种类：插件是 enhancer 帧名（Enhancer），物品和技能是物品图标编号（Item）。</summary>
    public string GameIconKind => IsPlugin ? "Enhancer" : "Item";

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

    /// <summary>Res 图片清单，给图标选择器的 Catalog 绑定用。绑定要 public 属性，而 CradleResourceCatalog 是 internal，所以声明成 object，值还是清单本身。</summary>
    public object? ImageCatalog => images;

    /// <summary>编辑器显示时调用：订阅图片清单，导入图片或改了 .cs 后，图标和法杖外观的缩略图马上刷新。</summary>
    public void AttachImageCatalog()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        uiDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        imageCatalogWatched = true;
        SubscribeImages(true);
        RefreshImagePreviews();
    }

    /// <summary>编辑器关掉时调用：退订。清单是按项目缓存的静态对象，不退订的话关掉的编辑器会一直留在内存里。</summary>
    public void DetachImageCatalog()
    {
        imageCatalogWatched = false;
        SubscribeImages(false);
    }

    // 先退订再订阅，重复调用也只有一份。
    private void SubscribeImages(bool on)
    {
        if (images == null)
        {
            return;
        }

        images.Changed -= ImagesChanged;
        if (on)
        {
            images.Changed += ImagesChanged;
        }
    }

    // 清单的 Changed 在线程池线程上触发，回到界面线程再刷新。这里出异常会带崩整个 VS，所以只排队，不做别的。
    private void ImagesChanged(object? sender, EventArgs e)
    {
#pragma warning disable VSTHRD001, VSTHRD110 // 只排队、不等结果；用 Dispatcher 不用 JoinableTaskFactory，离线回归（没有 VS）里也能跑
        uiDispatcher?.BeginInvoke(new Action(RefreshImagePreviews));
#pragma warning restore VSTHRD001, VSTHRD110
    }

    private void RefreshImagePreviews()
    {
        foreach (string property in new[]
        {
            nameof(IconError), nameof(IconResolved), nameof(IconThumbnail), nameof(HasIconThumbnail),
            nameof(StaffLookError), nameof(StaffLookResolved), nameof(StaffLookThumbnail), nameof(HasStaffLookThumbnail),
        })
        {
            OnPropertyChanged(property);
        }
    }

    public IReadOnlyList<AddonCategoryOption> Categories { get; } = AddonCategoryOption.CreateAll();

    private static readonly string[] StatusNames = AddonItemEffects.Names(AddonItemEffects.Statuses);

    public IReadOnlyList<AddonFlagOption> CureOptions { get; } = AddonFlagOption.CreateAll(AddonItemEffects.Statuses);

    public IReadOnlyList<AddonFlagOption> CauseOptions { get; } = AddonFlagOption.CreateAll(AddonItemEffects.Statuses);

    public IReadOnlyList<AddonFlagOption> CookingTypeOptions { get; } = AddonFlagOption.CreateAll(
        new[] { new KeyValuePair<string, string>(string.Empty, "Not an ingredient") }.Concat(AddonItemEffects.CookingTypes));

    public IReadOnlyList<AddonFlagOption> CookingEffectOptions { get; } = AddonFlagOption.CreateAll(AddonItemEffects.CookingEffects);

    public IReadOnlyList<AddonFlagOption> FoodEffectOptions { get; } = AddonFlagOption.CreateAll(AddonFoodEffects.All);

    /// <summary>箱子奖品的品质下拉：0 到 4。</summary>
    public IReadOnlyList<int> ChestGrades { get; } = new[] { 0, 1, 2, 3, 4 };

    public ObservableCollection<AddonEffectRow> EffectRows { get; } = new ObservableCollection<AddonEffectRow>();

    public ObservableCollection<AddonEffectRow> FoodEffectRows { get; } = new ObservableCollection<AddonEffectRow>();

    /// <summary>箱子的奖品行，每行一个奖品。</summary>
    public ObservableCollection<AddonChestPrizeRow> ChestPrizes { get; } = new ObservableCollection<AddonChestPrizeRow>();

    public IReadOnlyList<AddonUnlockOption> UnlockOptions => AddonUnlockOption.All;

    public IReadOnlyList<AddonTabOption> TabOptions => AddonTabOption.All;

    public IReadOnlyList<AddonItemKindOption> ItemKindOptions => AddonItemKindOption.All;

    public IReadOnlyList<AddonGrenadeTypeOption> GrenadeTypeOptions => AddonGrenadeTypeOption.All;

    /// <summary>法杖属性表的 14 行：前 9 行是主要属性，后 5 行在"显示高级属性"里。</summary>
    public IReadOnlyList<AddonStaffStatRow> StaffStats { get; } = AddonStaffStatRow.CreateAll();

    public IReadOnlyList<AddonStaffStatRow> MainStaffStats { get; }

    public IReadOnlyList<AddonStaffStatRow> AdvancedStaffStats { get; }

    /// <summary>手雷的三行数值：伤害、MP 伤害、半径（不能是 0）。</summary>
    public AddonGrenadeStatRow GrenadeDamage { get; } = new AddonGrenadeStatRow("Damage", notZero: false);

    public AddonGrenadeStatRow GrenadeMpDamage { get; } = new AddonGrenadeStatRow("MP damage", notZero: false);

    public AddonGrenadeStatRow GrenadeRadius { get; } = new AddonGrenadeStatRow("Radius (tiles)", notZero: true);

    // 构造函数里赋值：字段初始值里不能引用上面三个实例属性；列表要保持同一个对象，否则每次改值界面都会重建这三行。
    public IReadOnlyList<AddonGrenadeStatRow> GrenadeStats { get; }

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

    public string CallbackName => IsGrenade ? AddonCodeBehind.GrenadeCallbackName : IsFood ? AddonCodeBehind.FoodCallbackName : AddonCodeBehind.CallbackNameOf(Kind);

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

    public string ColorError => ColorProblem(Color);

    public Brush? ColorSwatch => SwatchOf(Color);

    public bool HasColorSwatch => ColorSwatch != null;

    public string StaffColorError => ColorProblem(StaffColor);

    public Brush? StaffColorSwatch => SwatchOf(StaffColor);

    /// <summary>光球预览的颜色：颜色空着时按默认法杖的颜色画。</summary>
    public Brush? StaffGlowFill => SwatchOf(Trim(StaffColor).Length == 0 ? AddonStaffStats.DefaultColor : StaffColor);

    /// <summary>头的位置：两个框都要是数（可以为负）。</summary>
    public string HeadError => TryFloat(StaffHeadX, out _) && TryFloat(StaffHeadY, out _) ? string.Empty : "Write a number.";

    /// <summary>光球路径写错时的提示；空路径合法，表示游戏默认的圆光。</summary>
    public string GlowError => AddonStaffStats.TryParseGlowPath(Trim(StaffGlowPath), out string error) ? string.Empty : error;

    /// <summary>光球形状预览：路径为空时画半径 11 的圆（原版光球的大小）；写错时画空。</summary>
    public Geometry StaffGlowShape
    {
        get
        {
            string path = Trim(StaffGlowPath);
            if (path.Length == 0)
            {
                var circle = new EllipseGeometry(new System.Windows.Point(0, 0), 11, 11);
                circle.Freeze();
                return circle;
            }

            try
            {
                Geometry geometry = Geometry.Parse(path);
                geometry.Freeze();
                return geometry;
            }
            catch (Exception)
            {
                return Geometry.Empty;
            }
        }
    }

    /// <summary>光球预览的放大倍数：形状最远点距中心不超过 10 时为 5，否则缩放到最远点距中心 50，放得进 120 的预览框。空形状为 5。</summary>
    public double StaffGlowScale
    {
        get
        {
            var bounds = StaffGlowShape.Bounds;
            if (bounds.IsEmpty)
            {
                return 5;
            }

            double reach = Math.Max(Math.Max(Math.Abs(bounds.Left), Math.Abs(bounds.Right)), Math.Max(Math.Abs(bounds.Top), Math.Abs(bounds.Bottom)));
            return reach <= 10 ? 5 : 50 / reach;
        }
    }

    public string PriceError => TryInt(Price, out int value) && value >= 0 ? string.Empty : "Must be 0 or more.";

    public string StackLimitError => TryInt(StackLimit, out int value) && value >= 1 ? string.Empty : "Must be 1 or more.";

    public string CostError => TryInt(Cost, out int value) && value >= 0 ? string.Empty : "Must be 0 or more.";

    public string UseHpError => SignedNumberError(UseHp);

    public string UseMpCrackError => SignedNumberError(UseMpCrack);

    public string UseMpError => SignedNumberError(UseMp);

    public string UseEpError => SignedNumberError(UseEp);

    /// <summary>Causes 有芯片选中时才显示强度。</summary>
    public bool ShowUseStrength => CauseOptions.Any(option => option.IsSelected);

    public string UseStrengthError => ShowUseStrength ? WholeNumberError(UseStrength) : string.Empty;

    public string UseGradeMultiplierError => TryMultiplier(UseGradeMultiplier, out _) ? string.Empty : "Write a number, 0 or more.";

    public string CureError => UnknownError(unknownCures, "status");

    public string CauseError => UnknownError(unknownCauses, "status");

    /// <summary>有食材类型（含认不出的手写值）才显示用量和效果。</summary>
    public bool IsIngredient => CookingTypeName.Length > 0;

    public string CookingTypeError => SelectedCookingType == null && unknownCookingType.Length > 0
        ? "'" + unknownCookingType + "' isn't a known ingredient type; pick again."
        : string.Empty;

    public string CookingFullnessError => IsIngredient ? WholeNumberError(CookingFullness) : string.Empty;

    public string CookingEffectsError
    {
        get
        {
            if (!IsIngredient)
            {
                return string.Empty;
            }

            AddonEffectRow? unknown = EffectRows.FirstOrDefault(row => row.Effect == null);
            return unknown != null ? "'" + unknown.UnknownName + "' isn't a known effect; pick again." : EffectsProblem;
        }
    }

    /// <summary>效果行里挡住存盘的问题：同一效果重复，或威力不是整数；没有时为空串。</summary>
    private string EffectsProblem => EffectRows.Select(row => row.EffectName).Distinct(StringComparer.Ordinal).Count() != EffectRows.Count
        ? "Each effect only once."
        : EffectRows.Any(row => !IsWhole(row.Power)) ? "Write a whole number, 0 or more." : string.Empty;

    private CradleImageResource? StaffLookResource => images == null ? null : AddonIcons.Find(images, StaffLook);

    /// <summary>Look 写的名字在 Res 里对上的所有图（不同命名空间可能同名）。</summary>
    private IReadOnlyList<CradleImageResource> StaffLookMatches => images == null ? Array.Empty<CradleImageResource>() : AddonIcons.Matches(images, StaffLook);

    /// <summary>Look 不能用的原因：找不到图、同名多张、或图的尺寸不是法杖模板的尺寸；空 Look 不报错。</summary>
    public string StaffLookError
    {
        get
        {
            if (Trim(StaffLook).Length == 0)
            {
                return string.Empty;
            }

            IReadOnlyList<CradleImageResource> matches = StaffLookMatches;
            if (matches.Count > 1)
            {
                return "Several Res images are called " + Trim(StaffLook) + " (" + string.Join(", ", matches.Select(match => match.Reference)) + "). Write the full name.";
            }

            CradleImageResource? image = StaffLookResource;
            if (image == null)
            {
                return "No Res image has this id. Upload a picture, or add one with a .cres file.";
            }

            if (image.FullImage is { } bitmap && (bitmap.PixelWidth != AddonStaffTemplate.Width || bitmap.PixelHeight != AddonStaffTemplate.Height))
            {
                return $"The picture is {bitmap.PixelWidth}x{bitmap.PixelHeight}; it must be {AddonStaffTemplate.Width}x{AddonStaffTemplate.Height}, the size of the staff template.";
            }

            return string.Empty;
        }
    }

    /// <summary>Look 是 Res 图时，法杖字段下面那一行：图在哪。</summary>
    public string StaffLookResolved
    {
        get
        {
            CradleImageResource? image = StaffLookResource;
            return image == null ? string.Empty : "→ Res image " + image.DisplayName + ": " + image.Detail;
        }
    }

    public ImageSource? StaffLookThumbnail => StaffLookResource?.FullImage;

    public bool HasStaffLookThumbnail => StaffLookThumbnail != null;

    /// <summary>选中的类型，认不出时是手写的原文。</summary>
    private string GrenadeTypeName => SelectedGrenadeType?.Name ?? unknownGrenadeType;

    /// <summary>预览里的类型名：选中的类型的标签，认不出时是手写的原文。</summary>
    private string GrenadeTypeLabel => SelectedGrenadeType?.Label ?? unknownGrenadeType;

    /// <summary>手雷的类型认不出（读进来的手写值）时的提示，重选一个就好。</summary>
    public string GrenadeTypeError => SelectedGrenadeType == null && unknownGrenadeType.Length > 0
        ? "'" + unknownGrenadeType + "' isn't a known grenade type; pick again."
        : string.Empty;

    public string GrenadeColorError => ColorProblem(GrenadeColor);

    public Brush? GrenadeColorSwatch => SwatchOf(GrenadeColor);

    /// <summary>箱子颜色写错时的提示；空串是默认色。</summary>
    public string ChestColorError => ColorProblem(ChestColor);

    /// <summary>箱子色块：颜色空着时画默认的箱子颜色。</summary>
    public Brush? ChestColorSwatch => SwatchOf(Trim(ChestColor).Length == 0 ? AddonChestPrizes.DefaultColor : ChestColor);

    /// <summary>箱子没有奖品时的提示；有奖品时为空串。</summary>
    public string ChestPrizesError => ChestPrizes.Count == 0 ? "A chest needs at least one prize." : string.Empty;

    /// <summary>饱腹是 1 到 <see cref="AddonFoodEffects.MaxFullness"/> 的整数。</summary>
    public string FoodFullnessError => TryInt(FoodFullness, out int value) && value >= 1 && value <= AddonFoodEffects.MaxFullness
        ? string.Empty
        : $"Write a whole number from 1 to {AddonFoodEffects.MaxFullness}.";

    /// <summary>消化速度是大于 0 的数。</summary>
    public string FoodDigestRateError => TryFloat(FoodDigestRate, out float rate) && rate > 0f ? string.Empty : "Write a number above 0.";

    /// <summary>效果行挡住存盘的问题：认不出的名字、同一效果重复、强度不是 -100 到 100 的整数；没有时为空串。</summary>
    public string FoodEffectsError
    {
        get
        {
            AddonEffectRow? unknown = FoodEffectRows.FirstOrDefault(row => row.Effect == null);
            if (unknown != null)
            {
                return "'" + unknown.UnknownName + "' isn't a known effect; pick again.";
            }

            if (FoodEffectRows.Select(row => row.EffectName).Distinct(StringComparer.Ordinal).Count() != FoodEffectRows.Count)
            {
                return "Each effect only once.";
            }

            return FoodEffectRows.Any(row => !IsLevel(row.Power)) ? "Write a whole number from -100 to 100." : string.Empty;
        }
    }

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

                if (ShowStackLimit && StackLimitError.Length > 0)
                {
                    return "Stack limit: " + StackLimitError;
                }

                // 法杖、手雷、箱子、食物不显示用途和食材，那两块的数字不挡存盘。
                if (IsStaff)
                {
                    return StaffProblem;
                }

                if (IsGrenade)
                {
                    return GrenadeProblem;
                }

                if (IsChest)
                {
                    return ChestProblem;
                }

                if (IsFood)
                {
                    return FoodProblem;
                }

                if (UseHpError.Length > 0)
                {
                    return "HP: " + UseHpError;
                }

                if (UseMpCrackError.Length > 0)
                {
                    return "MP crack: " + UseMpCrackError;
                }

                if (UseMpError.Length > 0)
                {
                    return "MP: " + UseMpError;
                }

                if (UseEpError.Length > 0)
                {
                    return "EP: " + UseEpError;
                }

                if (UseStrengthError.Length > 0)
                {
                    return "Strength: " + UseStrengthError;
                }

                if (UseGradeMultiplierError.Length > 0)
                {
                    return "Best grade multiplier: " + UseGradeMultiplierError;
                }

                // 食材的数字和效果没填对也挡住存盘；认不出的手写值不挡，原样存。
                if (IsIngredient)
                {
                    if (CookingFullnessError.Length > 0)
                    {
                        return "Fullness: " + CookingFullnessError;
                    }

                    if (EffectsProblem.Length > 0)
                    {
                        return "Effects: " + EffectsProblem;
                    }
                }
            }
            else if (IsPlugin && CostError.Length > 0)
            {
                return "Slot cost: " + CostError;
            }

            return string.Empty;
        }
    }

    /// <summary>法杖里挡住存盘的问题：属性数字、头的位置、光球路径、外观图；没有时为空串。</summary>
    private string StaffProblem
    {
        get
        {
            AddonStaffStatRow? bad = StaffStats.FirstOrDefault(row => row.Error.Length > 0);
            if (bad != null)
            {
                return bad.Label + ": " + bad.Error;
            }

            if (HeadError.Length > 0)
            {
                return "Head position: " + HeadError;
            }

            if (GlowError.Length > 0)
            {
                return "Glow shape: " + GlowError;
            }

            return StaffLookError.Length > 0 ? "Look: " + StaffLookError : string.Empty;
        }
    }

    /// <summary>手雷里挡住存盘的问题：类型、数值、颜色；没有时为空串。</summary>
    private string GrenadeProblem
    {
        get
        {
            if (GrenadeTypeError.Length > 0)
            {
                return "Type: " + GrenadeTypeError;
            }

            AddonGrenadeStatRow? bad = GrenadeStats.FirstOrDefault(row => row.Error.Length > 0);
            if (bad != null)
            {
                return bad.Label + ": " + bad.Error;
            }

            return GrenadeColorError.Length > 0 ? "Color: " + GrenadeColorError : string.Empty;
        }
    }

    /// <summary>箱子里挡住存盘的问题：没有奖品、某行奖品不对、颜色写错；没有时为空串。</summary>
    private string ChestProblem
    {
        get
        {
            if (ChestPrizesError.Length > 0)
            {
                return ChestPrizesError;
            }

            for (int i = 0; i < ChestPrizes.Count; i++)
            {
                if (ChestPrizes[i].Error.Length > 0)
                {
                    return "Prize " + (i + 1).ToString(CultureInfo.InvariantCulture) + ": " + ChestPrizes[i].Error;
                }
            }

            return ChestColorError.Length > 0 ? "Color: " + ChestColorError : string.Empty;
        }
    }

    /// <summary>食物里挡住存盘的问题：饱腹、效果、消化速度；没有时为空串。</summary>
    private string FoodProblem
    {
        get
        {
            if (FoodFullnessError.Length > 0)
            {
                return "Fullness: " + FoodFullnessError;
            }

            if (FoodEffectsError.Length > 0)
            {
                return "Effects: " + FoodEffectsError;
            }

            return FoodDigestRateError.Length > 0 ? "Digest rate: " + FoodDigestRateError : string.Empty;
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
        AddonDocumentKind.Item when IsGrenade => HasCallback
            ? "OnExplode runs when this grenade explodes."
            : "Without OnExplode the grenade just explodes. Add it to run your code when it explodes (where, which grade).",
        AddonDocumentKind.Item when IsFood => HasCallback
            ? "OnEat runs when the player eats or drinks this food."
            : "Without OnEat the food just goes into the stomach. Add it to run your code when it's eaten or drunk.",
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
                    if (IsStaff)
                    {
                        parts.AddRange(MainStaffStats.Take(2).Select(StatPreview));
                        break;
                    }

                    if (IsChest)
                    {
                        parts.Add(ChestPrizes.Count == 1 ? "1 prize" : ChestPrizes.Count.ToString(CultureInfo.InvariantCulture) + " prizes");
                        if (ChestRare)
                        {
                            parts.Add("Rare");
                        }

                        break;
                    }

                    if (IsFood)
                    {
                        if (TryInt(FoodFullness, out int fullness))
                        {
                            parts.Add("fills " + fullness.ToString(CultureInfo.InvariantCulture));
                        }

                        parts.AddRange(FoodEffectRows.Take(2).Select(FoodEffectText));
                        break;
                    }

                    if (IsGrenade)
                    {
                        string damage = GradeRange(Trim(GrenadeDamage.Grade0), Trim(GrenadeDamage.Grade4));
                        parts.Add(GrenadeTypeLabel);
                        parts.Add(damage.Length == 0 ? string.Empty : damage + " damage");
                        break;
                    }

                    parts.Add(CategorySummary);
                    if (TryInt(Price, out int priceValue))
                    {
                        parts.Add("Price " + priceValue.ToString(CultureInfo.InvariantCulture));
                    }

                    if (TryInt(StackLimit, out int stackValue))
                    {
                        parts.Add("Stacks to " + stackValue.ToString(CultureInfo.InvariantCulture));
                    }

                    parts.Add(UseSummary);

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

    /// <summary>
    /// 读文件。<paramref name="isReload"/> 为 false（首次打开）时读不出来就转只读，原因放进 StatusMessage；
    /// 为 true（外部改动后重新载入）时读不出来就把异常原样抛出，编辑器里的内容、撤消栈、脏标记都不动，
    /// 由 CradleDocumentPane.ReloadFromDisk 提示并保留编辑器里的版本（不然没存的修改没了，还变成只读存不了）。
    /// </summary>
    public void LoadFromFile(string path, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        AddonDocumentKind kind = AddonDocumentFiles.TryKindOf(path, out AddonDocumentKind k)
            ? k
            : throw new AddonFormatException("Unsupported Addons file extension '" + Path.GetExtension(path) + "'.");

        // 先解析到局部变量，成功了再动编辑器的状态（Reset* 也在这之后）。
        AddonDefinitionDocument? document = null;
        string readError = string.Empty;
        try
        {
            string xml = File.Exists(path) ? File.ReadAllText(path) : AddonDocumentFiles.ToXml(AddonDocumentFiles.Template(kind));
            document = AddonDocumentFiles.Parse(kind, xml);
        }
        // IO 错误（被占用、没权限）和格式错误一样处理：首次打开时设为只读，原因放进 StatusMessage。
        catch (Exception ex) when (!isReload && (ex is AddonFormatException || ex is IOException || ex is UnauthorizedAccessException))
        {
            readError = ex.Message;
        }

        suspend++;
        try
        {
            SetPath(path);
            ResetStaff();
            ResetGrenade();
            ResetChest();
            ResetFood();
            Kind = kind;
            if (document != null)
            {
                Apply(document);
                IsReadOnly = false;
                StatusMessage = string.Empty;
            }
            else
            {
                IsReadOnly = true;
                StatusMessage = readError;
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

        SafeFile.WriteAllText(path, AddonDocumentFiles.ToXml(BuildDocument()), new UTF8Encoding(false));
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
        // 清单换了：旧的退订；编辑器显示着就订阅新的。
        SubscribeImages(false);
        images = AddonIcons.CatalogFor(filePath);
        SubscribeImages(imageCatalogWatched);
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(CallbackFileName));
        OnPropertyChanged(nameof(ImageCatalog));
        RefreshImagePreviews();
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

    /// <summary>加一行效果：选第一个还没用过的，威力 0。</summary>
    public void AddEffect()
    {
        AddonFlagOption? unused = CookingEffectOptions.FirstOrDefault(option => !EffectRows.Any(row => row.Effect == option));
        AddRow(new AddonEffectRow(unused ?? CookingEffectOptions[0], string.Empty, "0"));
    }

    /// <summary>删掉一行效果。</summary>
    public void RemoveEffect(AddonEffectRow row)
    {
        if (EffectRows.Remove(row))
        {
            OnPropertyChanged(nameof(EffectRows));
        }
    }

    /// <summary>加一行食物效果：选第一个还没用过的，强度 0。</summary>
    public void AddFoodEffect()
    {
        AddonFlagOption? unused = FoodEffectOptions.FirstOrDefault(option => !FoodEffectRows.Any(row => row.Effect == option));
        AddFoodRow(new AddonEffectRow(unused ?? FoodEffectOptions[0], string.Empty, "0"));
    }

    /// <summary>删掉一行食物效果。</summary>
    public void RemoveFoodEffect(AddonEffectRow row)
    {
        if (FoodEffectRows.Remove(row))
        {
            OnPropertyChanged(nameof(FoodEffectRows));
        }
    }

    /// <summary>加一行奖品：物品空着，数量 1，品质 0，权重 1。</summary>
    public void AddChestPrize() => AddPrizeRow(string.Empty, "1", 0, "1");

    /// <summary>删掉一行奖品。</summary>
    public void RemoveChestPrize(AddonChestPrizeRow row)
    {
        if (ChestPrizes.Remove(row))
        {
            OnPropertyChanged(nameof(ChestPrizes));
        }
    }

    partial void OnSelectedItemKindChanged(AddonItemKindOption? value)
    {
        // 第一次选 Staff、Grenade、Chest 或 Food 且那部分还没填过：先填默认值。放在 suspend 里，和选种类记成同一步撤消。
        if (suspend == 0 && value?.Kind == AddonItemKind.Staff && !staffFilled)
        {
            suspend++;
            try
            {
                ApplyStaff(ItemStaffDocument.CreateDefault());
            }
            finally
            {
                suspend--;
            }
        }

        if (suspend == 0 && value?.Kind == AddonItemKind.Grenade && !grenadeFilled)
        {
            suspend++;
            try
            {
                ApplyGrenade(ItemGrenadeDocument.CreateDefault(AddonGrenadeTypes.DefaultType));
            }
            finally
            {
                suspend--;
            }
        }

        if (suspend == 0 && value?.Kind == AddonItemKind.Chest && !chestFilled)
        {
            suspend++;
            try
            {
                ApplyChest(new ItemChestDocument());
            }
            finally
            {
                suspend--;
            }
        }

        if (suspend == 0 && value?.Kind == AddonItemKind.Food && !foodFilled)
        {
            suspend++;
            try
            {
                ApplyFood(new ItemFoodDocument());
            }
            finally
            {
                suspend--;
            }
        }
    }

    partial void OnSelectedGrenadeTypeChanged(AddonGrenadeTypeOption? value)
    {
        // 换类型：三项数值换成这个类型的默认值。放在 suspend 里，和换类型记成同一步撤消。
        if (suspend == 0 && value != null)
        {
            unknownGrenadeType = string.Empty;
            suspend++;
            try
            {
                SetGrenadeNumbers(value.Type);
            }
            finally
            {
                suspend--;
            }
        }
    }

    partial void OnSelectedCookingTypeChanged(AddonFlagOption? value)
    {
        // 用户重选了类型，认不出的旧值就不要了。
        if (suspend == 0 && value != null)
        {
            unknownCookingType = string.Empty;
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
                ItemDefinitionDocument item = new ItemDefinitionDocument
                {
                    Version = AddonFormatVersion.Current,
                    Id = Trim(Id),
                    NameKey = Name ?? string.Empty,
                    DescriptionKey = Description ?? string.Empty,
                    // 箱子不显示图标和颜色，不写进文档。
                    Icon = IsChest ? string.Empty : Trim(Icon),
                    Color = IsChest ? string.Empty : Trim(Color),
                    Price = TryInt(Price, out int priceValue) ? priceValue : 0,
                    // 箱子总是堆叠 1。
                    StackLimit = IsChest ? 1 : TryInt(StackLimit, out int stackValue) ? stackValue : 1,
                    Category = CategoryText(),
                    Use = BuildUse(),
                    Cooking = BuildCooking(),
                    // 法杖不会被使用，箱子没有代码，OnUse 不写进文档。
                    HasCallback = !IsStaff && !IsChest && HasCallback,
                };

                // 法杖、手雷部分只在 ItemKind 为对应种类时写入；切走后编辑器里的值留在内存里，不写进文件。
                if (IsStaff)
                {
                    item.ItemKind = AddonItemKind.Staff;
                    item.Staff = BuildStaff();
                }

                if (IsGrenade)
                {
                    item.ItemKind = AddonItemKind.Grenade;
                    item.Grenade = BuildGrenade();
                }

                if (IsChest)
                {
                    item.ItemKind = AddonItemKind.Chest;
                    item.Chest = BuildChest();
                }

                if (IsFood)
                {
                    item.ItemKind = AddonItemKind.Food;
                    item.Food = BuildFood();
                }

                return item;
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
                ApplyUse(item.Use);
                ApplyCooking(item.Cooking);
                SelectedItemKind = ItemKindOptions.FirstOrDefault(o => o.Kind == item.ItemKind) ?? ItemKindOptions[0];
                if (item.ItemKind == AddonItemKind.Staff)
                {
                    ApplyStaff(item.Staff);
                }
                else if (item.ItemKind == AddonItemKind.Grenade)
                {
                    ApplyGrenade(item.Grenade);
                }
                else if (item.ItemKind == AddonItemKind.Chest)
                {
                    ApplyChest(item.Chest);
                }
                else if (item.ItemKind == AddonItemKind.Food)
                {
                    ApplyFood(item.Food);
                }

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
            // 已删的标志不读进来，存盘时也就丢掉了。
            if (flag.Length == 0 || string.Equals(flag, "OTHER", StringComparison.OrdinalIgnoreCase) || AddonRemovedCategories.Reasons.ContainsKey(flag))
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

    /// <summary>芯片的改动和分类一样：通知撤消。用户动了这一组，就丢掉它认不出的旧值（错误提示让用户重选）。</summary>
    private void WatchChips(IEnumerable<AddonFlagOption> options, string property, List<string> unknown)
    {
        foreach (AddonFlagOption option in options)
        {
            option.PropertyChanged += (_, _) =>
            {
                if (suspend == 0)
                {
                    unknown.Clear();
                }

                OnPropertyChanged(property);
            };
        }
    }

    private static bool IsWhole(string? text) => TryInt(text, out int value) && value >= 0;

    /// <summary>食物效果的强度：-100 到 100 的整数。</summary>
    private static bool IsLevel(string? text) => TryInt(text, out int value) && value >= -100 && value <= 100;

    private static string WholeNumberError(string? text) => IsWhole(text) ? string.Empty : "Write a whole number, 0 or more.";

    /// <summary>空串（没用）或整数（可负）都不算错。</summary>
    private static string SignedNumberError(string? text) =>
        Trim(text).Length == 0 || TryInt(text, out _) ? string.Empty : "Write a whole number (it can be negative).";

    /// <summary>非负的有限小数，如 3、2.5。</summary>
    private static bool TryMultiplier(string? text, out float value) =>
        float.TryParse(Trim(text), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && value >= 0 && !float.IsInfinity(value);

    private static string UnknownError(IReadOnlyList<string> unknown, string noun) =>
        unknown.Count == 0 ? string.Empty : "'" + unknown[0] + "' isn't a known " + noun + "; pick again.";

    private static IEnumerable<string> SelectedNames(IEnumerable<AddonFlagOption> options) => options.Where(o => o.IsSelected).Select(o => o.Name);

    /// <summary>
    /// 拆 <c>|</c> 连的名字。整串都认得时用 TryParseList；否则逐个拆：认得的进 known，认不出的原文进 unknown。
    /// </summary>
    private static void SplitList(string? text, IReadOnlyList<string> allowed, out List<string> known, out List<string> unknown)
    {
        known = new List<string>();
        unknown = new List<string>();
        string value = text ?? string.Empty;
        if (AddonItemEffects.TryParseList(value, allowed, out string[] names))
        {
            known.AddRange(names);
            return;
        }

        foreach (string part in value.Split('|'))
        {
            string token = part.Trim();
            if (token.Length == 0)
            {
                continue;
            }

            string? match = allowed.FirstOrDefault(name => string.Equals(name, token, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                unknown.Add(token);
            }
            else if (!known.Contains(match))
            {
                known.Add(match);
            }
        }
    }

    /// <summary>把 "HP|MP" 摆到一组芯片上：认得的选中，认不出的存进 unknown。</summary>
    private static void ApplyChips(IReadOnlyList<AddonFlagOption> options, string? text, IReadOnlyList<string> allowed, List<string> unknown)
    {
        SplitList(text, allowed, out List<string> known, out List<string> rest);
        foreach (AddonFlagOption option in options)
        {
            option.IsSelected = known.Contains(option.Name);
        }

        unknown.Clear();
        unknown.AddRange(rest);
    }

    /// <summary>认得的名字按 allowed 的顺序拼；认不出的手写值接在后面，存盘时原样带回去。</summary>
    private static string JoinList(IEnumerable<string> known, IReadOnlyList<string> allowed, IEnumerable<string> unknown) =>
        string.Join("|", new[] { AddonItemEffects.ComposeList(known, allowed) }.Concat(unknown).Where(part => part.Length > 0));

    private string CookingTypeName => SelectedCookingType?.Name ?? unknownCookingType;

    private ItemUseDocument BuildUse() => new ItemUseDocument
    {
        Hp = NullableInt(UseHp),
        MpCrack = NullableInt(UseMpCrack),
        Mp = NullableInt(UseMp),
        Ep = NullableInt(UseEp),
        Cure = JoinList(SelectedNames(CureOptions), StatusNames, unknownCures),
        Apply = JoinList(SelectedNames(CauseOptions), StatusNames, unknownCauses),
        ApplyLevel = TryInt(UseStrength, out int level) && level >= 0 ? level : 1,
        GradeMultiplier = TryMultiplier(UseGradeMultiplier, out float multiplier) ? multiplier : AddonItemEffects.DefaultGradeMultiplier,
    };

    /// <summary>空串是没用，返回 null。</summary>
    private static int? NullableInt(string? text) => TryInt(text, out int value) ? value : (int?)null;

    private ItemCookingDocument BuildCooking()
    {
        if (!IsIngredient)
        {
            return new ItemCookingDocument();
        }

        return new ItemCookingDocument
        {
            Type = CookingTypeName,
            Fullness = TryInt(CookingFullness, out int fullness) ? fullness : 1,
            Effects = AddonItemEffects.ComposeCookingEffects(EffectRows.Select(row =>
                new KeyValuePair<string, int>(row.EffectName, TryInt(row.Power, out int power) && power >= 0 ? power : 0))),
        };
    }

    /// <summary>法杖部分写回文档：每项写成 "Grade 0" 或 "Grade 0 Grade 4"；Look 原样带回。</summary>
    private ItemStaffDocument BuildStaff()
    {
        ItemStaffDocument staff = ItemStaffDocument.CreateDefault();
        staff.Stats.Clear();
        foreach (AddonStaffStatRow row in StaffStats)
        {
            string grade0 = Trim(row.Grade0);
            string grade4 = Trim(row.Grade4);
            staff.Stats[row.Stat.Name] = grade4.Length == 0 ? grade0 : grade0 + " " + grade4;
        }

        staff.Color = Trim(StaffColor);
        staff.HeadX = TryFloat(StaffHeadX, out float headX) ? headX : 0f;
        staff.HeadY = TryFloat(StaffHeadY, out float headY) ? headY : 0f;
        staff.GlowPath = Trim(StaffGlowPath);
        staff.Look = Trim(StaffLook);
        return staff;
    }

    /// <summary>把法杖文档读进字段；文件里没有的属性用游戏默认值。</summary>
    private void ApplyStaff(ItemStaffDocument staff)
    {
        staffFilled = true;
        foreach (AddonStaffStatRow row in StaffStats)
        {
            SetStatRow(row, staff.Stats.TryGetValue(row.Stat.Name, out string? text) ? text : row.Stat.Default);
        }

        StaffColor = staff.Color ?? string.Empty;
        StaffHeadX = FloatText(staff.HeadX);
        StaffHeadY = FloatText(staff.HeadY);
        StaffGlowPath = staff.GlowPath ?? string.Empty;
        StaffLook = staff.Look ?? string.Empty;
    }

    /// <summary>读新文件前清掉法杖字段，免得上一个文件的值留下来。</summary>
    private void ResetStaff()
    {
        staffFilled = false;
        foreach (AddonStaffStatRow row in StaffStats)
        {
            row.Grade0 = string.Empty;
            row.Grade4 = string.Empty;
        }

        StaffColor = string.Empty;
        StaffHeadX = "0";
        StaffHeadY = "0";
        StaffGlowPath = string.Empty;
        StaffLook = string.Empty;
    }

    /// <summary>手雷部分写回文档：类型、伤害、MP 伤害、半径（每项写成 "Grade 0" 或 "Grade 0 Grade 4"）和颜色。</summary>
    private ItemGrenadeDocument BuildGrenade()
    {
        ItemGrenadeDocument grenade = ItemGrenadeDocument.CreateDefault(AddonGrenadeTypes.DefaultType);
        grenade.Type = GrenadeTypeName;
        grenade.Damage = GradeText(GrenadeDamage);
        grenade.MpDamage = GradeText(GrenadeMpDamage);
        grenade.Radius = GradeText(GrenadeRadius);
        grenade.Color = Trim(GrenadeColor);
        return grenade;
    }

    /// <summary>把手雷部分读进字段；类型认不出时手写的名字留在 unknownGrenadeType 里，界面上报错。</summary>
    private void ApplyGrenade(ItemGrenadeDocument grenade)
    {
        grenadeFilled = true;
        string type = grenade.Type ?? string.Empty;
        AddonGrenadeTypeOption? match = GrenadeTypeOptions.FirstOrDefault(o => string.Equals(o.Name, type, StringComparison.Ordinal));
        unknownGrenadeType = match == null ? type : string.Empty;
        SelectedGrenadeType = match;
        SetGradeRow(GrenadeDamage, grenade.Damage);
        SetGradeRow(GrenadeMpDamage, grenade.MpDamage);
        SetGradeRow(GrenadeRadius, grenade.Radius);
        GrenadeColor = grenade.Color ?? string.Empty;
    }

    /// <summary>读新文件前清掉手雷字段，免得上一个文件的值留下来。</summary>
    private void ResetGrenade()
    {
        grenadeFilled = false;
        unknownGrenadeType = string.Empty;
        SelectedGrenadeType = null;
        foreach (AddonGrenadeStatRow row in GrenadeStats)
        {
            row.Grade0 = string.Empty;
            row.Grade4 = string.Empty;
        }

        GrenadeColor = string.Empty;
    }

    /// <summary>读新文件前清掉箱子字段，免得上一个文件的值留下来。</summary>
    private void ResetChest()
    {
        chestFilled = false;
        ChestRare = false;
        ChestColor = string.Empty;
        ChestPrizes.Clear();
    }

    /// <summary>把箱子部分读进字段。</summary>
    private void ApplyChest(ItemChestDocument chest)
    {
        chestFilled = true;
        ChestRare = chest.Rare;
        ChestColor = chest.Color ?? string.Empty;
        ApplyPrizes(chest.Prizes);
    }

    /// <summary>箱子部分写回文档：奖品按 <see cref="AddonChestPrizes"/> 的写法拼；数量和权重写不出来时按 1。</summary>
    private ItemChestDocument BuildChest() => new ItemChestDocument
    {
        Rare = ChestRare,
        Color = Trim(ChestColor),
        Prizes = AddonChestPrizes.Compose(ChestPrizes.Select(row => new AddonChestPrize(
            Trim(row.Item),
            TryInt(row.Count, out int count) ? count : 1,
            row.Grade,
            TryInt(row.Weight, out int weight) ? weight : 1))),
    };

    /// <summary>读新文件前清掉食物字段，免得上一个文件的值留下来。</summary>
    private void ResetFood()
    {
        foodFilled = false;
        FoodFullness = "1";
        FoodDrink = false;
        FoodEdibleInBattle = false;
        FoodRots = false;
        FoodDigestRate = "1";
        FoodEffectRows.Clear();
    }

    /// <summary>把食物部分读进字段。</summary>
    private void ApplyFood(ItemFoodDocument food)
    {
        foodFilled = true;
        FoodFullness = food.Fullness.ToString(CultureInfo.InvariantCulture);
        FoodDrink = food.Drink;
        FoodEdibleInBattle = food.EdibleInBattle;
        FoodRots = food.Rots;
        FoodDigestRate = FloatText(food.DigestRate);
        ApplyFoodEffects(food.Effects);
    }

    /// <summary>食物部分写回文档：效果按 <see cref="AddonFoodEffects"/> 的写法拼；饱腹写不出来时按 1。</summary>
    private ItemFoodDocument BuildFood() => new ItemFoodDocument
    {
        Fullness = TryInt(FoodFullness, out int fullness) ? fullness : 1,
        Effects = AddonFoodEffects.Compose(FoodEffectRows.Select(row =>
            new KeyValuePair<string, int>(row.EffectName, TryInt(row.Power, out int level) ? level : 0))),
        Drink = FoodDrink,
        EdibleInBattle = FoodEdibleInBattle,
        Rots = FoodRots,
        DigestRate = TryFloat(FoodDigestRate, out float rate) ? rate : 1f,
    };

    /// <summary>换类型时伤害、MP 伤害、半径换成这个类型的默认值。</summary>
    private void SetGrenadeNumbers(AddonGrenadeType type)
    {
        SetGradeRow(GrenadeDamage, type.Damage);
        SetGradeRow(GrenadeMpDamage, type.MpDamage);
        SetGradeRow(GrenadeRadius, type.Radius);
    }

    /// <summary>"220 350" 拆成 Grade 0 和 Grade 4；写不出来时原文放进 Grade 0，行上的错误会提示。</summary>
    private static void SetGradeRow(AddonGrenadeStatRow row, string? text)
    {
        string value = text ?? string.Empty;
        if (!AddonGradeValues.TryParse(value.Trim(), out float[] values) || values.Length == 0)
        {
            row.Grade0 = value;
            row.Grade4 = string.Empty;
            return;
        }

        row.Grade0 = FloatText(values[0]);
        row.Grade4 = values.Length > 1 ? FloatText(values[1]) : string.Empty;
    }

    /// <summary>行的两个档位写回文字，如 "220 350"；Grade 4 留空时只写 Grade 0。</summary>
    private static string GradeText(AddonGrenadeStatRow row)
    {
        string grade0 = Trim(row.Grade0);
        string grade4 = Trim(row.Grade4);
        return grade4.Length == 0 ? grade0 : grade0 + " " + grade4;
    }

    /// <summary>"1 1.4" 拆成两个档位；写不出来时按 ×1。</summary>
    private static void SetStatRow(AddonStaffStatRow row, string? text)
    {
        if (!AddonStaffStats.TryParseValue(text ?? string.Empty, out float[] values) || values.Length == 0)
        {
            values = new[] { 1f };
        }

        row.Grade0 = FloatText(values[0]);
        row.Grade4 = values.Length > 1 ? FloatText(values[1]) : string.Empty;
    }

    /// <summary>预览里的一项，如 "Short-range ×1–1.4"；Grade 4 留空时只写 Grade 0。</summary>
    private static string StatPreview(AddonStaffStatRow row) => row.Label + " ×" + GradeRange(Trim(row.Grade0), Trim(row.Grade4));

    /// <summary>两个档位写成 "55–130"；Grade 4 留空时只写 Grade 0。</summary>
    private static string GradeRange(string grade0, string grade4) => grade4.Length == 0 ? grade0 : grade0 + "–" + grade4;

    private static string ColorProblem(string text) => AddonColor.IsValidOptional(text) ? string.Empty : "Use #RRGGBB or #AARRGGBB.";

    /// <summary>颜色写对时的色块；写错或空时为 null。</summary>
    private static Brush? SwatchOf(string text) => AddonColor.TryParse(text, out uint argb)
        ? Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)))
        : null;

    private static bool TryFloat(string? text, out float value) =>
        float.TryParse(Trim(text), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !float.IsNaN(value) && !float.IsInfinity(value);

    private static string FloatText(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private void ApplyUse(ItemUseDocument use)
    {
        UseHp = NumberText(use.Hp);
        UseMpCrack = NumberText(use.MpCrack);
        UseMp = NumberText(use.Mp);
        UseEp = NumberText(use.Ep);
        UseStrength = use.ApplyLevel.ToString(CultureInfo.InvariantCulture);
        UseGradeMultiplier = use.GradeMultiplier.ToString(CultureInfo.InvariantCulture);
        ApplyChips(CureOptions, use.Cure, StatusNames, unknownCures);
        ApplyChips(CauseOptions, use.Apply, StatusNames, unknownCauses);
    }

    private static string NumberText(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private void ApplyCooking(ItemCookingDocument cooking)
    {
        CookingFullness = cooking.Fullness.ToString(CultureInfo.InvariantCulture);
        string type = cooking.Type ?? string.Empty;
        AddonFlagOption? match = CookingTypeOptions.FirstOrDefault(o => string.Equals(o.Name, type, StringComparison.OrdinalIgnoreCase));
        unknownCookingType = match == null ? type : string.Empty;
        SelectedCookingType = match;
        ApplyEffects(cooking.Effects);
    }

    private void ApplyEffects(string? text)
    {
        EffectRows.Clear();
        string value = text ?? string.Empty;
        if (AddonItemEffects.TryParseCookingEffects(value, out KeyValuePair<string, int>[] effects))
        {
            foreach (KeyValuePair<string, int> pair in effects)
            {
                AddEffectRow(pair.Key, pair.Value.ToString(CultureInfo.InvariantCulture));
            }

            return;
        }

        // 格式不对、名字认不出或重复：逐段拆，认不出的名字和写法原样留在行里。
        foreach (string part in value.Split('|'))
        {
            string token = part.Trim();
            if (token.Length == 0)
            {
                continue;
            }

            int colon = token.IndexOf(':');
            string name = colon < 0 ? token : token.Substring(0, colon).Trim();
            string power = colon < 0 ? "0" : token.Substring(colon + 1).Trim();
            AddEffectRow(name, power);
        }
    }

    private void AddEffectRow(string name, string power) => AddRow(new AddonEffectRow(
        CookingEffectOptions.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)), name, power));

    private void AddRow(AddonEffectRow row)
    {
        row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(EffectRows));
        EffectRows.Add(row);
        OnPropertyChanged(nameof(EffectRows));
    }

    /// <summary>奖品文字摆成行。格式不对时逐段拆，写不出来的数字原样留在行里，行上报错。</summary>
    private void ApplyPrizes(string? text)
    {
        ChestPrizes.Clear();
        string value = text ?? string.Empty;
        if (AddonChestPrizes.TryParse(value, out List<AddonChestPrize> prizes, out _))
        {
            foreach (AddonChestPrize prize in prizes)
            {
                AddPrizeRow(prize.Item, prize.Count.ToString(CultureInfo.InvariantCulture), prize.Grade, prize.Weight.ToString(CultureInfo.InvariantCulture));
            }

            return;
        }

        foreach (string part in value.Split('|'))
        {
            string token = part.Trim();
            if (token.Length == 0)
            {
                continue;
            }

            string[] fields = token.Split(':');
            string item = fields[0].Trim();
            string count = fields.Length > 1 ? fields[1].Trim() : "1";
            int grade = fields.Length > 2 && TryInt(fields[2], out int parsedGrade) && parsedGrade >= 0 && parsedGrade <= 4 ? parsedGrade : 0;
            string weight = fields.Length > 3 ? fields[3].Trim() : "1";
            AddPrizeRow(item, count, grade, weight);
        }
    }

    private void AddPrizeRow(string item, string count, int grade, string weight)
    {
        var row = new AddonChestPrizeRow(item, count, grade, weight);
        row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ChestPrizes));
        ChestPrizes.Add(row);
        OnPropertyChanged(nameof(ChestPrizes));
    }

    /// <summary>食物效果文字摆成行，规则同 <see cref="ApplyEffects"/>：认不出的名字和写法原样留在行里。</summary>
    private void ApplyFoodEffects(string? text)
    {
        FoodEffectRows.Clear();
        string value = text ?? string.Empty;
        if (AddonFoodEffects.TryParse(value, out List<KeyValuePair<string, int>> effects, out _))
        {
            foreach (KeyValuePair<string, int> pair in effects)
            {
                AddFoodEffectRow(pair.Key, pair.Value.ToString(CultureInfo.InvariantCulture));
            }

            return;
        }

        foreach (string part in value.Split('|'))
        {
            string token = part.Trim();
            if (token.Length == 0)
            {
                continue;
            }

            int colon = token.IndexOf(':');
            string name = colon < 0 ? token : token.Substring(0, colon).Trim();
            string power = colon < 0 ? "0" : token.Substring(colon + 1).Trim();
            AddFoodEffectRow(name, power);
        }
    }

    private void AddFoodEffectRow(string name, string power) => AddFoodRow(new AddonEffectRow(
        FoodEffectOptions.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)), name, power));

    private void AddFoodRow(AddonEffectRow row)
    {
        row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(FoodEffectRows));
        FoodEffectRows.Add(row);
        OnPropertyChanged(nameof(FoodEffectRows));
    }

    /// <summary>预览里的一个食物效果，如 "Max HP +20"；名字认不出时用写的原文。</summary>
    private static string FoodEffectText(AddonEffectRow row) =>
        (row.Effect?.Label ?? row.UnknownName) + " " + (TryInt(row.Power, out int level) ? level.ToString("+0;-0;0", CultureInfo.InvariantCulture) : row.Power);

    /// <summary>预览里的用途，如 "Restores 18 HP, Cures Poison"；超过 3 条只留前 3 条，后面接 "…"。</summary>
    private string UseSummary
    {
        get
        {
            List<string> parts = UseParts();
            string text = string.Join(", ", parts.Take(3));
            return parts.Count > 3 ? text + "…" : text;
        }
    }

    /// <summary>数字按写的符号说；MP 裂痕的数值不进预览，只说修复。</summary>
    private List<string> UseParts()
    {
        var parts = new List<string>();
        if (TryInt(UseHp, out int hp))
        {
            parts.Add(hp < 0 ? "Takes " + Magnitude(hp) + " HP" : "Restores " + Magnitude(hp) + " HP");
        }

        if (TryInt(UseMpCrack, out _))
        {
            parts.Add("Repairs MP cracks");
        }

        if (TryInt(UseMp, out int mp))
        {
            parts.Add(mp < 0 ? "Drains " + Magnitude(mp) + " MP" : "Restores " + Magnitude(mp) + " MP");
        }

        if (TryInt(UseEp, out int ep))
        {
            parts.Add(ep < 0 ? "Lowers EP by " + Magnitude(ep) : "Raises EP by " + Magnitude(ep));
        }

        parts.AddRange(CureOptions.Where(o => o.IsSelected).Select(o => "Cures " + o.Label));
        parts.AddRange(unknownCures.Select(name => "Cures " + name));
        parts.AddRange(CauseOptions.Where(o => o.IsSelected).Select(o => "Causes " + o.Label));
        parts.AddRange(unknownCauses.Select(name => "Causes " + name));
        return parts;
    }

    /// <summary>去掉符号后的数字串；int.MinValue 也不溢出。</summary>
    private static string Magnitude(int value) => value.ToString(CultureInfo.InvariantCulture).TrimStart('-');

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
            or nameof(IsSkill) or nameof(IsFacet) or nameof(KindLabel) or nameof(NameLabel) or nameof(IconHint) or nameof(GameIconKind) or nameof(OwnerLabel)
            or nameof(FilePath) or nameof(OwnerNote) or nameof(IsIngredient) or nameof(ShowUseStrength)
            or nameof(IsStaff) or nameof(IsPlainItem) or nameof(ShowCode) or nameof(StaffColorSwatch) or nameof(StaffGlowFill) or nameof(StaffGlowShape) or nameof(StaffGlowScale)
            or nameof(StaffLookThumbnail) or nameof(HasStaffLookThumbnail) or nameof(IsGrenade) or nameof(GrenadeColorSwatch)
            or nameof(IsChest) or nameof(IsFood) or nameof(ShowStackLimit) or nameof(ShowIconAndColor) or nameof(ShowIcon) or nameof(ImageCatalog) or nameof(EdibleInBattleEnabled)
            or nameof(ChestColorSwatch);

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
            nameof(UseHpError), nameof(UseMpCrackError), nameof(UseMpError), nameof(UseEpError), nameof(UseStrengthError), nameof(UseGradeMultiplierError),
            nameof(ShowUseStrength), nameof(CureError), nameof(CauseError),
            nameof(IsIngredient), nameof(CookingTypeError), nameof(CookingFullnessError), nameof(CookingEffectsError),
            nameof(StaffColorSwatch), nameof(StaffGlowFill), nameof(StaffColorError), nameof(HeadError), nameof(GlowError), nameof(StaffGlowShape), nameof(StaffGlowScale),
            nameof(StaffLookError), nameof(StaffLookResolved), nameof(StaffLookThumbnail), nameof(HasStaffLookThumbnail),
            nameof(GrenadeTypeError), nameof(GrenadeColorError), nameof(GrenadeColorSwatch),
            nameof(ChestColorError), nameof(ChestColorSwatch), nameof(ChestPrizesError), nameof(FoodFullnessError), nameof(FoodDigestRateError), nameof(FoodEffectsError),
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
