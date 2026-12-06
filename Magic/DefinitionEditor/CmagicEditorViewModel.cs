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

namespace CradleToolkit.Magic.DefinitionEditor;

/// <summary>右栏自定义静态属性的一行。</summary>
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
    /// 改型时按新类型重置 Value：留着旧类型的文本只会变成一个填坏了的格子。
    /// 先写 Value 再通知 Type，撤消记录里只多出一步。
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

    /// <summary>名字直接变成生成代码里的属性名，所以必须是合法 C# 标识符。</summary>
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
/// <c>.cmagic</c> 定义编辑器的数据模型：字段 ↔ 定义文档，每个字段下面的错误和提示、顶部预览都在这里算。
/// 打开文件、跳到 RunAsync 这类要碰 VS 的事由控件做（<see cref="CmagicEditorControl"/>）。
/// 数字字段保留编辑中的文本，写文档时才解析；填坏的字段只标红，存盘由 <see cref="SaveProblem"/> 拦住。
/// </summary>
public partial class CmagicEditorViewModel : ObservableObject
{
    private const string WholeError = "Write a whole number, 0 or more.";
    private const string NumberError = "Write a number, 0 or more.";
    private const string RatioError = "Write a number from 0 to 1.";
    private const float FramesPerSecond = 60f;
    private const int MaxUndoSteps = 200;

