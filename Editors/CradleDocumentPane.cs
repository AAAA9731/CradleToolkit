using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.ComponentModel.Design;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CradleToolkit.Localization;

namespace CradleToolkit.Editors;

/// <summary>
/// Document pane shared by the custom editors that open on double-clicking .cui, .clang and similar files; the document data and the view are one object. Behaves like VS does for .cs:
/// Save and Save As go through VS (VS handles read-only files, source control and the Save As dialog, then runs generators as usual); the * on the tab follows the dirty flag;
/// prompts to reload when the file is changed or deleted outside VS (see <see cref="ExternalChangePrompt"/>); Edit &gt; Undo and Redo (Ctrl+Z, Ctrl+Y) reach the editor.
/// </summary>
[ComVisible(true)]
public abstract class CradleDocumentPane : WindowPane, IVsPersistDocData, IPersistFileFormat, IVsFileChangeEvents, IVsDocDataFileChangeControl
{
    private const uint FileFormat = 0;

    private uint docCookie;
    private IVsHierarchy? hierarchy;
    private uint itemId = VSConstants.VSITEMID_NIL;
    private bool reportedDirty;

    // True when the file changed outside but was not reloaded, or was deleted but is still open: the editor differs from disk, so it is marked modified and VS asks whether to save on close.
    private bool differsFromDisk;

    private uint fileChangeCookie;
    private string? watchedPath;
    private int ignoreFileChanges;

    // Hash of the file content at the last read or save; null when the file does not exist. On a change notification the content is compared first; if unchanged (including notifications caused by our own save), no prompt.
    private byte[]? diskHash;

    protected CradleDocumentPane() : base(null)
    {
    }

    /// <summary>Full path of the file being edited.</summary>
    public string FilePath { get; private set; } = string.Empty;

    internal bool IsClosed { get; private set; }

    /// <summary>Number of consecutive IO errors while reading the file (usually another program is still writing); <see cref="ExternalChangePrompt"/> uses it to decide whether to keep waiting.</summary>
    internal int BusyRetries { get; set; }

    internal bool HasUnsavedChanges => IsDocumentDirty || differsFromDisk;

    protected abstract string EditorFactoryGuid { get; }

    /// <summary>Prompt title, for example "CUI Editor".</summary>
    protected abstract string EditorName { get; }

    /// <summary>File types for the Save As dialog, in the format of <see cref="IPersistFileFormat.GetFormatList"/>: "Description\n*.ext\n", with several extensions separated by semicolons.</summary>
    protected abstract string FormatList { get; }

    protected abstract bool IsDocumentDirty { get; }

    /// <summary>Reads the file into the editor. <paramref name="isReload"/> is true when reloading after the file changed outside. Throws when the file cannot be read.</summary>
    protected abstract void LoadDocument(string path, bool isReload);

    /// <summary>Writes to disk and marks the editor unmodified; from then on <paramref name="path"/> is the file being edited. Throws on error; the prompt is shown here.</summary>
    protected abstract void SaveDocument(string path);

    /// <summary>VS "Save Copy": writes to <paramref name="path"/>; the original file is still the one being edited and the dirty flag is unchanged.</summary>
    protected virtual void SaveDocumentCopy(string path) => throw new NotSupportedException(EditorName + Strings.Editors_CanTSaveACopyOf);

    /// <summary>Why the file cannot be saved (for example a file that could not be read on open, where saving would overwrite the original); shown on save, which is then canceled. Null when saving is allowed.</summary>
    protected virtual string? SaveBlockedReason() => null;

    /// <summary>Called after the file is renamed or saved as; <see cref="FilePath"/> is already the new path.</summary>
    protected virtual void OnFilePathChanged(string path)
    {
    }

    protected virtual bool CanUndo => false;

    protected virtual bool CanRedo => false;

    protected virtual void Undo()
    {
    }

    protected virtual void Redo()
    {
    }

