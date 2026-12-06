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

/// <summary>角色下拉里的一项：Reference 是写进 CharacterResource 的值，显示短名和 Reference。</summary>
public sealed class CnpcCharacterOption
{
    public CnpcCharacterOption(string reference, string displayName)
    {
        Reference = reference;
        DisplayName = displayName;
    }

    public string Reference { get; }

    public string DisplayName { get; }

    /// <summary>可编辑下拉框选中后文本框里显示的就是这个。</summary>
    public override string ToString() => Reference;
}

/// <summary>HitType 下拉的一项：值和一句说明。</summary>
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
/// .cnpc 表单的数据：字段 ↔ <see cref="CnpcDocument"/>。文本框里不合法的值（Id、数字）不写进文档，文档保持上一次合法的值，界面上报错；
/// 存盘时这些字段还有错就不存（<see cref="SaveProblem"/>），免得悄悄存成旧值。
/// 角色和行为的清单、顶部预览在这里算；打开文件、挂事件这类要碰 VS 的事由控件做（<see cref="CnpcEditorControl"/>）。
/// </summary>
public sealed partial class CnpcEditorViewModel : ObservableObject
{
    // 这些字段改了算一次编辑（进撤消栈、标脏）；其它属性（错误、预览）只是派生的，改了不触发再算。
    private static readonly HashSet<string> EditedProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(Id), nameof(CharacterResource), nameof(InitialPose), nameof(WidthText), nameof(HeightText),
        nameof(MaxHpText), nameof(MaxMpText), nameof(HitType), nameof(Faction), nameof(DefaultBehavior),
    };

    // Id 之外游戏里已经占用的 id（见 CradleLoader 文档），不能用。
    private static readonly string[] ReservedIds = { "custom.basic", "citycaster.default", "citycaster.td", "shadow.noel" };

    private static readonly IReadOnlyList<CnpcHitTypeOption> hitTypeOptions = new[]
    {
        new CnpcHitTypeOption("None", "Not hit by any attack."),
        new CnpcHitTypeOption("Player", "Hit by the player's attacks."),
        new CnpcHitTypeOption("Enemy", "Hit by enemy attacks."),
    };

    private static readonly IReadOnlyList<string> factionOptions = new[] { "neutral", "player", "enemy" };

    private CnpcDocument document = new CnpcDocument(); // 已提交的文档：撤消、存盘、预览都用它
    private CradleResourceIndex index; // 当前 .cnpc 所在项目的资源索引，改名、换项目时换掉
    private readonly CaiProjectBehaviors behaviors = new CaiProjectBehaviors();
    private string filePath = string.Empty;
    private bool attached; // 编辑器显示着时为 true，这时才订阅资源索引的 Changed
    private System.Windows.Threading.Dispatcher? uiDispatcher; // Attach 时记下界面线程，Changed 回到这里刷新
    private int suspend; // 读文件、撤消、刷新列表时挂起：这期间的属性变化不算编辑

    // 清单：角色下拉、姿势下拉、行为下拉。
    private IReadOnlyList<CnpcCharacterOption> characterOptions = Array.Empty<CnpcCharacterOption>();
    private IReadOnlyList<CaiBehaviorOption> behaviorOptions = Array.Empty<CaiBehaviorOption>();
    private IReadOnlyList<string> poseOptions = Array.Empty<string>();
    private string pxlsKey = string.Empty; // 上次读姿势时的 路径|修改时间，没变就不重读
    private string poseNote = string.Empty; // 姿势下面的说明：为什么列不出姿势
    private ImageSource? previewImage;
    private string previewKey = string.Empty; // 上次渲染预览的 路径|姿势|修改时间
    private string previewMessage = string.Empty;

    // 撤消、重做：每一步是整份文档的 XML 文本，连续打字合成一步。
    private const int MaxUndoSteps = 200;
    private readonly List<string> undoStack = new List<string>();
    private readonly List<string> redoStack = new List<string>();
    private string current = string.Empty; // 当前状态的快照
    private string saved = string.Empty; // 上次读入或存盘时的快照
    private string? lastProperty; // 上一次记录的改动属性
    private DateTime lastChange;

    // 文本框里的字（和 CnpcDocument 字段对应，数字是文本，填错了也能在框里改）。
    [ObservableProperty] private string id = string.Empty;
    [ObservableProperty] private string characterResource = string.Empty;
    [ObservableProperty] private string initialPose = "stand";
    [ObservableProperty] private string widthText = "0.5";
    [ObservableProperty] private string heightText = "1";
    [ObservableProperty] private string maxHpText = "100";
    [ObservableProperty] private string maxMpText = "100";
    [ObservableProperty] private string hitType = "None";
    [ObservableProperty] private string faction = string.Empty; // 空串表示不写 Faction
    [ObservableProperty] private string defaultBehavior = string.Empty; // 空串表示不写 DefaultBehavior
    [ObservableProperty] private bool isDirty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    private bool isReadOnly;

    [ObservableProperty] private string statusMessage = string.Empty;

    public CnpcEditorViewModel()
    {
#pragma warning disable VSTHRD010 // 空路径直接返回空索引，不碰项目，构造时在界面线程上不用检查
        index = CradleResourceIndex.ForFile(string.Empty);
#pragma warning restore VSTHRD010
        PropertyChanged += OnAnyPropertyChanged;
    }

    public string FilePath => filePath;

    public bool IsEditable => !IsReadOnly;

    public bool CanUndo => undoStack.Count > 0 && !IsReadOnly;

    public bool CanRedo => redoStack.Count > 0 && !IsReadOnly;

    /// <summary>角色下拉的清单：项目里 PxlsCharacterHandle 类型、所在类型有 [CLResourceFolder]、可访问的静态字段。</summary>
    public IReadOnlyList<CnpcCharacterOption> CharacterOptions => characterOptions;

    /// <summary>行为下拉的清单：项目里 .cai 的行为 id 加内置行为。</summary>
    public IReadOnlyList<CaiBehaviorOption> BehaviorOptions => behaviorOptions;

    /// <summary>姿势下拉的清单：角色 .pxls 里的姿势名；读不到时为空。</summary>
    public IReadOnlyList<string> PoseOptions => poseOptions;

    public IReadOnlyList<CnpcHitTypeOption> HitTypeOptions => hitTypeOptions;

    public IReadOnlyList<string> FactionOptions => factionOptions;

    // ---- 字段下面的错误和提示（空串表示没有）----

    public string IdError => IdProblem(Id);

    public string CharacterError => CharacterProblem(Trim(CharacterResource));

    public string PoseError => ValidatorProblem("CNPC0005", d => d.InitialPose = Trim(InitialPose)) ?? string.Empty;

    /// <summary>姿势不在角色文件里：警告，不挡保存。</summary>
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

    /// <summary>列不出姿势的原因（找不到 .pxls、读不了等），或者空串。</summary>
    public string PoseNote => poseNote;

    public string WidthError => TryTiles(WidthText, out _) ? string.Empty : "Width must be a positive number of tiles.";

    public string HeightError => TryTiles(HeightText, out _) ? string.Empty : "Height must be a positive number of tiles.";

    public string MaxHpError => TryInt(MaxHpText, out int hp) && hp > 0 ? string.Empty : "MaxHp must be a positive whole number.";

    public string MaxMpError => TryInt(MaxMpText, out int mp) && mp >= 0 ? string.Empty : "MaxMp must be a whole number, 0 or more.";

    /// <summary>默认行为的 id 在项目和内置里都找不到：提示，不挡保存。</summary>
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

    /// <summary>有字段填错（Id 或数字）时的存盘原因，没有则为空串。</summary>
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

    // ---- 顶部预览 ----

    public ImageSource? PreviewImage => previewImage;

    public bool HasPreviewImage => previewImage != null;

    /// <summary>没有图时写的原因（"Choose a character to see it here." 等）。</summary>
    public string PreviewMessage => previewMessage;

    /// <summary>摘要标题：Id（还没填写时写 No id yet）。用已提交的文档，所以和存盘的一致。</summary>
    public string PreviewTitle => string.IsNullOrEmpty(document.Id) ? "No id yet" : document.Id;

    /// <summary>摘要的第二行：HitType、阵营、血和蓝、体型。</summary>
    public string PreviewDetails => string.Join("  ·  ",
        document.HitType,
        string.IsNullOrEmpty(document.Faction) ? "no faction" : document.Faction,
        "HP " + document.MaxHp.ToString(CultureInfo.InvariantCulture) + " · MP " + document.MaxMp.ToString(CultureInfo.InvariantCulture),
        Fmt(document.Width) + " × " + Fmt(document.Height) + " tiles");

    // ---- 读、存 ----

    /// <summary>
    /// 打开（<paramref name="isReload"/> 为 false，VS 第一次开这个文件）：读不了就转只读、写原因。
    /// 重新载入（为 true，文件在外面被改）：先解析到局部变量，读不了就把异常原样抛出，编辑器里的内容一点不动。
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
        // IO 错误（被占用、没权限）和格式错误一样处理：设为只读，原因放进 StatusMessage。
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

    /// <summary>路径变了（另存为、改名）之后：换资源索引、换项目里的行为表，重新列清单。</summary>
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

    /// <summary>编辑器显示时调用：订阅资源清单，角色的 .cs 增删改后下拉和预览马上跟上。</summary>
    public void Attach()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        uiDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        attached = true;
        SubscribeResources(true);
        RefreshLists();
    }

    /// <summary>编辑器关掉时调用：退订。资源索引是按项目缓存的静态对象，不退订的话关掉的编辑器会一直留在内存里。</summary>
    public void Detach()
    {
        attached = false;
        SubscribeResources(false);
    }

    /// <summary>重新列角色、行为的清单并刷新派生的提示和预览。不记撤消，也不算改动。</summary>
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

    // ---- 撤消、重做 ----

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

    // ---- 内部 ----

    private static CnpcDocument ReadDocument(string path)
    {
        // 文件不存在（新建）或者是空的：从空白文档开始。
        if (!File.Exists(path))
        {
            return new CnpcDocument();
        }

        string text = File.ReadAllText(path, Encoding.UTF8);
        return string.IsNullOrWhiteSpace(text) ? new CnpcDocument() : CnpcXml.Parse(text);
    }

    // 把读进来的文档铺到字段上，撤消起点记成它。只读时不记。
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

    // 把字段里合法的值写进文档；不合法的（Id、数字）留着文档原来的值。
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
        RefreshAll();
    }

    // 派生的提示和预览一起刷新；量很小，不必逐个追依赖。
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

    // 找到角色的 .pxls，读姿势名，画预览。路径、修改时间没变就用缓存。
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

        // 姿势清单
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

        // 预览图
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
    /// 通知下拉框换了选项列表。可编辑的 ComboBox 换 ItemsSource 时，如果原来的文字对上过列表里的一项，会当场把绑定的 Text 写成空串
    /// （genharness combotext 测过：对象项换一份新列表必清，字符串项新列表里没有原值时清）。不拦的话框里显示空，之后改任何一个字段
    /// 都会把空的角色、姿势、行为提交进文档。所以换的时候挂起记录，换完把三段文字放回去。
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

    // 角色字段的检查，顺序和文字都照 CradleCnpcGenerator（CNPC1001-1004）。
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

    // 借 CnpcXml.Validate 的规则查一个字段：只看指定代码的那条，其它字段先填成合法的。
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

    // 资源索引的订阅：Changed 在线程池线程上触发，只排队到界面线程再刷新。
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
#pragma warning disable VSTHRD001, VSTHRD110 // 只排队、不等结果；用 Dispatcher 不用 JoinableTaskFactory，离线回归（没有 VS）里也能跑
        uiDispatcher?.BeginInvoke(new Action(RefreshLists));
#pragma warning restore VSTHRD001, VSTHRD110
    }
}
