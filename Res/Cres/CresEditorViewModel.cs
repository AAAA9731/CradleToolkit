using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CradleToolkit.Localization;

namespace CradleToolkit.Res.Cres;

/// <summary>One item in the Type dropdown. One instance per kind, shared between rows; the dropdown compares the selected item by reference.</summary>
public sealed class CresKindOption
{
    private static readonly CresKindOption[] All = Enum.GetValues(typeof(CresKind)).Cast<CresKind>()
        .Select(kind => new CresKindOption(kind)).ToArray();

    private CresKindOption(CresKind kind)
    {
        Kind = kind;
    }

    public CresKind Kind { get; }

    public string Label => CresKinds.Label(Kind);

    public string TypeLabel => CresKinds.TypeLabel(Kind);

    public string Description => CresKinds.Description(Kind);

    public static CresKindOption For(CresKind kind) => All[(int)kind];
}

/// <summary>One row in the grid, matching one entry in the .cres file. The file path is read-only; to change files, remove and add again.</summary>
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

    /// <summary>Old kinds not in the allowed list are also put in the dropdown, so opening a file does not quietly change them.</summary>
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

    /// <summary>How it is written in code, such as <c>Icons.Potion</c>.</summary>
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

    /// <summary>Rereads the file: thumbnail, dimensions, size.</summary>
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

            // Images whose longest side exceeds 128 pixels are first scaled down to 96 pixels, so each row does not hold the full image.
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
            Info = Strings.Res_CanTReadThisImage + size;
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("0.#") + " MB";
    }
}

/// <summary>.cres editor data: one list plus the state of its folder (missing files, files not listed).</summary>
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

    // ---------- Undo ----------
    // Like .cct, uses snapshots of the whole list (stored as .cres text): one is pushed before each change, and undo/redo parses the whole thing back.
    // Consecutive edits to the same entry's name within one second (typing) merge into one step; see BeginEdit.
    private const int UndoLimit = 200;
    private static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(1);

    private readonly List<string> undo = new();
    private readonly List<string> redo = new();

    // The edit target of the last push (or merge): entry plus property name. Cleared after a new step, undo or redo, so the next change does not merge with it.
    private object? lastEditTarget;
    private DateTime lastEditTime;

    // Changes between BeginGroup and dispose merge into the undo point pushed at the start.
    private bool grouping;

    public ObservableCollection<CresRowViewModel> Rows { get; } = new();

    public bool IsDirty
    {
        get => isDirty;
        private set => SetProperty(ref isDirty, value);
    }

    /// <summary>Read-only when the file cannot be understood; not saved, so the original is not overwritten.</summary>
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

    /// <summary>Folder for display, such as <c>Res\Icons</c>.</summary>
    public string FolderDisplay => location?.Display ?? "";

    public string? FolderDir => location?.FolderDir;

    public string? LocationError => location?.Error;

    public bool HasLocationError => location?.Error != null;

    public bool CanAdd => !IsReadOnly && location != null && location.Error == null;

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>Whether undo/redo is possible (not when read-only).</summary>
    public bool CanUndo => undo.Count > 0 && !IsReadOnly;

    public bool CanRedo => redo.Count > 0 && !IsReadOnly;

    public int UnlistedCount => unlisted.Count;

    public bool HasUnlisted => unlisted.Count > 0 && CanAdd;

    public string UnlistedText => unlisted.Count == 1
        ? string.Format(Strings.Res_FileIsInFolderNotListed, unlisted[0])
        : string.Format(Strings.Res_FilesInFolderNotInList, unlisted.Count, string.Join(Strings.AI_Symbol3, unlisted.Take(4)), unlisted.Count > 4 ? Strings.Res_ListMore : "");

    public string Summary
    {
        get
        {
            string text = string.Format(Rows.Count == 1 ? Strings.Res_ResourceCountSingular : Strings.Res_ResourceCountPlural, Rows.Count);
            if (errorCount > 0) text += " · " + string.Format(errorCount == 1 ? Strings.Crafting_ErrorCountSingular : Strings.Crafting_ErrorCountPlural, errorCount);
            if (warningCount > 0) text += " · " + string.Format(warningCount == 1 ? Strings.Res_MissingFileCountSingular : Strings.Res_MissingFileCountPlural, warningCount);
            return text;
        }
    }

    public string ClassDisplay => string.IsNullOrEmpty(className) ? "" : $"{FolderDisplay}  →  class {className}";

    public void LoadFromFile(string path, bool isReload)
    {
        // Parse before touching the editor. If a reload cannot be read, rethrow as is, leaving rows, read-only state and dirty flag alone; the base class shows the prompt and keeps the editor's version.
        // If the first open cannot be read, switch to read-only so a later save does not overwrite the original.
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

    /// <summary>Converts the list to .cres text; shared by save and undo points.</summary>
    private string DocumentText()
    {
        var doc = new CresDocument();
        doc.Entries.AddRange(Rows.Select(row => row.ToEntry()));
        return doc.ToXmlString();
    }

    /// <summary>After Save As or rename: the folder and class name may both have changed.</summary>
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
    /// Adds files: files in the folder use a relative path, files outside are copied in. When the name matches but the content differs, calls askReplace:
    /// Yes overwrites, No uses the existing one, Cancel stops. Files already in the list are not added again. Returns the new and existing rows, for selection.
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
                    failure = string.Format(Strings.Res_CouldnTCopy2, fileName, ex.Message);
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
            StatusMessage += skipped == 1 ? Strings.Res_N1ItemSkippedFoldersAndCode : string.Format(Strings.Res_ItemsSkippedFoldersAndCodeFiles, skipped);
        }

        return result;
    }

    /// <summary>Adds all files in the folder that are not listed yet.</summary>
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

    /// <summary>Removes from the list only; the file stays in the folder.</summary>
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
            ? string.Format(Strings.Res_RemovedFromTheListTheFile, rows.First().Name)
            : string.Format(Strings.Res_RemovedEntriesFromTheListThe, rows.Count);
    }

    /// <summary>After files in the folder change: rereads thumbnails, missing files and files not listed.</summary>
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
            0 => Strings.Res_NothingNewToAdd,
            1 => Strings.Res_Added1File,
            _ => string.Format(Strings.Res_AddedFiles, added),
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
                // Treat the folder as empty if it cannot be read.
            }
        }

        unlisted = found;
        OnPropertyChanged(nameof(UnlistedCount));
        OnPropertyChanged(nameof(HasUnlisted));
        OnPropertyChanged(nameof(UnlistedText));
    }

    /// <summary>Subfolders with their own .cres belong to that file and are not counted.</summary>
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

    /// <summary>Lists, code, import settings and system files are not resources.</summary>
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

    // ---------- Undo ----------

    /// <summary>
    /// Call before a change: records the whole list before the change as an undo point and clears the redo stack. <paramref name="target"/> is what is changed (entry plus property name):
    /// consecutive changes to the same target within one second (typing) merge into the previous undo point instead of pushing a new one.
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

    /// <summary>One operation changes several things (adding files, adding unlisted files): one undo point is pushed at the start, and changes before dispose all merge into it.</summary>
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

        // If nothing in the group changed (for example all selected files were already listed), remove the empty undo point so Ctrl+Z is not pressed for nothing.
        if (undo.Count > 0 && undo[undo.Count - 1] == DocumentText())
        {
            undo.RemoveAt(undo.Count - 1);
        }

        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public void Undo() => Restore(undo, redo);

    public void Redo() => Restore(redo, undo);

    // Record the current list on the other stack and swap the popped one back in whole. Only the list is swapped; files in the folder are untouched.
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
