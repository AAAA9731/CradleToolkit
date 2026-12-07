using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CradleLoader.Magic.Authoring;
using CradleToolkit.Addons.DefinitionEditor;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.Cui.CuiVisualEditor;
using CradleToolkit.Magic.Generation;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Magic.DefinitionEditor;

/// <summary>One row of custom static properties in the right column.</summary>
public partial class MagicPropertyRowViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsName))]
    private string name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsValue))]
    private string value = "0";

    private MagicPropertyType type = MagicPropertyType.Int;

    /// <summary>
    /// Changing the type resets Value for the new type: keeping text from the old type would only leave a broken cell.
    /// Value is written before Type is notified, so undo gets only one extra step.
    /// </summary>
    public MagicPropertyType Type
    {
        get => type;
        set
        {
            if (type == value)
            {
                return;
            }

            type = value;
            Value = MagicPropertyValue.DefaultText(value);
            OnPropertyChanged(nameof(Type));
            OnPropertyChanged(nameof(NeedsValue));
        }
    }

    /// <summary>The name becomes the property name in generated code, so it must be a valid C# identifier.</summary>
    public bool NeedsName => !MagicIdentifier.IsValidName(Name);

    public bool NeedsValue => !MagicCustomPropertyRules.IsValidValue(Type, Value);

    public IReadOnlyList<MagicPropertyType> TypeChoices { get; } = new[]
    {
        MagicPropertyType.Int,
        MagicPropertyType.Float,
        MagicPropertyType.Bool,
        MagicPropertyType.String,
    };
}

/// <summary>
/// Data model of the <c>.cmagic</c> definition editor: fields ↔ definition document; the errors and hints under each field and the preview at the top are computed here.
/// Things that need VS, such as opening files and jumping to RunAsync, are done by the control (<see cref="CmagicEditorControl"/>).
/// Numeric fields keep the text being edited and are parsed when writing the document; invalid fields are only marked red, and saving is blocked by <see cref="SaveProblem"/>.
/// </summary>
public partial class CmagicEditorViewModel : ObservableObject
{
    private static readonly string WholeError = Strings.Magic_WriteAWholeNumber0Or;
    private static readonly string NumberError = Strings.Magic_WriteANumber0OrMore;
    private static readonly string RatioError = Strings.Magic_WriteANumberFrom0To;
    private const float FramesPerSecond = 60f;
    private const int MaxUndoSteps = 200;