    // 这些属性变了不算改动，也不进撤消记录。
    private static readonly HashSet<string> Untracked = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IsDirty), nameof(StatusMessage), nameof(IsReadOnly), nameof(IsEditable),
        nameof(FilePath), nameof(ClassName), nameof(CodeFileName),
    };

    private ClangKeyCatalog? texts; // 文件路径定了才有
    private CradleResourceCatalog? images;
    private string filePath = string.Empty;
    private int suspend;

    // 撤消、重做：每一步是整份文档的 XML 文本；同一属性一秒内接着改，合成一步。
    private readonly List<string> undoStack = new List<string>();
    private readonly List<string> redoStack = new List<string>();
    private string current = string.Empty; // 当前状态的快照
    private string saved = string.Empty; // 上次读入或存盘时的快照
    private string? lastProperty; // 上一次记录的改动属性；为 null 的改动不合并
    private DateTime lastChange;

    [ObservableProperty] private string id = string.Empty;
    [ObservableProperty] private string name = string.Empty;
    [ObservableProperty] private string description = string.Empty;
    [ObservableProperty] private string icon = string.Empty;

    // 数字字段保存编辑中的文本，取值与校验见 ...Error 属性。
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

    /// <summary>顶部横幅：只在文件读不下去时有内容。</summary>
    [ObservableProperty] private string statusMessage = string.Empty;

    public CmagicEditorViewModel()
    {
        PropertyChanged += OnAnyPropertyChanged;
        Properties.CollectionChanged += (_, _) => TrackChange(null);
    }

    public string FilePath => filePath;

    public bool IsEditable => !IsReadOnly;

    /// <summary>文件基名，也是生成的类名。</summary>
    public string ClassName => MagicFileGroup.ClassNameOf(filePath);

    /// <summary>代码文件名，如 <c>Fireball.cmagic.cs</c>。</summary>
    public string CodeFileName => Path.GetFileName(MagicFileGroup.CodeBehindPathOf(filePath));

    public ObservableCollection<MagicPropertyRowViewModel> Properties { get; } = new ObservableCollection<MagicPropertyRowViewModel>();

    // ==================== 名字、图标 ====================

    /// <summary>Id 进注册表，还决定存档里分配的数字 Id，所以必须是至少两段的点分名。</summary>
    public string IdError => MagicIdentifier.IsValidMagicId(Trim(Id))
        ? string.Empty
        : "Use at least two dot-separated parts, like mymod.fireball.";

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

    /// <summary>Icon 写的名字在 Res 里对上的所有图（不同命名空间可能同名）。</summary>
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
                return "Several Res images are called this: " + string.Join(", ", matches.Select(image => image.Reference)) + ". Write the full name.";
            }

            return Trim(Icon).Length > 0 && matches.Count == 0 ? "No Res image has this id." : string.Empty;
        }
    }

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

    // ==================== 数字 ====================

    public string MpCostError => TryWhole(MpCost, out _) ? string.Empty : WholeError;

    public string ProjectilePowerError => TryWhole(ProjectilePower, out _) ? string.Empty : WholeError;

    public string CastTimeError => TryNumber(CastTime, out _) ? string.Empty : NumberError;

    public string PrepareTimeError => TryNumber(PrepareTime, out _) ? string.Empty : NumberError;

    public string ManaDrainLockError => TryNumber(ManaDrainLock, out _) ? string.Empty : NumberError;

    public string ShotgunRatioError => TryNumber(ShotgunRatio, out _) ? string.Empty : NumberError;

    public string SuperArmorTiredTimeError => TryNumber(SuperArmorTiredTime, out _) ? string.Empty : NumberError;

    public string MpCrystalizeRatioError => TryRatio(MpCrystalizeRatio, out _) ? string.Empty : RatioError;

    public string NeutralCrystalizeRatioError => TryRatio(NeutralCrystalizeRatio, out _) ? string.Empty : RatioError;

    /// <summary>读得出时，字段下面的换算：帧数和秒数。</summary>
    public string CastTimeHint => TryNumber(CastTime, out float frames)
        ? MagicPropertyValue.FormatFloat(frames) + " frames ≈ " + Seconds(frames) + " s"
        : string.Empty;

    private bool HasNumberError => new[]
    {
        MpCostError, CastTimeError, PrepareTimeError, MpCrystalizeRatioError, NeutralCrystalizeRatioError,
        ManaDrainLockError, ProjectilePowerError, ShotgunRatioError, SuperArmorTiredTimeError,
    }.Any(error => error.Length > 0);

    // ==================== 自定义属性 ====================

    /// <summary>
    /// 表格的错误：名字不是合法标识符、名字重复、名字与生成的成员或类名同名、值和类型对不上。没有问题时为空串。
    /// 每一类只列出有问题的行。
    /// </summary>
    public string CustomPropertiesError
    {
        get
        {
            // 规则和生成器共用（MagicCustomPropertyRules），这里只负责把问题按种类归组成文字。
            List<MagicPropertyIssue> issues = CustomPropertyIssues();
            var parts = new List<string>();

            List<string> invalidNames = LabelsOf(issues, MagicPropertyIssueKind.InvalidName);
            if (invalidNames.Count > 0)
            {
                parts.Add("Names must be C# identifiers: " + string.Join(", ", invalidNames) + ".");
            }

            List<string> duplicates = LabelsOf(issues, MagicPropertyIssueKind.DuplicateName);
            if (duplicates.Count > 0)
            {
                parts.Add("Names must be unique: " + string.Join(", ", duplicates) + ".");
            }

            List<string> reserved = LabelsOf(issues, MagicPropertyIssueKind.ReservedName);
            if (reserved.Count > 0)
            {
                parts.Add("Names already used by the generated class: " + string.Join(", ", reserved) + ".");
            }

            List<string> mismatched = LabelsOf(issues, MagicPropertyIssueKind.ValueMismatch);
            if (mismatched.Count > 0)
            {
                parts.Add("Values don't match their type: " + string.Join(", ", mismatched) + ".");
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

    /// <summary>表格下面的说明；类名取自文件名。</summary>
    public string CustomPropertiesHint =>
        "Static values your code reads as " + ClassNameForText + ".<Name>, like " + ClassNameForText
        + ".Damage. Row order is the order in the generated class.";

    // ==================== 代码 ====================

    public string CodeHint =>
        "RunAsync runs once per cast. The magic lasts while its Task runs and ends when the Task finishes, is cancelled or throws. "
        + "Players learn the magic when your code calls MagicAPI.Grant(" + ClassNameForText + ".Id).";

    // ==================== 预览 ====================

    /// <summary>标题：名字（&amp;&amp;key 时用查到的文字）；名字为空时用 Id。</summary>
    public string PreviewTitle
    {
        get
        {
            string text = Trim(AddonText.Display(Name, texts));
            if (text.Length > 0)
            {
                return text;
            }

            return Trim(Id).Length > 0 ? Trim(Id) : "(No name)";
        }
    }

    public string PreviewDescription => AddonText.Display(Description, texts);

    public bool HasPreviewDescription => PreviewDescription.Length > 0;

    /// <summary>Magic · MP · 咏唱帧数和秒数；读不出来的那一项省略。</summary>
    public string PreviewDetails
    {
        get
        {
            var parts = new List<string> { "Magic" };
            if (TryWhole(MpCost, out int mp))
            {
                parts.Add(MagicPropertyValue.FormatInt(mp) + " MP");
            }

            if (TryNumber(CastTime, out float frames))
            {
                parts.Add("chant " + MagicPropertyValue.FormatFloat(frames) + " f (" + Seconds(frames) + " s)");
            }

            return string.Join("  ·  ", parts);
        }
    }

    // ==================== 存盘拦截 ====================

    /// <summary>有数字没写对或自定义属性有问题，存盘会被挡住：返回要给用户看的原因；没有问题时为空串。</summary>
    public string SaveProblem
    {
        get
        {
            if (HasNumberError)
            {
                return "Fix the numbers marked in red first.";
            }

            return CustomPropertiesError.Length > 0 ? "Fix the custom properties marked in red first." : string.Empty;
        }
    }

    // ==================== 读 ====================

    /// <summary>
    /// 读文件。首次打开时读不下去就设为只读，不覆盖作者的文件；外部重载（<paramref name="isReload"/>）时读不下去就原样抛出，
    /// 不改任何字段，由 <c>CradleDocumentPane.ReloadFromDisk</c> 提示并保留编辑器里的版本。
    /// </summary>
    public void LoadFromFile(string path, bool isReload = false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        // 重载先在局部变量里读完、解析完；失败直接抛出，此时还没碰任何字段。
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
            // 读不下去（格式错误、IO 错误）：设为只读，原因放进 StatusMessage，不用空模板顶掉作者的文件。
            catch (Exception ex) when (ex is MagicFormatException || ex is IOException || ex is UnauthorizedAccessException)
            {
                IsReadOnly = true;
                StatusMessage = ex.Message;
            }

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

            // 先设类型会重置 Value，所以顺序固定为"类型 → 值"。
            row.Type = property.Type;
            row.Value = property.Value;
            AttachRow(row);
            Properties.Add(row);
        }
    }

    // ==================== 写 ====================

    /// <summary>存盘。有问题的字段由 <see cref="SaveProblem"/> 挡住，调用方应先检查。</summary>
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

    /// <summary>当前编辑值对应的文档。读不出的数字按 0 处理，存盘前由 <see cref="SaveProblem"/> 挡住。</summary>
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

    // ==================== 编辑 ====================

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

    /// <summary>行顺序就是生成的属性顺序，上移下移会改变生成代码。</summary>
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

    // ==================== 撤消、重做 ====================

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

    /// <summary>把快照文本读回字段；不记撤消，脏标记按和存盘时的快照比。</summary>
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

    // ==================== 路径 ====================

    /// <summary>路径变了（另存为、改名）之后，重新找 .clang 和 Res 图片清单，并刷新类名相关的文字。</summary>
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

    // ==================== 改动跟踪 ====================

    private void OnAnyPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        string? property = args.PropertyName;
        if (property == null || Untracked.Contains(property) || IsDerived(property))
        {
            return;
        }

        TrackChange(property);
    }

    /// <summary>自定义属性行的改动（名字、类型、值）记进撤消。派生的 NeedsName、NeedsValue 不记。</summary>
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
    /// 文档有改动时记一步撤消，脏标记按和存盘时的快照比较。
    /// key 为 null 表示不和上一步合并（增删、移动行）。
    /// </summary>
    private void TrackChange(string? key)
    {
        if (suspend == 0 && !IsReadOnly)
        {
            string now = Snapshot();
            if (now != current)
            {
                // 同一属性一秒内接着改（打字），合成一步撤消，不压栈。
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

    /// <summary>派生的文字、错误和预览：跟着文档改动刷新，不记撤消。</summary>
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

    /// <summary>派生属性一起刷新；量很小，不必逐个追依赖。</summary>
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

    // ==================== 辅助 ====================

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
