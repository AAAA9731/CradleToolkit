using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CradleLoader.AI.Authoring;
using CradleToolkit.AI.BehaviorEditor;
using CradleToolkit.Map.Editor.Elements;
using CradleToolkit.Res;
using CradleToolkit.Tools.MapAssetExtractor;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.AI.Npc.Editor;

/// <summary>An item in the character combo box: Reference is the value written to CharacterResource; shows the short name and Reference.</summary>
public sealed class CnpcCharacterOption
{
    public CnpcCharacterOption(string reference, string displayName)
    {
        Reference = reference;
        DisplayName = displayName;
    }

    public string Reference { get; }

    public string DisplayName { get; }

    /// <summary>This is what the text box shows after an item is chosen in the editable combo box.</summary>
    public override string ToString() => Reference;
}

/// <summary>An item in the HitType combo box: value and a one-line description.</summary>
public sealed class CnpcHitTypeOption
{
    public CnpcHitTypeOption(string value, string description)
    {
        Value = value;
        Description = description;
    }

    public string Value { get; }

    public string Description { get; }
}

/// <summary>
/// Data for the .cnpc form: fields ↔ <see cref="CnpcDocument"/>. Invalid values in text boxes (Id, numbers) are not written to the document, which keeps the last valid values, and errors show in the UI;
/// saving is refused while these fields are still invalid (<see cref="SaveProblem"/>), so old values are not saved silently.
/// Character and behavior lists and the top preview are computed here; things that touch VS, such as opening files and hooking events, are done by the control (<see cref="CnpcEditorControl"/>).
/// </summary>
public sealed partial class CnpcEditorViewModel : ObservableObject
{
    // Changes to these fields count as an edit (pushed to the undo stack, marked dirty); other properties (errors, preview) are derived and do not trigger recomputation.
    private static readonly HashSet<string> EditedProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(Id), nameof(CharacterResource), nameof(InitialPose), nameof(WidthText), nameof(HeightText),
        nameof(MaxHpText), nameof(MaxMpText), nameof(HitType), nameof(Faction), nameof(DefaultBehavior),
    };

    // Ids the game already uses besides Id (see the CradleLoader docs); they cannot be used.
    private static readonly string[] ReservedIds = { "custom.basic", "citycaster.default", "citycaster.td", "shadow.noel" };

    private static readonly IReadOnlyList<CnpcHitTypeOption> hitTypeOptions = new[]
    {
        new CnpcHitTypeOption("None", "Not hit by any attack."),
        new CnpcHitTypeOption("Player", "Hit by the player's attacks."),
        new CnpcHitTypeOption("Enemy", "Hit by enemy attacks."),
    };

    private static readonly IReadOnlyList<string> factionOptions = new[] { "neutral", "player", "enemy" };

    private CnpcDocument document = new CnpcDocument(); // The committed document: used by undo, saving and preview
    private CradleResourceIndex index; // Resource index of the project holding this .cnpc; replaced on rename or project change
    private readonly CaiProjectBehaviors behaviors = new CaiProjectBehaviors();
    private string filePath = string.Empty;
    private bool attached; // True while the editor is shown; only then is the resource index's Changed subscribed
    private System.Windows.Threading.Dispatcher? uiDispatcher; // UI thread recorded at Attach; Changed comes back here to refresh
    private int suspend; // Suspended while reading the file, undoing or refreshing lists: property changes then do not count as edits

    // Lists: character combo box, pose combo box, behavior combo box.
    private IReadOnlyList<CnpcCharacterOption> characterOptions = Array.Empty<CnpcCharacterOption>();
    private IReadOnlyList<CaiBehaviorOption> behaviorOptions = Array.Empty<CaiBehaviorOption>();
    private IReadOnlyList<string> poseOptions = Array.Empty<string>();
    private string pxlsKey = string.Empty; // path|modification time from the last pose read; not reread when unchanged
    private string poseNote = string.Empty; // Note under the pose: why poses cannot be listed
    private ImageSource? previewImage;
    private string previewKey = string.Empty; // path|pose|modification time of the last preview render
    private string previewMessage = string.Empty;

    // Undo/redo: each step is the XML text of the whole document; consecutive typing merges into one step.
    private const int MaxUndoSteps = 200;
    private readonly List<string> undoStack = new List<string>();
    private readonly List<string> redoStack = new List<string>();
    private string current = string.Empty; // Snapshot of the current state
    private string saved = string.Empty; // Snapshot at the last read or save
    private string? lastProperty; // Property of the last recorded change
    private DateTime lastChange;

    // Text in the text boxes (matching CnpcDocument fields; numbers are text so invalid input can still be fixed in the box).
    [ObservableProperty] private string id = string.Empty;
    [ObservableProperty] private string characterResource = string.Empty;
    [ObservableProperty] private string initialPose = "stand";
    [ObservableProperty] private string widthText = "0.5";
    [ObservableProperty] private string heightText = "1";
    [ObservableProperty] private string maxHpText = "100";
    [ObservableProperty] private string maxMpText = "100";
    [ObservableProperty] private string hitType = "None";
    [ObservableProperty] private string faction = string.Empty; // Empty string means Faction is not written
    [ObservableProperty] private string defaultBehavior = string.Empty; // Empty string means DefaultBehavior is not written
    [ObservableProperty] private bool isDirty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    private bool isReadOnly;

    [ObservableProperty] private string statusMessage = string.Empty;

    public CnpcEditorViewModel()
    {
#pragma warning disable VSTHRD010 // An empty path returns an empty index without touching the project; no UI thread check needed during construction
        index = CradleResourceIndex.ForFile(string.Empty);
#pragma warning restore VSTHRD010
        PropertyChanged += OnAnyPropertyChanged;
    }

    public string FilePath => filePath;

    public bool IsEditable => !IsReadOnly;

    public bool CanUndo => undoStack.Count > 0 && !IsReadOnly;

    public bool CanRedo => redoStack.Count > 0 && !IsReadOnly;

    /// <summary>Character combo box list: accessible static fields of type PxlsCharacterHandle in the project whose declaring type has [CLResourceFolder].</summary>
    public IReadOnlyList<CnpcCharacterOption> CharacterOptions => characterOptions;

    /// <summary>Behavior combo box list: behavior ids of the project's .cai files plus built-in behaviors.</summary>
    public IReadOnlyList<CaiBehaviorOption> BehaviorOptions => behaviorOptions;

    /// <summary>Pose combo box list: pose names in the character's .pxls; empty when unreadable.</summary>
    public IReadOnlyList<string> PoseOptions => poseOptions;

    public IReadOnlyList<CnpcHitTypeOption> HitTypeOptions => hitTypeOptions;

    public IReadOnlyList<string> FactionOptions => factionOptions;

    // ---- Errors and hints under fields (empty string means none) ----

    public string IdError => IdProblem(Id);

    public string CharacterError => CharacterProblem(Trim(CharacterResource));

    public string PoseError => ValidatorProblem("CNPC0005", d => d.InitialPose = Trim(InitialPose)) ?? string.Empty;

    /// <summary>The pose is not in the character file: a warning that does not block saving.</summary>
    public string PoseWarning
    {
        get
        {
            string pose = Trim(InitialPose);
            return pose.Length > 0 && poseOptions.Count > 0 && !poseOptions.Contains(pose, StringComparer.Ordinal)
                ? "This pose isn't in the character file."
                : string.Empty;
        }
    }

    /// <summary>Why poses cannot be listed (.pxls not found, unreadable, etc.), or an empty string.</summary>
    public string PoseNote => poseNote;

    public string WidthError => TryTiles(WidthText, out _) ? string.Empty : "Width must be a positive number of tiles.";

    public string HeightError => TryTiles(HeightText, out _) ? string.Empty : "Height must be a positive number of tiles.";

    public string MaxHpError => TryInt(MaxHpText, out int hp) && hp > 0 ? string.Empty : "MaxHp must be a positive whole number.";

    public string MaxMpError => TryInt(MaxMpText, out int mp) && mp >= 0 ? string.Empty : "MaxMp must be a whole number, 0 or more.";

    /// <summary>The default behavior id is found neither in the project nor built-in: a hint that does not block saving.</summary>
    public string BehaviorWarning
    {
        get
        {
            string id = Trim(DefaultBehavior);
            return id.Length > 0 && behaviors.Resolve(id) == null
                ? "No .cai in this project defines this behavior id (it may come from another mod)."
                : string.Empty;
        }
    }

    /// <summary>Reason saving is blocked when a field is invalid (Id or a number); empty string otherwise.</summary>
    public string SaveProblem
    {
        get
        {
            var bad = new List<string>();
            if (IdError.Length > 0) bad.Add("Id");
            if (WidthError.Length > 0) bad.Add("Width");
            if (HeightError.Length > 0) bad.Add("Height");
            if (MaxHpError.Length > 0) bad.Add("MaxHp");
            if (MaxMpError.Length > 0) bad.Add("MaxMp");
            return bad.Count == 0 ? string.Empty : "Fix " + string.Join(", ", bad) + " first.";
        }
    }

    // ---- Top preview ----

    public ImageSource? PreviewImage => previewImage;

    public bool HasPreviewImage => previewImage != null;

    /// <summary>Reason written when there is no image ("Choose a character to see it here." etc.).</summary>
    public string PreviewMessage => previewMessage;

    /// <summary>Summary title: the Id (No id yet when not filled in). Uses the committed document, so it matches what is saved.</summary>
    public string PreviewTitle => string.IsNullOrEmpty(document.Id) ? "No id yet" : document.Id;

    /// <summary>Second line of the summary: HitType, faction, HP and MP, size.</summary>
    public string PreviewDetails => string.Join("  ·  ",
        document.HitType,
        string.IsNullOrEmpty(document.Faction) ? "no faction" : document.Faction,
        "HP " + document.MaxHp.ToString(CultureInfo.InvariantCulture) + " · MP " + document.MaxMp.ToString(CultureInfo.InvariantCulture),
        Fmt(document.Width) + " × " + Fmt(document.Height) + " tiles");

    // ---- Reading and saving ----

    /// <summary>
    /// Open (<paramref name="isReload"/> false, VS opening the file for the first time): if unreadable, switches to read-only and shows the reason.
    /// Reload (true, the file was changed outside): parses into a local first; if unreadable, rethrows the exception as is and leaves the editor contents untouched.
    /// </summary>
    public void LoadFromFile(string path, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (isReload)
        {
            CnpcDocument fresh = ReadDocument(path);
            IsReadOnly = false;
            StatusMessage = string.Empty;
            Show(fresh);
            return;
        }

        SetPath(path);
        CnpcDocument loaded;
        try
        {
            loaded = ReadDocument(path);
            IsReadOnly = false;
            StatusMessage = string.Empty;
        }
        // IO errors (locked, no permission) are handled like format errors: switch to read-only and put the reason in StatusMessage.
        catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException)
        {
            loaded = new CnpcDocument();
            IsReadOnly = true;
            StatusMessage = ex.Message;
        }

        Show(loaded);
    }

    public void SaveToFile(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (IsReadOnly)
        {
            return;
        }

        SafeFile.WriteAllText(path, CnpcXml.Serialize(document));
        saved = current;
        IsDirty = false;
    }

    /// <summary>After the path changed (Save As, rename): swaps the resource index and the project's behavior table, and relists.</summary>
    public void SetPath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        filePath = path ?? string.Empty;
        CradleResourceIndex next = CradleResourceIndex.ForFile(filePath);
        SubscribeResources(false);
        index = next;
        SubscribeResources(attached);
        behaviors.Locate(filePath);
        OnPropertyChanged(nameof(FilePath));
        RefreshLists();
    }

    /// <summary>Called when the editor is shown: subscribes to the resource list so combo boxes and preview follow when a character's .cs is added, removed or changed.</summary>
    public void Attach()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        uiDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        attached = true;
        SubscribeResources(true);
        RefreshLists();
    }

    /// <summary>Called when the editor closes: unsubscribes. The resource index is a static object cached per project; without unsubscribing, closed editors would stay in memory.</summary>
    public void Detach()
    {
        attached = false;
        SubscribeResources(false);
    }

    /// <summary>Relists characters and behaviors and refreshes derived hints and preview. Records no undo and does not count as a change.</summary>
    public void RefreshLists()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        suspend++;
        try
        {
            characterOptions = index.All
                .Where(IsCharacterField)
                .OrderBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(d => new CnpcCharacterOption(d.Reference, d.DisplayName))
                .ToList();
            behaviors.Refresh();
            behaviorOptions = behaviors.Options(string.Empty);
            RaiseOptionsChanged(nameof(CharacterOptions), nameof(BehaviorOptions));
        }
        finally
        {
            suspend--;
        }

        RefreshAll();
    }

    // ---- Undo, redo ----

    /// <summary>Undoes one step: the current state goes to the redo stack and the snapshot on top of the undo stack is restored.</summary>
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

    /// <summary>Redoes one step, symmetric to <see cref="Undo"/>.</summary>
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

    // ---- Internal ----

    private static CnpcDocument ReadDocument(string path)
    {
        // File missing (new) or empty: start from a blank document.
        if (!File.Exists(path))
        {
            return new CnpcDocument();
        }

        string text = File.ReadAllText(path, Encoding.UTF8);
        return string.IsNullOrWhiteSpace(text) ? new CnpcDocument() : CnpcXml.Parse(text);
    }

    // Apply the loaded document to the fields and make it the undo starting point. Not recorded when read-only.
    private void Show(CnpcDocument loaded)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        document = loaded;
        suspend++;
        try
        {
            ApplyFields(loaded);
        }
        finally
        {
            suspend--;
        }

        undoStack.Clear();
        redoStack.Clear();
        lastProperty = null;
        current = saved = CnpcXml.Serialize(document);
        IsDirty = false;
        RefreshLists();
    }

    private void Restore(string text)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        document = CnpcXml.Parse(text);
        suspend++;
        try
        {
            ApplyFields(document);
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

    private void ApplyFields(CnpcDocument d)
    {
        Id = d.Id;
        CharacterResource = d.CharacterResource;
        InitialPose = d.InitialPose;
        WidthText = d.Width.ToString("0.###", CultureInfo.InvariantCulture);
        HeightText = d.Height.ToString("0.###", CultureInfo.InvariantCulture);
        MaxHpText = d.MaxHp.ToString(CultureInfo.InvariantCulture);
        MaxMpText = d.MaxMp.ToString(CultureInfo.InvariantCulture);
        HitType = d.HitType;
        Faction = d.Faction ?? string.Empty;
        DefaultBehavior = d.DefaultBehavior ?? string.Empty;
    }

    // Write the valid field values into the document; invalid ones (Id, numbers) keep the document's previous values.
    private void CommitFields()
    {
        if (IdError.Length == 0) document.Id = Id;
        document.CharacterResource = Trim(CharacterResource);
        document.InitialPose = Trim(InitialPose);
        if (TryTiles(WidthText, out float width)) document.Width = width;
        if (TryTiles(HeightText, out float height)) document.Height = height;
        if (TryInt(MaxHpText, out int hp) && hp > 0) document.MaxHp = hp;
        if (TryInt(MaxMpText, out int mp) && mp >= 0) document.MaxMp = mp;
        document.HitType = HitType ?? "None";
        document.Faction = OptionalText(Faction);
        document.DefaultBehavior = OptionalText(DefaultBehavior);
    }

    private string Snapshot() => CnpcXml.Serialize(document);

    private void OnAnyPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        string? property = args.PropertyName;
        if (suspend > 0 || IsReadOnly || property == null || !EditedProperties.Contains(property))
        {
            return;
        }

        CommitFields();
        string now = Snapshot();
        if (now != current)
        {
            // Consecutive changes to the same property within one second (typing) merge into one undo step instead of pushing a new one.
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
        RefreshAll();
    }

    // Derived hints and preview refresh together; the amount is small, so tracking each dependency is not needed.
    private void RefreshAll()
    {
        RefreshPreview();
        foreach (string property in new[]
        {
            nameof(IdError), nameof(CharacterError), nameof(PoseError), nameof(PoseWarning), nameof(PoseNote), nameof(PoseOptions),
            nameof(WidthError), nameof(HeightError), nameof(MaxHpError), nameof(MaxMpError), nameof(BehaviorWarning), nameof(SaveProblem),
            nameof(PreviewImage), nameof(HasPreviewImage), nameof(PreviewMessage), nameof(PreviewTitle), nameof(PreviewDetails),
            nameof(CanUndo), nameof(CanRedo),
        })
        {
            OnPropertyChanged(property);
        }
    }

    // Find the character's .pxls, read pose names, draw the preview. Uses the cache when path and modification time are unchanged.
    private void RefreshPreview()
    {
        string character = Trim(CharacterResource);
        string note = string.Empty;
        string? path = null;
        ResourceFieldDeclaration? field = character.Length == 0 ? null : index.Find(character);
        if (character.Length == 0)
        {
            note = "Choose a character to see it here.";
        }
        else if (field == null || !IsCharacterField(field))
        {
            note = "Fix the character field to see it here.";
        }
        else
        {
            string? root = index.RootDirectory;
            if (root == null)
            {
                note = "This file isn't inside a project folder, so there's no Res folder to load the character from.";
            }
            else
            {
                string folder = field.Folder.Replace('/', '\\');
                path = ModElementPreview.ResolvePxls(Path.Combine(root, "Res", folder), field.ResourcePath);
                if (path == null)
                {
                    note = "No " + field.ResourcePath + ".pxls in Res\\" + folder + ". Add it with a .cres file (kind Pxls).";
                }
            }
        }

        // Pose list
        if (path == null)
        {
            pxlsKey = string.Empty;
            SetPoses(Array.Empty<string>());
            poseNote = note;
        }
        else
        {
            string key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks.ToString(CultureInfo.InvariantCulture);
            if (key != pxlsKey)
            {
                pxlsKey = key;
                SetPoses(ReadPoses(path, out string? readError));
                poseNote = readError ?? string.Empty;
            }
        }

        // Preview image
        string pose = Trim(InitialPose);
        string previewKeyNow = path != null && pose.Length > 0 ? path + "|" + pose + "|" + pxlsKey : string.Empty;
        if (previewKeyNow != previewKey)
        {
            previewKey = previewKeyNow;
            previewImage = previewKeyNow.Length == 0 ? null : ModElementPreview.RenderPose(path!, pose);
        }

        if (path == null)
        {
            previewMessage = note;
        }
        else if (pose.Length == 0)
        {
            previewMessage = "Set an initial pose to see it here.";
        }
        else if (previewImage == null)
        {
            previewMessage = poseOptions.Count > 0 && !poseOptions.Contains(pose, StringComparer.Ordinal)
                ? "This pose isn't in the character file."
                : "Couldn't draw this pose.";
        }
        else
        {
            previewMessage = string.Empty;
        }
    }

    private void SetPoses(IReadOnlyList<string> poses)
    {
        if (poseOptions.SequenceEqual(poses, StringComparer.Ordinal))
        {
            return;
        }

        poseOptions = poses;
        RaiseOptionsChanged(nameof(PoseOptions));
    }

    /// <summary>
    /// Notifies combo boxes that their option lists changed. When an editable ComboBox gets a new ItemsSource and its text matched an item in the old list, it immediately writes the bound Text as an empty string
    /// (tested with genharness combotext: object items always clear with a new list; string items clear when the new list lacks the old value). Unchecked, the box shows empty, and changing any field afterwards
    /// would commit empty character, pose and behavior to the document. So recording is suspended during the swap and the three texts are put back afterwards.
    /// </summary>
    private void RaiseOptionsChanged(params string[] optionProperties)
    {
        string character = CharacterResource;
        string pose = InitialPose;
        string behavior = DefaultBehavior;
        suspend++;
        try
        {
            foreach (string property in optionProperties)
            {
                OnPropertyChanged(property);
            }

            CharacterResource = character;
            InitialPose = pose;
            DefaultBehavior = behavior;
        }
        finally
        {
            suspend--;
        }
    }

    private static IReadOnlyList<string> ReadPoses(string path, out string? error)
    {
        error = null;
        try
        {
            return PxlFile.Parse(File.ReadAllBytes(path)).Poses.Select(p => p.Title).ToList();
        }
        catch (Exception ex)
        {
            error = "Couldn't read the poses in " + Path.GetFileName(path) + ": " + ex.Message;
            return Array.Empty<string>();
        }
    }

    // Character field checks; order and wording follow CradleCnpcGenerator (CNPC1001-1004).
    private string CharacterProblem(string reference)
    {
        string? format = ValidatorProblem("CNPC0004", d => d.CharacterResource = reference);
        if (format != null)
        {
            return "CNPC0004: " + format;
        }

        ResourceFieldDeclaration? field = index.Find(reference);
        if (field == null) return "CNPC1001: CharacterResource '" + reference + "' was not found in this project.";
        if (!field.DeclaringTypeHasFolderAttribute) return "CNPC1002: CharacterResource must belong to a type marked [CLResourceFolder].";
        if (!field.IsStatic || !field.IsAccessible) return "CNPC1003: CharacterResource must be an accessible static field.";
        if (!field.IsTypeNamed("PxlsCharacterHandle")) return "CNPC1004: CharacterResource must be PxlsCharacterHandle, not '" + field.SimpleTypeName + "'.";
        return string.Empty;
    }

    private static bool IsCharacterField(ResourceFieldDeclaration d) =>
        d.IsTypeNamed("PxlsCharacterHandle") && d.DeclaringTypeHasFolderAttribute && d.IsStatic && d.IsAccessible;

    private static string IdProblem(string text)
    {
        if (text.Length == 0) return "Id is required.";
        string? format = ValidatorProblem("CNPC0003", d => d.Id = text);
        if (format != null) return format;
        return Array.IndexOf(ReservedIds, text) >= 0 ? text + " is reserved by the game. Pick another id." : string.Empty;
    }

    // Check one field with the rules of CnpcXml.Validate: only the entry with the given code counts, with other fields first filled with valid values.
    private static string? ValidatorProblem(string code, Action<CnpcDocument> set)
    {
        var probe = new CnpcDocument { Id = "ok", CharacterResource = "A.B", InitialPose = "stand" };
        set(probe);
        foreach (CnpcDiagnostic diagnostic in CnpcXml.Validate(probe))
        {
            if (diagnostic.Code == code) return diagnostic.Message;
        }

        return null;
    }

    private static bool TryTiles(string? text, out float value)
    {
        value = 0f;
        return float.TryParse(Trim(text), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f;
    }

    private static bool TryInt(string? text, out int value)
        => int.TryParse(Trim(text), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static string Trim(string? value) => (value ?? string.Empty).Trim();

    private static string? OptionalText(string? value)
    {
        string text = Trim(value);
        return text.Length == 0 ? null : text;
    }

    private static string Fmt(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    // Resource index subscription: Changed fires on a thread pool thread and is only queued to the UI thread for refresh.
    private void SubscribeResources(bool on)
    {
        index.Changed -= ResourcesChanged;
        if (on)
        {
            index.Changed += ResourcesChanged;
        }
    }

    private void ResourcesChanged(object? sender, EventArgs e)
    {
#pragma warning disable VSTHRD001, VSTHRD110 // Only queued, result not awaited; Dispatcher instead of JoinableTaskFactory so it also runs in offline regression (no VS)
        uiDispatcher?.BeginInvoke(new Action(RefreshLists));
#pragma warning restore VSTHRD001, VSTHRD110
    }
}