    // Changes to these properties don't count as edits and don't go into undo.
    private static readonly HashSet<string> Untracked = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IsDirty), nameof(StatusMessage), nameof(IsReadOnly), nameof(IsEditable),
        nameof(FilePath), nameof(ClassName), nameof(CodeFileName),
    };

    private ClangKeyCatalog? texts; // set once the file path is known
    private CradleResourceCatalog? images;
    private string filePath = string.Empty;
    private int suspend;

    // Undo/redo: each step is the whole document's XML text; consecutive edits of the same property within one second merge into one step.
    private readonly List<string> undoStack = new List<string>();
    private readonly List<string> redoStack = new List<string>();
    private string current = string.Empty; // snapshot of the current state
    private string saved = string.Empty; // snapshot at last load or save
    private string? lastProperty; // property of the last recorded edit; edits with null are not merged
    private DateTime lastChange;

    [ObservableProperty] private string id = string.Empty;
    [ObservableProperty] private string name = string.Empty;
    [ObservableProperty] private string description = string.Empty;
    [ObservableProperty] private string icon = string.Empty;

    // Numeric fields store the text being edited; parsing and validation are in the ...Error properties.
    [ObservableProperty] private string mpCost = "0";
    [ObservableProperty] private string castTime = "0";
    [ObservableProperty] private string prepareTime = "0";
    [ObservableProperty] private string mpCrystalizeRatio = "0";
    [ObservableProperty] private string neutralCrystalizeRatio = "0";
    [ObservableProperty] private string manaDrainLock = "0";
    [ObservableProperty] private string projectilePower = "0";
    [ObservableProperty] private string shotgunRatio = "0";
    [ObservableProperty] private string superArmorTiredTime = "0";

    [ObservableProperty] private bool isDirty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    private bool isReadOnly;

    /// <summary>Top banner: has content only when the file cannot be read.</summary>
    [ObservableProperty] private string statusMessage = string.Empty;

    public CmagicEditorViewModel()
    {
        PropertyChanged += OnAnyPropertyChanged;
        Properties.CollectionChanged += (_, _) => TrackChange(null);
    }

    public string FilePath => filePath;

    public bool IsEditable => !IsReadOnly;

    /// <summary>File base name, also the generated class name.</summary>
    public string ClassName => MagicFileGroup.ClassNameOf(filePath);

    /// <summary>Code file name, such as <c>Fireball.cmagic.cs</c>.</summary>
    public string CodeFileName => Path.GetFileName(MagicFileGroup.CodeBehindPathOf(filePath));

    public ObservableCollection<MagicPropertyRowViewModel> Properties { get; } = new ObservableCollection<MagicPropertyRowViewModel>();

    // ==================== Name, icon ====================

    /// <summary>The Id goes into the registry and determines the numeric Id assigned in saves, so it must be a dotted name with at least two parts.</summary>
    public string IdError => MagicIdentifier.IsValidMagicId(Trim(Id))
        ? string.Empty
        : Strings.Magic_UseAtLeastTwoDotSeparated;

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

    /// <summary>All images in Res matching the name in Icon (different namespaces can have the same name).</summary>
    private IReadOnlyList<CradleImageResource> IconMatches =>
        images == null ? Array.Empty<CradleImageResource>() : AddonIcons.Matches(images, Icon);

    private CradleImageResource? IconResource => images == null ? null : AddonIcons.Find(images, Icon);

    public string IconError
    {
        get
        {
            IReadOnlyList<CradleImageResource> matches = IconMatches;
            if (matches.Count > 1)
            {
                return Strings.Magic_SeveralResImagesAreCalledThis + string.Join(Strings.Magic_Symbol2, matches.Select(image => image.Reference)) + Strings.Magic_WriteTheFullName;
            }

            return Trim(Icon).Length > 0 && matches.Count == 0 ? Strings.Magic_NoResImageHasThisId : string.Empty;
        }
    }

    /// <summary>When Icon is a Res image, the line under the field: where the image is.</summary>
    public string IconResolved
    {
        get
        {
            CradleImageResource? image = IconResource;
            return image == null ? string.Empty : Strings.Magic_ResImage + image.DisplayName + Strings.Magic_Symbol3 + image.Detail;
        }
    }

    public ImageSource? IconThumbnail => IconResource?.FullImage;

    public bool HasIconThumbnail => IconThumbnail != null;

    // ==================== Numbers ====================

    public string MpCostError => TryWhole(MpCost, out _) ? string.Empty : WholeError;

    public string ProjectilePowerError => TryWhole(ProjectilePower, out _) ? string.Empty : WholeError;

    public string CastTimeError => TryNumber(CastTime, out _) ? string.Empty : NumberError;

    public string PrepareTimeError => TryNumber(PrepareTime, out _) ? string.Empty : NumberError;

    public string ManaDrainLockError => TryNumber(ManaDrainLock, out _) ? string.Empty : NumberError;

    public string ShotgunRatioError => TryNumber(ShotgunRatio, out _) ? string.Empty : NumberError;

    public string SuperArmorTiredTimeError => TryNumber(SuperArmorTiredTime, out _) ? string.Empty : NumberError;

    public string MpCrystalizeRatioError => TryRatio(MpCrystalizeRatio, out _) ? string.Empty : RatioError;

    public string NeutralCrystalizeRatioError => TryRatio(NeutralCrystalizeRatio, out _) ? string.Empty : RatioError;

    /// <summary>When readable, the conversion under the field: frames and seconds.</summary>
    public string CastTimeHint => TryNumber(CastTime, out float frames)
        ? MagicPropertyValue.FormatFloat(frames) + Strings.Magic_Frames + Seconds(frames) + Strings.Magic_S
        : string.Empty;

    private bool HasNumberError => new[]
    {
        MpCostError, CastTimeError, PrepareTimeError, MpCrystalizeRatioError, NeutralCrystalizeRatioError,
        ManaDrainLockError, ProjectilePowerError, ShotgunRatioError, SuperArmorTiredTimeError,
    }.Any(error => error.Length > 0);

    // ==================== Custom properties ====================

    /// <summary>
    /// Grid errors: invalid identifier, duplicate name, name matching a generated member or the class name, value not matching the type. Empty string when there are no problems.
    /// Each kind lists only the rows with problems.
    /// </summary>
    public string CustomPropertiesError
    {
        get
        {
            // Rules are shared with the generator (MagicCustomPropertyRules); this only groups problems into text by kind.
            List<MagicPropertyIssue> issues = CustomPropertyIssues();
            var parts = new List<string>();

            List<string> invalidNames = LabelsOf(issues, MagicPropertyIssueKind.InvalidName);
            if (invalidNames.Count > 0)
            {
                parts.Add(Strings.Magic_NamesMustBeCIdentifiers + string.Join(Strings.Magic_Symbol2, invalidNames) + Strings.Magic_Symbol);
            }

            List<string> duplicates = LabelsOf(issues, MagicPropertyIssueKind.DuplicateName);
            if (duplicates.Count > 0)
            {
                parts.Add(Strings.Magic_NamesMustBeUnique + string.Join(Strings.Magic_Symbol2, duplicates) + Strings.Magic_Symbol);
            }

            List<string> reserved = LabelsOf(issues, MagicPropertyIssueKind.ReservedName);
            if (reserved.Count > 0)
            {
                parts.Add(Strings.Magic_NamesAlreadyUsedByTheGenerated + string.Join(Strings.Magic_Symbol2, reserved) + Strings.Magic_Symbol);
            }

            List<string> mismatched = LabelsOf(issues, MagicPropertyIssueKind.ValueMismatch);
            if (mismatched.Count > 0)
            {
                parts.Add(Strings.Magic_ValuesDonTMatchTheirType + string.Join(Strings.Magic_Symbol2, mismatched) + Strings.Magic_Symbol);
            }

            return string.Join("  ", parts);
        }
    }

    private List<MagicPropertyIssue> CustomPropertyIssues()
    {
        var rows = Properties
            .Select(row => new MagicCustomProperty
            {
                Name = row.Name ?? string.Empty,
                Type = row.Type,
                Value = row.Value ?? string.Empty,
            })
            .ToList();
        return MagicCustomPropertyRules.Check(rows, ClassName);
    }

    private List<string> LabelsOf(List<MagicPropertyIssue> issues, MagicPropertyIssueKind kind) =>
        issues.Where(issue => issue.Kind == kind)
            .Select(issue => RowLabel(Properties[issue.Index]))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Note under the grid; the class name comes from the file name.</summary>
    public string CustomPropertiesHint =>
        Strings.Magic_StaticValuesYourCodeReadsAs + ClassNameForText + Strings.Magic_NameLike + ClassNameForText
        + Strings.Magic_DamageRowOrderIsTheOrder;

    // ==================== Code ====================

    public string CodeHint =>
        Strings.Magic_RunAsyncRunsOncePerCastThe
        + Strings.Magic_PlayersLearnTheMagicWhenYour + ClassNameForText + Strings.Magic_Id;

    // ==================== Preview ====================

    /// <summary>Title: the name (the looked-up text for &amp;&amp;key); the Id when the name is empty.</summary>
    public string PreviewTitle
    {
        get
        {
            string text = Trim(AddonText.Display(Name, texts));
            if (text.Length > 0)
            {
                return text;
            }

            return Trim(Id).Length > 0 ? Trim(Id) : Strings.Magic_NoName;
        }
    }

    public string PreviewDescription => AddonText.Display(Description, texts);

    public bool HasPreviewDescription => PreviewDescription.Length > 0;

    /// <summary>Magic · MP · cast frames and seconds; unreadable items are omitted.</summary>
    public string PreviewDetails
    {
        get
        {
            var parts = new List<string> { Strings.Magic_Magic };
            if (TryWhole(MpCost, out int mp))
            {
                parts.Add(MagicPropertyValue.FormatInt(mp) + " MP");
            }

            if (TryNumber(CastTime, out float frames))
            {
                parts.Add(Strings.Magic_Chant + MagicPropertyValue.FormatFloat(frames) + Strings.Magic_F + Seconds(frames) + Strings.Magic_S2);
            }

            return string.Join("  ·  ", parts);
        }
    }

    // ==================== Save blocking ====================

    /// <summary>Saving is blocked when a number is invalid or a custom property has a problem: returns the reason to show the user; empty string when there are no problems.</summary>
    public string SaveProblem
    {
        get
        {
            if (HasNumberError)
            {
                return Strings.Magic_FixTheNumbersMarkedInRed;
            }

            return CustomPropertiesError.Length > 0 ? Strings.Magic_FixTheCustomPropertiesMarkedIn : string.Empty;
        }
    }

    // ==================== Read ====================

    /// <summary>
    /// Reads the file. On first open, an unreadable file makes the editor read-only so the author's file is not overwritten; on external reload (<paramref name="isReload"/>) it rethrows,
    /// changes no fields, and <c>CradleDocumentPane.ReloadFromDisk</c> notifies and keeps the editor's version.
    /// </summary>
    public void LoadFromFile(string path, bool isReload = false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        // A reload is read and parsed into locals first; on failure it throws before any field is touched.
        MagicDefinitionDocument? reloaded = isReload
            ? MagicDefinitionDocument.Parse(ReadXml(path))
            : null;

        suspend++;
        try
        {
            SetPath(path);
            try
            {
                Apply(reloaded ?? MagicDefinitionDocument.Parse(ReadXml(path)));
                IsReadOnly = false;
                StatusMessage = string.Empty;
            }
            // Unreadable (bad format, IO error): set read-only, put the reason in StatusMessage, and don't replace the author's file with an empty template.
            catch (Exception ex) when (ex is MagicFormatException || ex is IOException || ex is UnauthorizedAccessException)
            {
                IsReadOnly = true;
                StatusMessage = ex.Message;
            }

            // The loaded content is the starting point of undo; not recorded when read-only.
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

    private static string ReadXml(string path) =>
        File.Exists(path)
            ? File.ReadAllText(path)
            : MagicDefinitionDocument.CreateTemplate().ToXml();

    private void Apply(MagicDefinitionDocument document)
    {
        Id = document.Id;
        Name = document.Name;
        Description = document.Description;
        Icon = document.Icon;

        MpCost = MagicPropertyValue.FormatInt(document.MpCost);
        CastTime = MagicPropertyValue.FormatFloat(document.CastTime);
        PrepareTime = MagicPropertyValue.FormatFloat(document.PrepareTime);
        MpCrystalizeRatio = MagicPropertyValue.FormatFloat(document.MpCrystalizeRatio);
        NeutralCrystalizeRatio = MagicPropertyValue.FormatFloat(document.NeutralCrystalizeRatio);
        ManaDrainLock = MagicPropertyValue.FormatFloat(document.ManaDrainLock);
        ProjectilePower = MagicPropertyValue.FormatInt(document.ProjectilePower);
        ShotgunRatio = MagicPropertyValue.FormatFloat(document.ShotgunRatio);
        SuperArmorTiredTime = MagicPropertyValue.FormatFloat(document.SuperArmorTiredTime);

        foreach (MagicPropertyRowViewModel row in Properties)
        {
            DetachRow(row);
        }

        Properties.Clear();
        foreach (MagicCustomProperty property in document.Properties)
        {
            var row = new MagicPropertyRowViewModel { Name = property.Name };

            // Setting the type resets Value, so the order is always "type, then value".
            row.Type = property.Type;
            row.Value = property.Value;
            AttachRow(row);
            Properties.Add(row);
        }
    }

    // ==================== Write ====================

    /// <summary>Saves. Invalid fields are blocked by <see cref="SaveProblem"/>; callers should check it first.</summary>
    public void SaveToFile(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (IsReadOnly)
        {
            return;
        }

        string xml = Snapshot();
        SafeFile.WriteAllText(path, xml);
        saved = xml;
        IsDirty = current != saved;
    }

    /// <summary>The document for the current edit values. Unreadable numbers count as 0; saving is blocked by <see cref="SaveProblem"/> first.</summary>
    public MagicDefinitionDocument ToDocument()
    {
        var document = new MagicDefinitionDocument
        {
            Version = MagicFormatVersion.Current,
            Id = Trim(Id),
            Name = Name ?? string.Empty,
            Description = Description ?? string.Empty,
            Icon = Trim(Icon),
            MpCost = WholeOrZero(MpCost),
            CastTime = NumberOrZero(CastTime),
            PrepareTime = NumberOrZero(PrepareTime),
            MpCrystalizeRatio = RatioOrZero(MpCrystalizeRatio),
            NeutralCrystalizeRatio = RatioOrZero(NeutralCrystalizeRatio),
            ManaDrainLock = NumberOrZero(ManaDrainLock),
            ProjectilePower = WholeOrZero(ProjectilePower),
            ShotgunRatio = NumberOrZero(ShotgunRatio),
            SuperArmorTiredTime = NumberOrZero(SuperArmorTiredTime),
        };

        foreach (MagicPropertyRowViewModel row in Properties)
        {
            document.Properties.Add(new MagicCustomProperty
            {
                Name = row.Name ?? string.Empty,
                Type = row.Type,
                Value = row.Value ?? string.Empty,
            });
        }

        return document;
    }

    private string Snapshot() => ToDocument().ToXml();

    // ==================== Editing ====================

    public void AddProperty()
    {
        var row = new MagicPropertyRowViewModel { Name = NextPropertyName() };
        AttachRow(row);
        Properties.Add(row);
    }

    public void RemoveProperty(MagicPropertyRowViewModel? row)
    {
        if (row == null)
        {
            return;
        }

        DetachRow(row);
        Properties.Remove(row);
    }

    /// <summary>Row order is the generated property order; moving rows up or down changes the generated code.</summary>
    public void MoveProperty(MagicPropertyRowViewModel row, int delta)
    {
        int index = Properties.IndexOf(row);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= Properties.Count)
        {
            return;
        }

        Properties.Move(index, target);
    }

    // ==================== Undo, redo ====================

    public bool CanUndo => undoStack.Count > 0 && !IsReadOnly;

    public bool CanRedo => redoStack.Count > 0 && !IsReadOnly;

    /// <summary>Undoes one step: the current state goes onto the redo stack and the top of the undo stack is restored.</summary>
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

    /// <summary>Reads a snapshot back into the fields; not recorded in undo, and the dirty flag compares against the saved snapshot.</summary>
    private void Restore(string text)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        suspend++;
        try
        {
            Apply(MagicDefinitionDocument.Parse(text));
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

    // ==================== Paths ====================

    /// <summary>After the path changes (Save As, rename), looks up the .clang and Res image list again and refreshes the class-name text.</summary>
    public void SetPath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        filePath = path ?? string.Empty;
        texts = ClangKeyCatalog.ForCuiFile(filePath);
        images = AddonIcons.CatalogFor(filePath);
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(ClassName));
        OnPropertyChanged(nameof(CodeFileName));
        RefreshAll();
    }

    // ==================== Change tracking ====================

    private void OnAnyPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        string? property = args.PropertyName;
        if (property == null || Untracked.Contains(property) || IsDerived(property))
        {
            return;
        }

        TrackChange(property);
    }

    /// <summary>Records edits to custom property rows (name, type, value) in undo. The derived NeedsName and NeedsValue are not recorded.</summary>
    private void OnRowChanged(object? sender, PropertyChangedEventArgs args)
    {
        string? property = args.PropertyName;
        if (property == null || property is nameof(MagicPropertyRowViewModel.NeedsName) or nameof(MagicPropertyRowViewModel.NeedsValue))
        {
            return;
        }

        TrackChange("Row." + property);
    }

    /// <summary>
    /// Records an undo step when the document changed; the dirty flag compares against the saved snapshot.
    /// A null key means don't merge with the previous step (adding, removing, moving rows).
    /// </summary>
    private void TrackChange(string? key)
    {
        if (suspend == 0 && !IsReadOnly)
        {
            string now = Snapshot();
            if (now != current)
            {
                // Consecutive edits of the same property within one second (typing) merge into one undo step instead of pushing.
                bool merge = key != null && key == lastProperty && DateTime.UtcNow - lastChange < TimeSpan.FromSeconds(1);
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
                lastProperty = key;
                lastChange = DateTime.UtcNow;
            }

            IsDirty = current != saved;
        }

        RefreshAll();
    }

    private void AttachRow(MagicPropertyRowViewModel row) => row.PropertyChanged += OnRowChanged;

    private void DetachRow(MagicPropertyRowViewModel row) => row.PropertyChanged -= OnRowChanged;

    /// <summary>Derived text, errors and preview: refreshed with document changes, not recorded in undo.</summary>
    private static bool IsDerived(string property) =>
        property.EndsWith("Error", StringComparison.Ordinal)
        || property.EndsWith("Resolved", StringComparison.Ordinal)
        || property.EndsWith("Missing", StringComparison.Ordinal)
        || property.EndsWith("Hint", StringComparison.Ordinal)
        || property.EndsWith("Thumbnail", StringComparison.Ordinal)
        || property.StartsWith("Preview", StringComparison.Ordinal)
        || property.StartsWith("HasPreview", StringComparison.Ordinal)
        || property.StartsWith("HasIcon", StringComparison.Ordinal)
        || property.StartsWith("Can", StringComparison.Ordinal);

    /// <summary>Refreshes all derived properties together; there are few, so dependencies are not tracked one by one.</summary>
    private void RefreshAll()
    {
        foreach (string property in new[]
        {
            nameof(IdError), nameof(NameResolved), nameof(NameMissing), nameof(DescriptionResolved), nameof(DescriptionMissing),
            nameof(IconError), nameof(IconResolved), nameof(IconThumbnail), nameof(HasIconThumbnail),
            nameof(MpCostError), nameof(CastTimeError), nameof(CastTimeHint), nameof(PrepareTimeError),
            nameof(MpCrystalizeRatioError), nameof(NeutralCrystalizeRatioError), nameof(ManaDrainLockError),
            nameof(ProjectilePowerError), nameof(ShotgunRatioError), nameof(SuperArmorTiredTimeError),
            nameof(CustomPropertiesError), nameof(CustomPropertiesHint), nameof(CodeHint),
            nameof(PreviewTitle), nameof(PreviewDescription), nameof(HasPreviewDescription), nameof(PreviewDetails),
        })
        {
            OnPropertyChanged(property);
        }
    }

    // ==================== Helpers ====================

    private string ClassNameForText => ClassName.Length > 0 ? ClassName : "ClassName";

    private static string RowLabel(MagicPropertyRowViewModel row) => string.IsNullOrEmpty(row.Name) ? "(unnamed)" : row.Name;

    private static string Seconds(float frames) => (frames / FramesPerSecond).ToString("0.##", CultureInfo.InvariantCulture);

    private static string Trim(string? value) => (value ?? string.Empty).Trim();

    private static bool TryWhole(string? text, out int value) =>
        MagicPropertyValue.TryParseInt(Trim(text), out value) && value >= 0;

    private static bool TryNumber(string? text, out float value) => TryFloat(text, out value) && value >= 0f;

    private static bool TryRatio(string? text, out float value) =>
        TryFloat(text, out value) && value >= 0f && value <= 1f;

    private static bool TryFloat(string? text, out float value) =>
        MagicPropertyValue.TryParseFloat(Trim(text), out value) && !float.IsNaN(value) && !float.IsInfinity(value);

    private static int WholeOrZero(string? text) => TryWhole(text, out int value) ? value : 0;

    private static float NumberOrZero(string? text) => TryNumber(text, out float value) ? value : 0f;

    private static float RatioOrZero(string? text) => TryRatio(text, out float value) ? value : 0f;

    private string NextPropertyName()
    {
        for (int index = 1; ; index++)
        {
            string candidate = "Property" + index;
            bool taken = false;
            foreach (MagicPropertyRowViewModel row in Properties)
            {
                if (string.Equals(row.Name, candidate, StringComparison.Ordinal))
                {
                    taken = true;
                    break;
                }
            }

            if (!taken)
            {
                return candidate;
            }
        }
    }
}
