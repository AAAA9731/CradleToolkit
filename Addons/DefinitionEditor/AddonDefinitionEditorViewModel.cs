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
/// Editor shared by .citem/.cplugin/.cskill: fields ↔ definition document; the hints under each field and the preview at the top are computed here.
/// Work that touches VS, such as opening files and jumping to callbacks, is done by the control (<see cref="AddonDefinitionEditorControl"/>).
/// </summary>
public sealed partial class AddonDefinitionEditorViewModel : ObservableObject
{
    // Changes to these properties do not count as edits.
    private static readonly HashSet<string> Untracked = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IsDirty), nameof(StatusMessage), nameof(IsReadOnly), nameof(IsEditable),
        nameof(OwnerItems), nameof(SelectedOwner), nameof(CanUndo), nameof(CanRedo),
        nameof(IsRecordingTrigger), nameof(TriggerBoxText), nameof(ShowAdvancedStaffStats),
    };

    private ClangKeyCatalog? texts; // set once the file path is known
    private CradleResourceCatalog? images;
    private bool imageCatalogWatched; // true while the editor is shown; only then is images.Changed subscribed
    private System.Windows.Threading.Dispatcher? uiDispatcher; // UI thread captured in AttachImageCatalog; images.Changed comes back here to refresh
    private string filePath = string.Empty;
    private int suspend;
    // Trigger key recording state, not stored in the document: keys pressed this time (in order), keys still held, and the last recording error.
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
    [ObservableProperty] private string triggerKey = string.Empty; // trigger key notation, such as ba+z or Ctrl+G; empty means a passive skill.
    [ObservableProperty] private bool isRecordingTrigger;
    [ObservableProperty] private bool hasCallback;
    [ObservableProperty] private bool isDirty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    private bool isReadOnly;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private IReadOnlyList<AddonProjectItem> ownerItems = Array.Empty<AddonProjectItem>();
    [ObservableProperty] private AddonProjectItem? selectedOwner;
    // Use amounts; empty means unused. HP, MP crack, MP and EP can be negative.
    [ObservableProperty] private string useHp = string.Empty;
    [ObservableProperty] private string useMpCrack = string.Empty;
    [ObservableProperty] private string useMp = string.Empty;
    [ObservableProperty] private string useEp = string.Empty;
    [ObservableProperty] private string useStrength = "1";
    [ObservableProperty] private string useGradeMultiplier = "3";
    [ObservableProperty] private AddonFlagOption? selectedCookingType; // when null, an unrecognized hand-written type is in unknownCookingType.
    [ObservableProperty] private string cookingFullness = "1";

    // Item kind; Staff shows the staff card, and Grenade, Chest and Food show their cards.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStaff), nameof(IsGrenade), nameof(IsChest), nameof(IsFood), nameof(IsPlainItem), nameof(ShowCode),
        nameof(ShowStackLimit), nameof(ShowIconAndColor), nameof(ShowIcon), nameof(KindLabel), nameof(IconHint), nameof(GameIconKind), nameof(CallbackName))]
    private AddonItemKindOption? selectedItemKind;

    // Staff values, orb and look image. Look is a Res image id; empty uses the default staff image.
    [ObservableProperty] private string staffColor = string.Empty;
    [ObservableProperty] private string staffHeadX = "0";
    [ObservableProperty] private string staffHeadY = "0";
    [ObservableProperty] private string staffGlowPath = string.Empty;
    [ObservableProperty] private bool showAdvancedStaffStats;
    [ObservableProperty] private string staffLook = string.Empty;

    // Whether the staff part has been filled: cleared to false when an item file is read; the first time Staff is chosen it is filled with the default staff.
    private bool staffFilled;

    // Grenade type and color. When the type is not recognized, SelectedGrenadeType is null and the hand-written type name is in unknownGrenadeType.
    [ObservableProperty] private AddonGrenadeTypeOption? selectedGrenadeType;
    [ObservableProperty] private string grenadeColor = string.Empty;

    // Whether the grenade part has been filled: cleared to false when an item file is read; the first time Grenade is chosen it is filled with the default grenade.
    private bool grenadeFilled;
    private string unknownGrenadeType = string.Empty;

    // Chest switches and color (empty is the default color); prize rows are in ChestPrizes.
    [ObservableProperty] private bool chestRare;
    [ObservableProperty] private string chestColor = string.Empty;

    // Whether the chest part has been filled: cleared to false when an item file is read; the first time Chest is chosen it is filled with defaults.
    private bool chestFilled;

    // Food fullness, drink, edible in battle, spoils, digestion speed; effect rows are in FoodEffectRows.
    [ObservableProperty] private string foodFullness = "1";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KindLabel), nameof(EdibleInBattleEnabled))]
    private bool foodDrink;
    [ObservableProperty] private bool foodEdibleInBattle;
    [ObservableProperty] private bool foodRots;
    [ObservableProperty] private string foodDigestRate = "1";

    // Whether the food part has been filled: same as staffs; the first time Food is chosen it is filled with defaults.
    private bool foodFilled;

    /// <summary>The unrecognized part of the categories (hand-written or misspelled), written back unchanged on save.</summary>
    private readonly List<string> unknownCategories = new List<string>();

    // Unrecognized hand-written values in uses and ingredients: written back unchanged on save and reported as errors in the UI.
    private readonly List<string> unknownCures = new List<string>();
    private readonly List<string> unknownCauses = new List<string>();
    private string unknownCookingType = string.Empty;

    // Undo/redo: each step is the XML text of the whole document; consecutive typing merges into one step.
    private const int MaxUndoSteps = 200;
    private readonly List<string> undoStack = new List<string>();
    private readonly List<string> redoStack = new List<string>();
    private string current = string.Empty; // snapshot of the current state
    private string saved = string.Empty; // snapshot from the last load or save
    private string? lastProperty; // property of the last recorded change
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

    /// <summary>The item kind is staff.</summary>
    public bool IsStaff => IsItem && SelectedItemKind?.Kind == AddonItemKind.Staff;

    /// <summary>The item kind is grenade.</summary>
    public bool IsGrenade => IsItem && SelectedItemKind?.Kind == AddonItemKind.Grenade;

    /// <summary>The item kind is chest.</summary>
    public bool IsChest => IsItem && SelectedItemKind?.Kind == AddonItemKind.Chest;

    /// <summary>The item kind is food.</summary>
    public bool IsFood => IsItem && SelectedItemKind?.Kind == AddonItemKind.Food;

    /// <summary>Plain item: shows categories, uses and ingredients. Staffs, grenades, chests and food do not show them.</summary>
    public bool IsPlainItem => IsItem && !IsStaff && !IsGrenade && !IsChest && !IsFood;

    /// <summary>Staffs and chests have no OnUse, so the code card is hidden; grenades use OnExplode and food uses OnEat, so it is shown for them.</summary>
    public bool ShowCode => !IsStaff && !IsChest;

    /// <summary>Chests always stack to 1, so the stack limit is hidden.</summary>
    public bool ShowStackLimit => !IsChest;

    /// <summary>Chests do not show the icon or item color (the chest color is in the chest card).</summary>
    public bool ShowIconAndColor => !IsChest;

    /// <summary>Whether the icon row is shown: items (except chests), plugins and skills have an icon.</summary>
    public bool ShowIcon => IsFacet || ShowIconAndColor;

    /// <summary>Drinks can be drunk in battle anyway, so "Edible in battle" cannot be changed while "Drink" is checked.</summary>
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

    // At runtime, items and skill books take their image by MTR.AItemIcon index (a skill's icon is drawn on its skill book), and plugins by enhancer_icon frame name; for a Res image id the runtime also puts the image into the icon atlas (see AddonIcons).
    public string IconHint => Kind switch
    {
        AddonDocumentKind.Item when IsStaff => "Choose a Res image or import a PNG (it is copied to Res\\Icons), or pick one of the game's icons with Game icon… (or type its number). Leave empty to use the game's staff icon.",
        AddonDocumentKind.Item => "Choose a Res image or import a PNG (it is copied to Res\\Icons), or pick one of the game's icons with Game icon… (or type its number). Leave empty to use the icon of the first category.",
        AddonDocumentKind.Plugin => "Choose a Res image or import a PNG (it is copied to Res\\Icons), or pick one of the game's icons with Game icon… (or type its frame name). Leave empty for the default.",
        _ => "Choose a Res image or import a PNG (it is copied to Res\\Icons), or pick one of the game's icons with Game icon… (or type its number). Shown on the skill book and as the skill's picture in the Skills menu. Leave empty for the default book icon.",
    };

    /// <summary>Kind of "vanilla icon" in the icon picker: plugins use enhancer frame names (Enhancer); items and skills use item icon indices (Item).</summary>
    public string GameIconKind => IsPlugin ? "Enhancer" : "Item";

    private CradleImageResource? IconResource => images == null ? null : AddonIcons.Find(images, Icon);

    /// <summary>The line under the field when Icon is a Res image: where the image is.</summary>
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

    /// <summary>Res image catalog, bound to the icon picker's Catalog. Bindings need a public property and CradleResourceCatalog is internal, so it is declared as object; the value is still the catalog.</summary>
    public object? ImageCatalog => images;

    /// <summary>Called when the editor is shown: subscribes to the image catalog so icon and staff look thumbnails refresh right after an image is imported or a .cs file changes.</summary>
    public void AttachImageCatalog()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        uiDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        imageCatalogWatched = true;
        SubscribeImages(true);
        RefreshImagePreviews();
    }

    /// <summary>Called when the editor closes: unsubscribes. The catalog is a static per-project cache; without unsubscribing, closed editors stay in memory.</summary>
    public void DetachImageCatalog()
    {
        imageCatalogWatched = false;
        SubscribeImages(false);
    }

    // Unsubscribe before subscribing so repeated calls leave only one subscription.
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

    // The catalog's Changed fires on a thread-pool thread; refresh back on the UI thread. An exception here would take down all of VS, so only queue, nothing else.
    private void ImagesChanged(object? sender, EventArgs e)
    {
#pragma warning disable VSTHRD001, VSTHRD110 // only queues, does not wait; uses Dispatcher instead of JoinableTaskFactory so it also runs in offline regression (no VS)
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

    /// <summary>Quality dropdown for chest prizes: 0 to 4.</summary>
    public IReadOnlyList<int> ChestGrades { get; } = new[] { 0, 1, 2, 3, 4 };

    public ObservableCollection<AddonEffectRow> EffectRows { get; } = new ObservableCollection<AddonEffectRow>();

    public ObservableCollection<AddonEffectRow> FoodEffectRows { get; } = new ObservableCollection<AddonEffectRow>();

    /// <summary>Chest prize rows, one prize per row.</summary>
    public ObservableCollection<AddonChestPrizeRow> ChestPrizes { get; } = new ObservableCollection<AddonChestPrizeRow>();

    public IReadOnlyList<AddonUnlockOption> UnlockOptions => AddonUnlockOption.All;

    public IReadOnlyList<AddonTabOption> TabOptions => AddonTabOption.All;

    public IReadOnlyList<AddonItemKindOption> ItemKindOptions => AddonItemKindOption.All;

    public IReadOnlyList<AddonGrenadeTypeOption> GrenadeTypeOptions => AddonGrenadeTypeOption.All;

    /// <summary>The 14 rows of the staff attribute table: the first 9 are main attributes, the last 5 are under "Show advanced attributes".</summary>
    public IReadOnlyList<AddonStaffStatRow> StaffStats { get; } = AddonStaffStatRow.CreateAll();

    public IReadOnlyList<AddonStaffStatRow> MainStaffStats { get; }

    public IReadOnlyList<AddonStaffStatRow> AdvancedStaffStats { get; }

    /// <summary>The three grenade value rows: damage, MP damage, radius (cannot be 0).</summary>
    public AddonGrenadeStatRow GrenadeDamage { get; } = new AddonGrenadeStatRow("Damage", notZero: false);

    public AddonGrenadeStatRow GrenadeMpDamage { get; } = new AddonGrenadeStatRow("MP damage", notZero: false);

    public AddonGrenadeStatRow GrenadeRadius { get; } = new AddonGrenadeStatRow("Radius (tiles)", notZero: true);

    // Assigned in the constructor: field initializers cannot reference the three instance properties above; the list must stay the same object, or the UI rebuilds these three rows on every change.
    public IReadOnlyList<AddonGrenadeStatRow> GrenadeStats { get; }

    public bool HasTrigger => IsSkill && Trim(TriggerKey).Length > 0;

    /// <summary>Display form of the combination, such as ↓ + Z or Ctrl + G.</summary>
    public string TriggerText => HasTrigger ? AddonSkillKeys.Display(Trim(TriggerKey)) : string.Empty;

    /// <summary>Text in the trigger key box: the keys pressed so far while recording, otherwise the current trigger key.</summary>
    public string TriggerBoxText => IsRecordingTrigger
        ? (pressedKeys.Count == 0 ? "Press the keys…" : string.Join(" + ", pressedKeys.Select(AddonKeyRecorder.Label)) + " …")
        : (HasTrigger ? TriggerText : "None (click to record keys)");

    /// <summary>Message when the recorded combination cannot be used or the notation in the file is wrong; empty when there is no problem.</summary>
    public string TriggerError => recordProblem.Length > 0 ? recordProblem
        : HasTrigger && !AddonSkillKeys.IsValidOptional(Trim(TriggerKey))
            ? "\"" + Trim(TriggerKey) + "\" isn't a valid trigger. Click the box and press the keys again."
        : string.Empty;

    /// <summary>Hint about keys that clash with the game (when there is a trigger key and its notation is valid).</summary>
    public string TriggerOverlap => HasTrigger && TriggerError.Length == 0 ? AddonGameKeys.Overlaps(Trim(TriggerKey)) : string.Empty;

    /// <summary>Description under the trigger key box: recording, has a trigger key, or passive.</summary>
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

    /// <summary>Clicking the trigger key box starts recording; the key is set once all held keys are released (see <see cref="RecordKey"/>).</summary>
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

    /// <summary>A key pressed or released while recording; pressing the same key again has no effect.</summary>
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

    /// <summary>Sets the notation once all keys are released; if the combination cannot be used, keeps the old trigger key and shows the error.</summary>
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

    /// <summary>Cancels recording (Esc, focus lost); the trigger key is unchanged.</summary>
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

    /// <summary>Clears the trigger key, making the skill passive.</summary>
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

    /// <summary>All Res images matching the name in Icon (different namespaces may share a name).</summary>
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

    /// <summary>Orb preview color: when the color is empty, uses the default staff's color.</summary>
    public Brush? StaffGlowFill => SwatchOf(Trim(StaffColor).Length == 0 ? AddonStaffStats.DefaultColor : StaffColor);

    /// <summary>Head position: both boxes must be numbers (may be negative).</summary>
    public string HeadError => TryFloat(StaffHeadX, out _) && TryFloat(StaffHeadY, out _) ? string.Empty : "Write a number.";

    /// <summary>Message when the orb path is wrong; an empty path is valid and means the game's default round orb.</summary>
    public string GlowError => AddonStaffStats.TryParseGlowPath(Trim(StaffGlowPath), out string error) ? string.Empty : error;

    /// <summary>Orb shape preview: an empty path draws a circle of radius 11 (the vanilla orb size); a wrong path draws nothing.</summary>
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

    /// <summary>Orb preview zoom: 5 when the shape's farthest point is within 10 of the center, otherwise scaled so the farthest point is 50 from the center to fit the 120 preview box. 5 for an empty shape.</summary>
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

    /// <summary>Strength is shown only when a Causes chip is selected.</summary>
    public bool ShowUseStrength => CauseOptions.Any(option => option.IsSelected);

    public string UseStrengthError => ShowUseStrength ? WholeNumberError(UseStrength) : string.Empty;

    public string UseGradeMultiplierError => TryMultiplier(UseGradeMultiplier, out _) ? string.Empty : "Write a number, 0 or more.";

    public string CureError => UnknownError(unknownCures, "status");

    public string CauseError => UnknownError(unknownCauses, "status");

    /// <summary>Amount and effects are shown only when there is an ingredient type (including unrecognized hand-written values).</summary>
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

    /// <summary>Problem in the effect rows that blocks saving: a duplicate effect or a non-integer power; empty when there is none.</summary>
    private string EffectsProblem => EffectRows.Select(row => row.EffectName).Distinct(StringComparer.Ordinal).Count() != EffectRows.Count
        ? "Each effect only once."
        : EffectRows.Any(row => !IsWhole(row.Power)) ? "Write a whole number, 0 or more." : string.Empty;

    private CradleImageResource? StaffLookResource => images == null ? null : AddonIcons.Find(images, StaffLook);

    /// <summary>All Res images matching the name in Look (different namespaces may share a name).</summary>
    private IReadOnlyList<CradleImageResource> StaffLookMatches => images == null ? Array.Empty<CradleImageResource>() : AddonIcons.Matches(images, StaffLook);

    /// <summary>Why Look cannot be used: image not found, several images with the same name, or the image size is not the staff template size; an empty Look is not an error.</summary>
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

    /// <summary>The line under the staff fields when Look is a Res image: where the image is.</summary>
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

    /// <summary>The selected type, or the hand-written original text when not recognized.</summary>
    private string GrenadeTypeName => SelectedGrenadeType?.Name ?? unknownGrenadeType;

    /// <summary>Type name in the preview: the selected type's label, or the hand-written original text when not recognized.</summary>
    private string GrenadeTypeLabel => SelectedGrenadeType?.Label ?? unknownGrenadeType;

    /// <summary>Message when the grenade type (a hand-written value read from the file) is not recognized; picking a type again fixes it.</summary>
    public string GrenadeTypeError => SelectedGrenadeType == null && unknownGrenadeType.Length > 0
        ? "'" + unknownGrenadeType + "' isn't a known grenade type; pick again."
        : string.Empty;

    public string GrenadeColorError => ColorProblem(GrenadeColor);

    public Brush? GrenadeColorSwatch => SwatchOf(GrenadeColor);

    /// <summary>Message when the chest color is wrong; empty is the default color.</summary>
    public string ChestColorError => ColorProblem(ChestColor);

    /// <summary>Chest color swatch: when the color is empty, draws the default chest color.</summary>
    public Brush? ChestColorSwatch => SwatchOf(Trim(ChestColor).Length == 0 ? AddonChestPrizes.DefaultColor : ChestColor);

    /// <summary>Message when the chest has no prizes; empty when it has prizes.</summary>
    public string ChestPrizesError => ChestPrizes.Count == 0 ? "A chest needs at least one prize." : string.Empty;

    /// <summary>Fullness is an integer from 1 to <see cref="AddonFoodEffects.MaxFullness"/>.</summary>
    public string FoodFullnessError => TryInt(FoodFullness, out int value) && value >= 1 && value <= AddonFoodEffects.MaxFullness
        ? string.Empty
        : $"Write a whole number from 1 to {AddonFoodEffects.MaxFullness}.";

    /// <summary>Digestion speed is a number greater than 0.</summary>
    public string FoodDigestRateError => TryFloat(FoodDigestRate, out float rate) && rate > 0f ? string.Empty : "Write a number above 0.";

    /// <summary>Problem in the effect rows that blocks saving: an unrecognized name, a duplicate effect, or a strength that is not an integer from -100 to 100; empty when there is none.</summary>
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

    /// <summary>Some number is invalid and saving will be blocked: returns the reason to show the user; empty when there is no problem.</summary>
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

                // Staffs, grenades, chests and food do not show uses and ingredients, so numbers in those two sections do not block saving.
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

                // Invalid ingredient numbers and effects also block saving; unrecognized hand-written values do not and are saved unchanged.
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

    /// <summary>Problem in the staff that blocks saving: attribute numbers, head position, orb path, look image; empty when there is none.</summary>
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

    /// <summary>Problem in the grenade that blocks saving: type, values, color; empty when there is none.</summary>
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

    /// <summary>Problem in the chest that blocks saving: no prizes, a bad prize row, a wrong color; empty when there is none.</summary>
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

    /// <summary>Problem in the food that blocks saving: fullness, effects, digestion speed; empty when there is none.</summary>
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

    /// <summary>The referenced item is not found in the project: it may be defined by another mod, so this is only a hint, not an error.</summary>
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
    /// Reads the file. When <paramref name="isReload"/> is false (first open), an unreadable file makes the editor read-only and the reason goes into StatusMessage;
    /// when true (reload after an external change), the exception is rethrown as is, leaving the editor content, undo stack and dirty flag untouched;
    /// CradleDocumentPane.ReloadFromDisk then reports it and keeps the editor's version (otherwise unsaved edits would be lost and the editor would become read-only and unsaveable).
    /// </summary>
    public void LoadFromFile(string path, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        AddonDocumentKind kind = AddonDocumentFiles.TryKindOf(path, out AddonDocumentKind k)
            ? k
            : throw new AddonFormatException("Unsupported Addons file extension '" + Path.GetExtension(path) + "'.");

        // Parse into locals first and touch the editor state only on success (Reset* also comes after this).
        AddonDefinitionDocument? document = null;
        string readError = string.Empty;
        try
        {
            string xml = File.Exists(path) ? File.ReadAllText(path) : AddonDocumentFiles.ToXml(AddonDocumentFiles.Template(kind));
            document = AddonDocumentFiles.Parse(kind, xml);
        }
        // IO errors (file locked, no permission) are handled like format errors: on first open the editor becomes read-only and the reason goes into StatusMessage.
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
            // The loaded content is the start of undo history; read-only files are not recorded.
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

    /// <summary>Undoes one step: the current state goes onto the redo stack and the top undo snapshot is restored.</summary>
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

    /// <summary>Redoes one step; the mirror of <see cref="Undo"/>.</summary>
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

    /// <summary>Reads a snapshot text back into the fields; not recorded for undo; the dirty flag compares with the saved snapshot.</summary>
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

    /// <summary>After the path changes (Save As, rename), finds the .clang and Res image catalog again.</summary>
    public void SetPath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        filePath = path ?? string.Empty;
        texts = ClangKeyCatalog.ForCuiFile(filePath);
        // The catalog changed: unsubscribe from the old one; subscribe to the new one if the editor is shown.
        SubscribeImages(false);
        images = AddonIcons.CatalogFor(filePath);
        SubscribeImages(imageCatalogWatched);
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(CallbackFileName));
        OnPropertyChanged(nameof(ImageCatalog));
        RefreshImagePreviews();
    }

    /// <summary>Rescans the project's .citem files for the owning item choice. Not recorded for undo and not counted as an edit.</summary>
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
            // When the list is replaced, the ComboBox first sets the selection to null; such changes while suspended are not written back to ItemId.
            OwnerItems = items;
            SelectedOwner = items.FirstOrDefault(o => string.Equals(o.Id, current, StringComparison.Ordinal));
        }
        finally
        {
            suspend--;
        }

        RefreshAll();
    }

    /// <summary>Callback switch: the "Add" button turns it on, × turns it off; code in the callback file is left alone.</summary>
    public void SetCallback(bool value)
    {
        if (IsEditable)
        {
            HasCallback = value;
        }
    }

    /// <summary>Adds an effect row: the first effect not yet used, power 0.</summary>
    public void AddEffect()
    {
        AddonFlagOption? unused = CookingEffectOptions.FirstOrDefault(option => !EffectRows.Any(row => row.Effect == option));
        AddRow(new AddonEffectRow(unused ?? CookingEffectOptions[0], string.Empty, "0"));
    }

    /// <summary>Removes an effect row.</summary>
    public void RemoveEffect(AddonEffectRow row)
    {
        if (EffectRows.Remove(row))
        {
            OnPropertyChanged(nameof(EffectRows));
        }
    }

    /// <summary>Adds a food effect row: the first effect not yet used, strength 0.</summary>
    public void AddFoodEffect()
    {
        AddonFlagOption? unused = FoodEffectOptions.FirstOrDefault(option => !FoodEffectRows.Any(row => row.Effect == option));
        AddFoodRow(new AddonEffectRow(unused ?? FoodEffectOptions[0], string.Empty, "0"));
    }

    /// <summary>Removes a food effect row.</summary>
    public void RemoveFoodEffect(AddonEffectRow row)
    {
        if (FoodEffectRows.Remove(row))
        {
            OnPropertyChanged(nameof(FoodEffectRows));
        }
    }

    /// <summary>Adds a prize row: item empty, count 1, quality 0, weight 1.</summary>
    public void AddChestPrize() => AddPrizeRow(string.Empty, "1", 0, "1");

    /// <summary>Removes a prize row.</summary>
    public void RemoveChestPrize(AddonChestPrizeRow row)
    {
        if (ChestPrizes.Remove(row))
        {
            OnPropertyChanged(nameof(ChestPrizes));
        }
    }

    partial void OnSelectedItemKindChanged(AddonItemKindOption? value)
    {
        // First time Staff, Grenade, Chest or Food is chosen and that part has not been filled: fill the defaults first. Done inside suspend so it is one undo step with the kind change.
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
        // Type change: the three values switch to this type's defaults. Done inside suspend so it is one undo step with the type change.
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
        // The user picked a type again, so the unrecognized old value is dropped.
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
                    // Chests do not show the icon and color, so they are not written to the document.
                    Icon = IsChest ? string.Empty : Trim(Icon),
                    Color = IsChest ? string.Empty : Trim(Color),
                    Price = TryInt(Price, out int priceValue) ? priceValue : 0,
                    // Chests always stack to 1.
                    StackLimit = IsChest ? 1 : TryInt(StackLimit, out int stackValue) ? stackValue : 1,
                    Category = CategoryText(),
                    Use = BuildUse(),
                    Cooking = BuildCooking(),
                    // Staffs are never used and chests have no code, so OnUse is not written to the document.
                    HasCallback = !IsStaff && !IsChest && HasCallback,
                };

                // The staff and grenade parts are written only when ItemKind is that kind; after switching away, the editor keeps the values in memory but does not write them to the file.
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
                    // Saved unchanged even if the notation is wrong; generation reports the error.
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
                // Stop recording before taking the notation from the file.
                CancelRecording();
                recordProblem = string.Empty;
                TriggerKey = skill.TriggerKey ?? string.Empty;
                break;
        }
    }

    /// <summary>Parses the way vanilla <c>NelItem.calcCateg</c> does: enum names joined by |, case-insensitive here; OTHER or empty means no category.</summary>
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
            // Removed flags are not read, so they are dropped on save.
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

    /// <summary>Chip changes notify undo like categories do. Once the user touches this group, its unrecognized old values are dropped (the error message asks the user to pick again).</summary>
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

    /// <summary>Food effect strength: an integer from -100 to 100.</summary>
    private static bool IsLevel(string? text) => TryInt(text, out int value) && value >= -100 && value <= 100;

    private static string WholeNumberError(string? text) => IsWhole(text) ? string.Empty : "Write a whole number, 0 or more.";

    /// <summary>Empty (unused) or an integer (may be negative) is valid.</summary>
    private static string SignedNumberError(string? text) =>
        Trim(text).Length == 0 || TryInt(text, out _) ? string.Empty : "Write a whole number (it can be negative).";

    /// <summary>A non-negative finite decimal, such as 3 or 2.5.</summary>
    private static bool TryMultiplier(string? text, out float value) =>
        float.TryParse(Trim(text), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && value >= 0 && !float.IsInfinity(value);

    private static string UnknownError(IReadOnlyList<string> unknown, string noun) =>
        unknown.Count == 0 ? string.Empty : "'" + unknown[0] + "' isn't a known " + noun + "; pick again.";

    private static IEnumerable<string> SelectedNames(IEnumerable<AddonFlagOption> options) => options.Where(o => o.IsSelected).Select(o => o.Name);

    /// <summary>
    /// Splits names joined by <c>|</c>. When the whole string is recognized, uses TryParseList; otherwise splits one by one: recognized names go into known, unrecognized original text into unknown.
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

    /// <summary>Applies "HP|MP" to a group of chips: recognized names are selected, unrecognized ones are kept in unknown.</summary>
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

    /// <summary>Joins recognized names in the order of allowed; unrecognized hand-written values are appended and written back unchanged on save.</summary>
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

    /// <summary>Empty means unused and returns null.</summary>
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

    /// <summary>Writes the staff part back to the document: each value as "Grade 0" or "Grade 0 Grade 4"; Look is written back unchanged.</summary>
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

    /// <summary>Reads the staff document into the fields; attributes missing from the file use the game defaults.</summary>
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

    /// <summary>Clears the staff fields before reading a new file so values from the previous file do not remain.</summary>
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

    /// <summary>Writes the grenade part back to the document: type, damage, MP damage, radius (each as "Grade 0" or "Grade 0 Grade 4") and color.</summary>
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

    /// <summary>Reads the grenade part into the fields; when the type is not recognized, the hand-written name stays in unknownGrenadeType and the UI reports an error.</summary>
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

    /// <summary>Clears the grenade fields before reading a new file so values from the previous file do not remain.</summary>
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

    /// <summary>Clears the chest fields before reading a new file so values from the previous file do not remain.</summary>
    private void ResetChest()
    {
        chestFilled = false;
        ChestRare = false;
        ChestColor = string.Empty;
        ChestPrizes.Clear();
    }

    /// <summary>Reads the chest part into the fields.</summary>
    private void ApplyChest(ItemChestDocument chest)
    {
        chestFilled = true;
        ChestRare = chest.Rare;
        ChestColor = chest.Color ?? string.Empty;
        ApplyPrizes(chest.Prizes);
    }

    /// <summary>Writes the chest part back to the document: prizes joined in <see cref="AddonChestPrizes"/> notation; count and weight fall back to 1 when they cannot be written.</summary>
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

    /// <summary>Clears the food fields before reading a new file so values from the previous file do not remain.</summary>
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

    /// <summary>Reads the food part into the fields.</summary>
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

    /// <summary>Writes the food part back to the document: effects joined in <see cref="AddonFoodEffects"/> notation; fullness falls back to 1 when it cannot be written.</summary>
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

    /// <summary>On type change, damage, MP damage and radius switch to this type's defaults.</summary>
    private void SetGrenadeNumbers(AddonGrenadeType type)
    {
        SetGradeRow(GrenadeDamage, type.Damage);
        SetGradeRow(GrenadeMpDamage, type.MpDamage);
        SetGradeRow(GrenadeRadius, type.Radius);
    }

    /// <summary>Splits "220 350" into Grade 0 and Grade 4; when it cannot be parsed, the original text goes into Grade 0 and the row's error reports it.</summary>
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

    /// <summary>Writes the row's two grades back as text, such as "220 350"; only Grade 0 when Grade 4 is empty.</summary>
    private static string GradeText(AddonGrenadeStatRow row)
    {
        string grade0 = Trim(row.Grade0);
        string grade4 = Trim(row.Grade4);
        return grade4.Length == 0 ? grade0 : grade0 + " " + grade4;
    }

    /// <summary>Splits "1 1.4" into two grades; falls back to ×1 when it cannot be parsed.</summary>
    private static void SetStatRow(AddonStaffStatRow row, string? text)
    {
        if (!AddonStaffStats.TryParseValue(text ?? string.Empty, out float[] values) || values.Length == 0)
        {
            values = new[] { 1f };
        }

        row.Grade0 = FloatText(values[0]);
        row.Grade4 = values.Length > 1 ? FloatText(values[1]) : string.Empty;
    }

    /// <summary>One entry in the preview, such as "Short-range ×1–1.4"; only Grade 0 when Grade 4 is empty.</summary>
    private static string StatPreview(AddonStaffStatRow row) => row.Label + " ×" + GradeRange(Trim(row.Grade0), Trim(row.Grade4));

    /// <summary>Writes two grades as "55–130"; only Grade 0 when Grade 4 is empty.</summary>
    private static string GradeRange(string grade0, string grade4) => grade4.Length == 0 ? grade0 : grade0 + "–" + grade4;

    private static string ColorProblem(string text) => AddonColor.IsValidOptional(text) ? string.Empty : "Use #RRGGBB or #AARRGGBB.";

    /// <summary>Color swatch when the color is valid; null when it is wrong or empty.</summary>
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

        // Bad format, unrecognized or duplicate name: split segment by segment; unrecognized names and notation stay in the row unchanged.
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

    /// <summary>Lays out the prize text as rows. On a bad format, splits segment by segment; numbers that cannot be parsed stay in the row unchanged and the row reports an error.</summary>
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

    /// <summary>Lays out the food effect text as rows, same rules as <see cref="ApplyEffects"/>: unrecognized names and notation stay in the row unchanged.</summary>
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

    /// <summary>One food effect in the preview, such as "Max HP +20"; uses the written text when the name is not recognized.</summary>
    private static string FoodEffectText(AddonEffectRow row) =>
        (row.Effect?.Label ?? row.UnknownName) + " " + (TryInt(row.Power, out int level) ? level.ToString("+0;-0;0", CultureInfo.InvariantCulture) : row.Power);

    /// <summary>Uses in the preview, such as "Restores 18 HP, Cures Poison"; keeps only the first 3 when there are more, followed by "…".</summary>
    private string UseSummary
    {
        get
        {
            List<string> parts = UseParts();
            string text = string.Join(", ", parts.Take(3));
            return parts.Count > 3 ? text + "…" : text;
        }
    }

    /// <summary>Describes the number with the sign as written; the MP crack amount is not in the preview, which only says it repairs.</summary>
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

    /// <summary>The number without its sign; does not overflow for int.MinValue.</summary>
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
                // Changes to the same property within one second (typing) merge into one undo step instead of pushing again.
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

    /// <summary>Derived hints refresh together with the preview; the amount is small, so dependencies are not tracked one by one.</summary>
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
