using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CradleToolkit.Res.Cres;

/// <summary>Type 下拉里的一项。每种一个实例，行之间共用，下拉按引用比较选中项。</summary>
public sealed class CresKindOption
{
    private static readonly CresKindOption[] All = Enum.GetValues(typeof(CresKind)).Cast<CresKind>()
        .Select(kind => new CresKindOption(kind)).ToArray();

    private CresKindOption(CresKind kind)
    {
        Kind = kind;
    }

    public CresKind Kind { get; }

    public string Label => Kind == CresKind.Pxls ? "PXLS" : Kind.ToString();

    public string TypeLabel => CresKinds.TypeLabel(Kind);

    public string Description => CresKinds.Description(Kind);

    public static CresKindOption For(CresKind kind) => All[(int)kind];
}

/// <summary>表格里的一行，对应 .cres 里的一条。文件路径只读，换文件就删掉重加。</summary>
public sealed class CresRowViewModel : ObservableObject
{
    private readonly CresEditorViewModel owner;
    private string name;
    private CresKindOption kindOption;
    private ImageSource? thumbnail;
    private string info = "";
    private string? problem;
    private bool hasError;
    private bool hasWarning;

    internal CresRowViewModel(CresEditorViewModel owner, CresEntry entry)
    {
        this.owner = owner;
        name = entry.Name ?? "";
        File = entry.File ?? "";
        KindOptions = CresKinds.AllowedFor(File).Select(CresKindOption.For).ToArray();
        kindOption = CresKindOption.For(entry.Kind);
    }

    public string Name
    {
        get => name;
        set
        {
            string trimmed = (value ?? "").Trim();
            if (name == trimmed)
            {
                return;
            }

            owner.BeginEdit((this, nameof(Name)));
            SetProperty(ref name, trimmed);
            OnPropertyChanged(nameof(Reference));
            owner.OnRowChanged();
        }
    }

    public string File { get; }

    /// <summary>不在允许列表里的旧种类也放进下拉，免得打开文件就被悄悄改掉。</summary>
    public IReadOnlyList<CresKindOption> KindOptions { get; private set; }

    public CresKindOption KindOption
    {
        get => kindOption;
        set
        {
            if (value == null || value == kindOption)
            {
                return;
            }

            owner.BeginEdit((this, nameof(KindOption)));
            SetProperty(ref kindOption, value);
            owner.OnRowChanged();
        }
    }

    public bool CanChangeKind => KindOptions.Count > 1;

    /// <summary>代码里的写法，形如 <c>Icons.Potion</c>。</summary>
    public string Reference => owner.ClassName + "." + Name;

    public string? FullPath => owner.FullPathOf(File);

    public ImageSource? Thumbnail
    {
        get => thumbnail;
        private set => SetProperty(ref thumbnail, value);
    }

    public string Info
    {
        get => info;
        private set => SetProperty(ref info, value);
    }

    public string? Problem
    {
        get => problem;
        private set => SetProperty(ref problem, value);
    }

    public bool HasError
    {
        get => hasError;
        private set => SetProperty(ref hasError, value);
    }

    public bool HasWarning
    {
        get => hasWarning;
        private set => SetProperty(ref hasWarning, value);
    }

    internal CresEntry ToEntry() => new CresEntry { Name = Name, File = File, Kind = KindOption.Kind };

    internal void SetProblem(CresProblem? value)
    {
        Problem = value?.Message;
        HasError = value != null && value.IsError;
        HasWarning = value != null && !value.IsError;
    }

    internal void EnsureKindListed()
    {
        if (!KindOptions.Contains(kindOption))
        {
            KindOptions = KindOptions.Concat(new[] { kindOption }).ToArray();
            OnPropertyChanged(nameof(KindOptions));
            OnPropertyChanged(nameof(CanChangeKind));
        }
    }

    internal void OnClassNameChanged() => OnPropertyChanged(nameof(Reference));