    /// <summary>
    /// The editor's own Delete, Copy, Cut, Paste and Select All. Called when focus is not in a text box; both the keyboard and the Edit menu come here.
    /// When <paramref name="execute"/> is false, only reports whether the command can run now (to enable the menu item) and changes nothing.
    /// Returning false leaves the command disabled, and VS passes the key to WPF as usual.
    /// </summary>
    protected virtual bool EditCommand(CradleEditCommand command, bool execute) => false;

    /// <summary>Called when the editor's dirty flag changes; updates the * on the tab.</summary>
    protected void OnDocumentDirtyChanged()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        bool dirty = HasUnsavedChanges;
        if (dirty == reportedDirty)
            return;
        reportedDirty = dirty;
        if (docCookie != 0 && Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell shell)
            shell.UpdateDocDataIsDirtyFeedback(docCookie, dirty ? 1 : 0);
    }

    /// <summary>Called by the editor's own Save button: goes through VS save, same as Ctrl+S.</summary>
    protected void SaveThroughVs()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (docCookie != 0 && Package.GetGlobalService(typeof(SVsRunningDocumentTable)) is IVsRunningDocumentTable table)
            table.SaveDocuments((uint)__VSRDTSAVEOPTIONS.RDTSAVEOPT_ForceSave, hierarchy, itemId, docCookie);
    }

    /// <summary>Called by the editor factory after it creates the pane, so the later <see cref="LoadDocData"/> from VS does not read the same file a second time.</summary>
    public void LoadFile(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        LoadDocument(path, isReload: false);
        SetPath(path, notify: false);
        AfterDiskSync();
    }

    protected override void Initialize()
    {
        base.Initialize();
        if (GetService(typeof(IMenuCommandService)) is not OleMenuCommandService commands)
            return;

        // The toolbar Undo and Redo buttons are the MultiLevel pair; the menu and shortcuts use the other two.
        AddUndoCommand(commands, VSConstants.VSStd97CmdID.Undo, redo: false);
        AddUndoCommand(commands, VSConstants.VSStd97CmdID.MultiLevelUndo, redo: false);
        AddUndoCommand(commands, VSConstants.VSStd97CmdID.Redo, redo: true);
        AddUndoCommand(commands, VSConstants.VSStd97CmdID.MultiLevelRedo, redo: true);

        // These five are VS Edit commands; Delete and Ctrl+C/X/V/A reach here first, so they must be registered here.
        AddEditCommand(commands, VSConstants.VSStd97CmdID.Delete, CradleEditCommand.Delete);
        AddEditCommand(commands, VSConstants.VSStd97CmdID.Copy, CradleEditCommand.Copy);
        AddEditCommand(commands, VSConstants.VSStd97CmdID.Cut, CradleEditCommand.Cut);
        AddEditCommand(commands, VSConstants.VSStd97CmdID.Paste, CradleEditCommand.Paste);
        AddEditCommand(commands, VSConstants.VSStd97CmdID.SelectAll, CradleEditCommand.SelectAll);
    }

    private void AddEditCommand(OleMenuCommandService commands, VSConstants.VSStd97CmdID id, CradleEditCommand edit)
    {
        var command = new OleMenuCommand(
            (_, _) => RunEditCommand(edit, execute: true),
            new CommandID(VSConstants.GUID_VSStandardCommandSet97, (int)id));
        // When a command cannot run, report "not supported" rather than just "disabled": VS keeps looking for another handler and passes the key to WPF, as if it were not registered.
        command.BeforeQueryStatus += (sender, _) =>
        {
            var self = (OleMenuCommand)sender;
            bool handled = RunEditCommand(edit, execute: false);
            self.Supported = handled;
            self.Enabled = handled;
        };
        commands.AddCommand(command);
    }

    // When a text box has focus, the text box runs the command and the status follows what it can do; otherwise it goes to <see cref="EditCommand"/>. When false is returned, VS passes the key to WPF.
    private bool RunEditCommand(CradleEditCommand edit, bool execute)
    {
        if (FocusedTextBox() is TextBoxBase box)
        {
            RoutedCommand command = edit switch
            {
                CradleEditCommand.Delete => EditingCommands.Delete,
                CradleEditCommand.Copy => ApplicationCommands.Copy,
                CradleEditCommand.Cut => ApplicationCommands.Cut,
                CradleEditCommand.Paste => ApplicationCommands.Paste,
                _ => ApplicationCommands.SelectAll,
            };
            if (!command.CanExecute(null, box))
                return false;
            if (execute)
                command.Execute(null, box);
            return true;
        }

        return EditCommand(edit, execute);
    }

    private void AddUndoCommand(OleMenuCommandService commands, VSConstants.VSStd97CmdID id, bool redo)
    {
        var command = new OleMenuCommand(
            (_, e) => UndoOrRedo(redo, e is OleMenuCmdEventArgs { InValue: int count } && count > 0 ? count : 1, execute: true),
            new CommandID(VSConstants.GUID_VSStandardCommandSet97, (int)id));
        command.BeforeQueryStatus += (sender, _) => ((OleMenuCommand)sender).Enabled = UndoOrRedo(redo, 1, execute: false);
        commands.AddCommand(command);
    }

    // When a text box has focus, undo its text, as if it received Ctrl+Z itself; only when it has nothing to undo is the editor's action undone.
    private bool UndoOrRedo(bool redo, int times, bool execute)
    {
        if (FocusedTextBox() is TextBoxBase box && (redo ? box.CanRedo : box.CanUndo))
        {
            if (execute)
            {
                if (redo)
                    box.Redo();
                else
                    box.Undo();
            }

            return true;
        }

        if (!(redo ? CanRedo : CanUndo))
            return false;
        for (int i = 0; execute && i < times && (redo ? CanRedo : CanUndo); i++)
        {
            if (redo)
                Redo();
            else
                Undo();
        }

        return true;
    }

    private TextBoxBase? FocusedTextBox()
    {
        if (Keyboard.FocusedElement is not TextBoxBase box || Content is not DependencyObject root)
            return null;
        for (DependencyObject? node = box; node != null; node = (node is Visual || node is Visual3D ? VisualTreeHelper.GetParent(node) : null) ?? LogicalTreeHelper.GetParent(node))
        {
            if (node == root)
                return box;
        }

        return null;
    }

    private void SetPath(string path, bool notify)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        bool changed = !SamePath(path, FilePath);
        FilePath = path;
        Watch(path);
        if (changed && notify)
            OnFilePathChanged(path);
    }

    // The editor content has just been brought in line with disk (after a read, save or reload).
    private void AfterDiskSync()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        differsFromDisk = false;
        BusyRetries = 0;
        diskHash = HashOnDisk(FilePath, out _);
        OnDocumentDirtyChanged();
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static byte[]? HashOnDisk(string path, out bool busy)
    {
        busy = false;
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;
            using var sha = SHA256.Create();
            return sha.ComputeHash(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            busy = true;
            return null;
        }
    }

    private void ShowMessage(string message)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        VsShellUtilities.ShowMessageBox(ServiceProvider.GlobalProvider, message, EditorName,
            OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
    }

    // Default file name for the Save As dialog: when the extension is not in FormatList (another file opened with "Open With"), append the first one.
    private string WithListedExtension(string fileName)
    {
        string[] parts = FormatList.Split('\n');
        if (parts.Length < 2)
            return fileName;
        string[] extensions = parts[1].Split(';').Select(p => p.Trim().TrimStart('*')).Where(e => e.StartsWith(".", StringComparison.Ordinal)).ToArray();
        if (extensions.Length == 0 || extensions.Any(e => fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            return fileName;
        return fileName + extensions[0];
    }

    #region File changed outside

    private void Watch(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (fileChangeCookie != 0 && watchedPath != null && SamePath(watchedPath, path))
            return;
        StopWatching();
        if (string.IsNullOrEmpty(path) || Package.GetGlobalService(typeof(SVsFileChangeEx)) is not IVsFileChangeEx fileChange)
            return;

        uint flags = (uint)(_VSFILECHANGEFLAGS.VSFILECHG_Time | _VSFILECHANGEFLAGS.VSFILECHG_Size | _VSFILECHANGEFLAGS.VSFILECHG_Del | _VSFILECHANGEFLAGS.VSFILECHG_Add);
        if (ErrorHandler.Succeeded(fileChange.AdviseFileChange(path, flags, this, out uint cookie)))
        {
            fileChangeCookie = cookie;
            watchedPath = path;
        }
    }

    private void StopWatching()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (fileChangeCookie != 0 && Package.GetGlobalService(typeof(SVsFileChangeEx)) is IVsFileChangeEx fileChange)
            fileChange.UnadviseFileChange(fileChangeCookie);
        fileChangeCookie = 0;
        watchedPath = null;
    }

    private void MarkClosed()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        IsClosed = true;
        StopWatching();
        ExternalChangePrompt.Forget(this);
    }

    public int FilesChanged(uint cChanges, string[] rgpszFile, uint[] rggrfChange)
    {
        // Notifications do not always arrive on the main thread; switch to it before queuing.
        _ = ThreadHelper.JoinableTaskFactory.StartOnIdle(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!IsClosed && ignoreFileChanges == 0)
                ExternalChangePrompt.Queue(this);
        });
        return VSConstants.S_OK;
    }

    public int DirectoryChanged(string pszDirectory) => VSConstants.S_OK;

    /// <summary>Called before and after source control and similar operations change the file; changes in between are not prompted, and on resume the content on disk is treated as known.</summary>
    public int IgnoreFileChanges(int fIgnore)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (fIgnore != 0)
        {
            ignoreFileChanges++;
        }
        else if (ignoreFileChanges > 0 && --ignoreFileChanges == 0)
        {
            diskHash = HashOnDisk(FilePath, out _);
        }

        return VSConstants.S_OK;
    }

    internal DiskState CompareWithDisk()
    {
        byte[]? hash = HashOnDisk(FilePath, out bool busy);
        if (busy)
            return DiskState.Busy;
        if (hash == null)
            return diskHash == null ? DiskState.Unchanged : DiskState.Deleted;
        return diskHash != null && hash.SequenceEqual(diskHash) ? DiskState.Unchanged : DiskState.Changed;
    }

    /// <summary>Reloads from the content on disk. If it cannot be read, shows a prompt and leaves the editor content as is.</summary>
    internal void ReloadFromDisk()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            LoadDocument(FilePath, isReload: true);
        }
        catch (Exception ex) when (!ErrorHandler.IsCriticalException(ex))
        {
            ShowMessage(string.Format(Strings.Editors_CouldnTReloadTheFile, FilePath, ex.Message));
            KeepEditorVersion();
            return;
        }

        AfterDiskSync();
    }

    /// <summary>Does not reload (or the file was deleted but is still open): the current content on disk is treated as known so the same change is not asked about again; the editor is marked modified.</summary>
    internal void KeepEditorVersion()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        differsFromDisk = true;
        BusyRetries = 0;
        diskHash = HashOnDisk(FilePath, out _);
        OnDocumentDirtyChanged();
    }

    internal void CloseWithoutSaving()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (GetService(typeof(SVsWindowFrame)) is IVsWindowFrame frame)
            frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
    }

    #endregion

    #region IVsPersistDocData

    public int GetGuidEditorType(out Guid pClassID)
    {
        pClassID = new Guid(EditorFactoryGuid);
        return VSConstants.S_OK;
    }

    public int IsDocDataDirty(out int pfDirty)
    {
        pfDirty = HasUnsavedChanges ? 1 : 0;
        return VSConstants.S_OK;
    }

    public int SetUntitledDocPath(string pszDocDataPath) => VSConstants.S_OK;

    public int LoadDocData(string pszMkDocument)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!SamePath(FilePath, pszMkDocument))
            LoadFile(pszMkDocument);
        return VSConstants.S_OK;
    }

    /// <summary>Save, Save As and Save Copy all go through IVsUIShell.SaveDocDataToFile, which handles the dialog, read-only files and source control, then calls <see cref="Save"/> to write to disk.</summary>
    public int SaveDocData(VSSAVEFLAGS dwSave, out string pbstrMkDocumentNew, out int pfSaveCanceled)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        pbstrMkDocumentNew = FilePath;
        pfSaveCanceled = 0;

        if (SaveBlockedReason() is string reason)
        {
            ShowMessage(reason);
            pfSaveCanceled = 1;
            return VSConstants.S_OK;
        }

        if (Package.GetGlobalService(typeof(SVsUIShell)) is not IVsUIShell shell)
            return VSConstants.E_FAIL;
        string fileName = dwSave == VSSAVEFLAGS.VSSAVE_Save ? FilePath : WithListedExtension(FilePath);
        return shell.SaveDocDataToFile(dwSave, this, fileName, out pbstrMkDocumentNew, out pfSaveCanceled);
    }

    public int Close()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        MarkClosed();
        return VSConstants.S_OK;
    }

    public int OnRegisterDocData(uint docCookie, IVsHierarchy pHierNew, uint itemidNew)
    {
        this.docCookie = docCookie;
        hierarchy = pHierNew;
        itemId = itemidNew;
        return VSConstants.S_OK;
    }

    public int RenameDocData(uint grfAttribs, IVsHierarchy pHierNew, uint itemidNew, string pszMkDocumentNew)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (pHierNew != null)
        {
            hierarchy = pHierNew;
            itemId = itemidNew;
        }

        SetPath(pszMkDocumentNew, notify: true);
        diskHash = HashOnDisk(FilePath, out _);
        return VSConstants.S_OK;
    }

    public int IsDocDataReloadable(out int pfReloadable)
    {
        pfReloadable = 1;
        return VSConstants.S_OK;
    }

    public int ReloadDocData(uint grfFlags)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ReloadFromDisk();
        return VSConstants.S_OK;
    }

    #endregion

    #region IPersistFileFormat

    public int GetClassID(out Guid pClassID)
    {
        pClassID = new Guid(EditorFactoryGuid);
        return VSConstants.S_OK;
    }

    public int IsDirty(out int pfIsDirty)
    {
        pfIsDirty = HasUnsavedChanges ? 1 : 0;
        return VSConstants.S_OK;
    }

    public int InitNew(uint nFormatIndex) => VSConstants.S_OK;

    public int Load(string pszFilename, uint grfMode, int fReadOnly)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        LoadFile(pszFilename);
        return VSConstants.S_OK;
    }

    /// <summary>Writes to disk. When <paramref name="fRemember"/> is 0, this is "Save Copy".</summary>
    public int Save(string pszFilename, int fRemember, uint nFormatIndex)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string path = string.IsNullOrEmpty(pszFilename) ? FilePath : pszFilename;
        try
        {
            if (fRemember == 0)
            {
                SaveDocumentCopy(path);
                return VSConstants.S_OK;
            }

            SaveDocument(path);
        }
        catch (Exception ex) when (!ErrorHandler.IsCriticalException(ex))
        {
            ShowMessage(ex.Message);
            return VSConstants.E_FAIL;
        }

        SetPath(path, notify: true);
        AfterDiskSync();
        return VSConstants.S_OK;
    }

    public int SaveCompleted(string pszFilename) => VSConstants.S_OK;

    public int GetCurFile(out string ppszFilename, out uint pnFormatIndex)
    {
        ppszFilename = FilePath;
        pnFormatIndex = FileFormat;
        return VSConstants.S_OK;
    }

    public int GetFormatList(out string ppszFormatList)
    {
        ppszFormatList = FormatList;
        return VSConstants.S_OK;
    }

    #endregion
}

/// <summary>Editing commands in the VS Edit menu, matching <see cref="CradleDocumentPane.EditCommand"/>.</summary>
public enum CradleEditCommand
{
    Delete,
    Copy,
    Cut,
    Paste,
    SelectAll,
}

internal enum DiskState
{
    Unchanged,
    Changed,
    Deleted,

    /// <summary>Cannot be read; usually another program is still writing.</summary>
    Busy,
}