    /// <summary>重读文件：缩略图、尺寸、大小。</summary>
    internal void RefreshFile()
    {
        string? path = FullPath;
        FileInfo? fileInfo;
        try
        {
            fileInfo = path == null ? null : new FileInfo(path);
        }
        catch
        {
            fileInfo = null;
        }

        if (fileInfo == null || !fileInfo.Exists)
        {
            Thumbnail = null;
            Info = "";
            return;
        }

        string size = FormatSize(fileInfo.Length);
        if (!CresKinds.IsImageFile(File))
        {
            string ext = Path.GetExtension(File).TrimStart('.').ToUpperInvariant();
            Thumbnail = null;
            Info = ext.Length == 0 ? size : ext + " · " + size;
            return;
        }

        try
        {
            using var stream = new MemoryStream(System.IO.File.ReadAllBytes(path));
            BitmapDecoder decoder = BitmapDecoder.Create(stream,
                BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames[0];
            int width = frame.PixelWidth;
            int height = frame.PixelHeight;

            // 最长边超过 128 像素的图先缩到 96 像素，免得每行都持有整图。
            BitmapSource preview = frame;
            int longest = Math.Max(width, height);
            if (longest > 128)
            {
                double scale = 96.0 / longest;
                preview = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            }

            preview.Freeze();
            Thumbnail = preview;
            Info = $"{width} × {height} · {size}";
        }
        catch
        {
            Thumbnail = null;
            Info = "Can't read this image · " + size;
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("0.#") + " MB";
    }
}

/// <summary>.cres 编辑器的数据：一份清单 + 它所在文件夹的状态（缺文件、没列进来的文件）。</summary>
public sealed class CresEditorViewModel : ObservableObject
{
    private const int UnlistedScanLimit = 2000;

    private CresLocation? location;
    private string className = "";
    private bool isDirty;
    private bool isReadOnly;
    private string statusMessage = "";
    private List<string> unlisted = new();
    private int errorCount;
    private int warningCount;
    private bool loading;

    // ---------- 撤销 ----------
    // 和 .cct 一样用整份清单的快照（存成 .cres 文本）：每次改动之前压一个，撤销、重做时整份解析回来。
    // 同一条的名字一秒内接着改（打字）合并成一步，见 BeginEdit。
    private const int UndoLimit = 200;
    private static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(1);

    private readonly List<string> undo = new();
    private readonly List<string> redo = new();

    // 最近一次压栈（或合并）的编辑对象：条目加属性名。新的一步、撤销、重做之后清空，下一次改动不会和它合并。
    private object? lastEditTarget;
    private DateTime lastEditTime;

    // BeginGroup 到释放之间的改动并进开头压的那一个撤销点。
    private bool grouping;

    public ObservableCollection<CresRowViewModel> Rows { get; } = new();

    public bool IsDirty
    {
        get => isDirty;
        private set => SetProperty(ref isDirty, value);
    }

    /// <summary>文件读不懂时只读，不存，免得覆盖原文。</summary>
    public bool IsReadOnly
    {
        get => isReadOnly;
        private set
        {
            if (SetProperty(ref isReadOnly, value))
            {
                OnPropertyChanged(nameof(CanAdd));
            }
        }
    }

    public string StatusMessage
    {
        get => statusMessage;
        set => SetProperty(ref statusMessage, value ?? "");
    }

    public string ClassName => className;

    /// <summary>显示用的文件夹，形如 <c>Res\Icons</c>。</summary>
    public string FolderDisplay => location?.Display ?? "";

    public string? FolderDir => location?.FolderDir;

    public string? LocationError => location?.Error;

    public bool HasLocationError => location?.Error != null;

    public bool CanAdd => !IsReadOnly && location != null && location.Error == null;

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>能不能撤销、重做（只读时不能）。</summary>
    public bool CanUndo => undo.Count > 0 && !IsReadOnly;

    public bool CanRedo => redo.Count > 0 && !IsReadOnly;

    public int UnlistedCount => unlisted.Count;

    public bool HasUnlisted => unlisted.Count > 0 && CanAdd;

    public string UnlistedText => unlisted.Count == 1
        ? $"{unlisted[0]} is in this folder but not in the list."
        : $"{unlisted.Count} files in this folder aren't in the list: {string.Join(", ", unlisted.Take(4))}{(unlisted.Count > 4 ? ", …" : "")}";

    public string Summary
    {
        get
        {
            string text = Rows.Count == 1 ? "1 resource" : Rows.Count + " resources";
            if (errorCount > 0) text += errorCount == 1 ? " · 1 error" : $" · {errorCount} errors";
            if (warningCount > 0) text += warningCount == 1 ? " · 1 missing file" : $" · {warningCount} missing files";
            return text;
        }
    }

    public string ClassDisplay => string.IsNullOrEmpty(className) ? "" : $"{FolderDisplay}  →  class {className}";

    public void LoadFromFile(string path, bool isReload)
    {
        // 解析放在动编辑器之前。重新载入读不出来就原样抛出，行、只读状态和脏标记都不动，由基类提示并保留编辑器里的版本；
        // 首次打开读不出来则转为只读，免得之后存盘覆盖原文。
        CresDocument doc;
        string? readError = null;
        try
        {
            doc = CresDocument.Parse(System.IO.File.ReadAllText(path));
        }
        catch (Exception ex) when (!isReload && (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException))
        {
            doc = new CresDocument();
            readError = ex.Message;
        }

        loading = true;
        try
        {
            Rows.Clear();
            IsReadOnly = readError != null;
            if (readError != null)
            {
                StatusMessage = readError;
            }

            UpdateLocation(path);

            foreach (CresEntry entry in doc.Entries)
            {
                var row = new CresRowViewModel(this, entry);
                row.EnsureKindListed();
                Rows.Add(row);
            }

            RefreshFiles();
            IsDirty = false;
        }
        finally
        {
            loading = false;
            OnCollectionShapeChanged();
        }

        undo.Clear();
        redo.Clear();
        lastEditTarget = null;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public void SaveToFile(string path)
    {
        SafeFile.WriteAllText(path, DocumentText());
        IsDirty = false;
    }

    /// <summary>清单转成 .cres 文本，存盘和撤销点共用。</summary>
    private string DocumentText()
    {
        var doc = new CresDocument();
        doc.Entries.AddRange(Rows.Select(row => row.ToEntry()));
        return doc.ToXmlString();
    }

    /// <summary>另存为或重命名后：文件夹和类名可能都变了。</summary>
    public void UpdateFilePath(string path)
    {
        UpdateLocation(path);
        foreach (CresRowViewModel row in Rows)
        {
            row.OnClassNameChanged();
        }

        RefreshFiles();
    }

    /// <summary>
    /// 加文件：文件夹里的直接用相对路径，外面的拷进来。同名且内容不同时调 askReplace：
    /// Yes 覆盖、No 用已有的、Cancel 停止。已在列表里的不重复加。返回新加和已有的行，用来选中。
    /// </summary>
    public IReadOnlyList<CresRowViewModel> AddFiles(IEnumerable<string> paths, Func<string, MessageBoxResult> askReplace)
    {
        var result = new List<CresRowViewModel>();
        if (!CanAdd || location == null)
        {
            return result;
        }

        using var undoGroup = BeginGroup();
        int added = 0;
        int skipped = 0;
        string? failure = null;
        foreach (string raw in paths)
        {
            string full;
            try
            {
                full = Path.GetFullPath(raw);
            }
            catch
            {
                skipped++;
                continue;
            }

            if (!System.IO.File.Exists(full) || IsIgnoredFile(Path.GetFileName(full)))
            {
                skipped++;
                continue;
            }

            string? relative = CresPaths.RelativeTo(location.FolderDir, full);
            if (relative == null)
            {
                string fileName = Path.GetFileName(full);
                string target = Path.Combine(location.FolderDir, fileName);
                try
                {
                    if (!System.IO.File.Exists(target))
                    {
                        System.IO.File.Copy(full, target);
                    }
                    else if (!SameContent(full, target))
                    {
                        MessageBoxResult answer = askReplace(fileName);
                        if (answer == MessageBoxResult.Cancel)
                        {
                            break;
                        }

                        if (answer == MessageBoxResult.Yes)
                        {
                            System.IO.File.Copy(full, target, true);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failure = $"Couldn't copy {fileName}: {ex.Message}";
                    continue;
                }

                relative = fileName;
            }

            result.Add(AddOrFind(relative, ref added));
        }

        FinishAdding(added);
        if (failure != null)
        {
            StatusMessage = failure;
        }
        else if (skipped > 0)
        {
            StatusMessage += skipped == 1 ? " (1 item skipped: folders and code files can't be added)" : $" ({skipped} items skipped: folders and code files can't be added)";
        }

        return result;
    }

    /// <summary>把文件夹里还没列进来的文件都加上。</summary>
    public IReadOnlyList<CresRowViewModel> AddUnlisted()
    {
        var result = new List<CresRowViewModel>();
        if (!CanAdd)
        {
            return result;
        }

        using var undoGroup = BeginGroup();
        int added = 0;
        foreach (string relative in unlisted.ToList())
        {
            result.Add(AddOrFind(relative, ref added));
        }

        FinishAdding(added);
        return result;
    }

    /// <summary>只从清单里去掉，文件留在文件夹里。</summary>
    public void Remove(IReadOnlyCollection<CresRowViewModel> rows)
    {
        if (rows.Count == 0 || IsReadOnly)
        {
            return;
        }

        BeginEdit();
        foreach (CresRowViewModel row in rows)
        {
            Rows.Remove(row);
        }

        IsDirty = true;
        RefreshUnlisted();
        Revalidate();
        OnCollectionShapeChanged();
        StatusMessage = rows.Count == 1
            ? $"Removed {rows.First().Name} from the list. The file is still in the folder."
            : $"Removed {rows.Count} entries from the list. The files are still in the folder.";
    }

    /// <summary>文件夹里的文件变了之后：重读缩略图、找不到的文件、没列进来的文件。</summary>
    public void RefreshFiles()
    {
        foreach (CresRowViewModel row in Rows)
        {
            row.RefreshFile();
        }

        RefreshUnlisted();
        Revalidate();
    }

    internal void OnRowChanged()
    {
        if (loading)
        {
            return;
        }

        IsDirty = true;
        Revalidate();
    }

    internal string? FullPathOf(string file)
    {
        if (location == null || !CresPaths.StaysInside(file))
        {
            return null;
        }

        try
        {
            return CresPaths.ToFullPath(location.FolderDir, file);
        }
        catch
        {
            return null;
        }
    }

    private void UpdateLocation(string path)
    {
        location = CresLocation.Resolve(path);
        className = CradleCresGenerator.ComputeClassName(path);
        OnPropertyChanged(nameof(ClassName));
        OnPropertyChanged(nameof(ClassDisplay));
        OnPropertyChanged(nameof(FolderDisplay));
        OnPropertyChanged(nameof(FolderDir));
        OnPropertyChanged(nameof(LocationError));
        OnPropertyChanged(nameof(HasLocationError));
        OnPropertyChanged(nameof(CanAdd));
    }

    private CresRowViewModel AddOrFind(string relative, ref int added)
    {
        CresRowViewModel? existing = Rows.FirstOrDefault(row => string.Equals(row.File, relative, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            return existing;
        }

        var taken = new HashSet<string>(Rows.Select(row => row.Name), StringComparer.Ordinal);
        var entry = new CresEntry
        {
            Name = CresNames.MakeUnique(CresNames.FromFileName(relative), taken, className),
            File = relative,
            Kind = CresKinds.DefaultFor(relative),
        };

        var row = new CresRowViewModel(this, entry);
        row.RefreshFile();
        Rows.Add(row);
        added++;
        return row;
    }

    private void FinishAdding(int added)
    {
        if (added > 0)
        {
            IsDirty = true;
        }

        RefreshUnlisted();
        Revalidate();
        OnCollectionShapeChanged();
        StatusMessage = added switch
        {
            0 => "Nothing new to add.",
            1 => "Added 1 file.",
            _ => $"Added {added} files.",
        };
    }

    private void Revalidate()
    {
        if (location == null)
        {
            return;
        }

        List<CresEntry> entries = Rows.Select(row => row.ToEntry()).ToList();
        CresProblem?[] problems = CresValidation.Check(entries, location, className);
        errorCount = 0;
        warningCount = 0;
        for (int i = 0; i < Rows.Count; i++)
        {
            Rows[i].SetProblem(problems[i]);
            if (problems[i] is not CresProblem found) continue;
            if (found.IsError) errorCount++;
            else warningCount++;
        }

        OnPropertyChanged(nameof(Summary));
    }

    private void RefreshUnlisted()
    {
        var found = new List<string>();
        if (location != null && location.Error == null && !IsReadOnly)
        {
            var listed = new HashSet<string>(Rows.Select(row => row.File), StringComparer.OrdinalIgnoreCase);
            try
            {
                CollectUnlisted(location.FolderDir, "", true, listed, found);
            }
            catch
            {
                // 文件夹读不了时当作没有。
            }
        }

        unlisted = found;
        OnPropertyChanged(nameof(UnlistedCount));
        OnPropertyChanged(nameof(HasUnlisted));
        OnPropertyChanged(nameof(UnlistedText));
    }

    /// <summary>子文件夹里有自己的 .cres 时归它管，不算进来。</summary>
    private static void CollectUnlisted(string dir, string prefix, bool isRoot, HashSet<string> listed, List<string> found)
    {
        if (found.Count >= UnlistedScanLimit)
        {
            return;
        }

        if (!isRoot && Directory.EnumerateFiles(dir, "*.cres").Any())
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(dir))
        {
            string name = Path.GetFileName(file);
            if (IsIgnoredFile(name))
            {
                continue;
            }

            string relative = prefix + name;
            if (!listed.Contains(relative))
            {
                found.Add(relative);
            }
        }

        foreach (string sub in Directory.EnumerateDirectories(dir))
        {
            string name = Path.GetFileName(sub);
            if (!name.StartsWith(".", StringComparison.Ordinal))
            {
                CollectUnlisted(sub, prefix + name + "/", false, listed, found);
            }
        }
    }

    /// <summary>清单、代码、导入设置和系统文件不算素材。</summary>
    private static bool IsIgnoredFile(string name)
    {
        return name.StartsWith(".", StringComparison.Ordinal)
            || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("_import.json", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".import.json", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".cres", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameContent(string a, string b)
    {
        var infoA = new FileInfo(a);
        var infoB = new FileInfo(b);
        if (infoA.Length != infoB.Length)
        {
            return false;
        }

        return System.IO.File.ReadAllBytes(a).SequenceEqual(System.IO.File.ReadAllBytes(b));
    }

    // ---------- 撤销 ----------

    /// <summary>
    /// 改动之前调：把改之前的整份清单记成一个撤销点，并清掉重做栈。<paramref name="target"/> 是改的对象（条目加属性名）：
    /// 同一个对象一秒内接着改（打字）就合并进上一个撤销点，不另压。
    /// </summary>
    internal void BeginEdit(object? target = null)
    {
        if (loading || grouping)
        {
            return;
        }

        DateTime now = DateTime.UtcNow;
        bool merge = target != null && target.Equals(lastEditTarget) && now - lastEditTime < MergeWindow;
        lastEditTime = now;
        if (merge)
        {
            return;
        }

        undo.Add(DocumentText());
        if (undo.Count > UndoLimit)
        {
            undo.RemoveAt(0);
        }

        redo.Clear();
        lastEditTarget = target;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    /// <summary>一次操作要改好几处（加文件、加未列出的文件）：开头压一个撤销点，释放前的改动都并进这一个。</summary>
    private IDisposable BeginGroup()
    {
        BeginEdit();
        grouping = true;
        return new UndoGroup(this);
    }

    private void EndGroup()
    {
        grouping = false;
        lastEditTarget = null;

        // 组里什么都没改（比如选的文件都已经在清单里）就把这个空的撤销点去掉，免得白按一下 Ctrl+Z。
        if (undo.Count > 0 && undo[undo.Count - 1] == DocumentText())
        {
            undo.RemoveAt(undo.Count - 1);
        }

        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public void Undo() => Restore(undo, redo);

    public void Redo() => Restore(redo, undo);

    // 当前清单记到另一个栈上，取出来的那一份整个换回来。只换清单，文件夹里的文件不动。
    private void Restore(List<string> from, List<string> to)
    {
        if (from.Count == 0 || IsReadOnly)
        {
            return;
        }

        string current = DocumentText();
        string target = from[from.Count - 1];
        from.RemoveAt(from.Count - 1);
        to.Add(current);

        CresDocument doc = CresDocument.Parse(target);
        loading = true;
        try
        {
            Rows.Clear();
            foreach (CresEntry entry in doc.Entries)
            {
                var row = new CresRowViewModel(this, entry);
                row.EnsureKindListed();
                Rows.Add(row);
            }
        }
        finally
        {
            loading = false;
        }

        lastEditTarget = null;
        IsDirty = true;
        RefreshFiles();
        OnCollectionShapeChanged();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private sealed class UndoGroup : IDisposable
    {
        private readonly CresEditorViewModel owner;

        public UndoGroup(CresEditorViewModel owner) => this.owner = owner;

        public void Dispose() => owner.EndGroup();
    }

    private void OnCollectionShapeChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Summary));
    }
}
