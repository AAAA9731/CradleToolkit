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

namespace CradleToolkit.Editors;

/// <summary>
/// 双击 .cui、.clang 等文件打开的自定义编辑器共用的文档窗格，文档数据和视图是同一个对象。行为照 VS 对 .cs 的处理：
/// 保存、另存为走 VS（只读文件、源代码管理、另存为对话框由 VS 处理，存完 VS 照常跑生成器）；标签页上的 * 跟着脏标记；
/// 文件在 VS 外面被改、被删时提示重新载入（见 <see cref="ExternalChangePrompt"/>）；编辑 &gt; 撤消、重做（Ctrl+Z、Ctrl+Y）落到编辑器上。
/// </summary>
[ComVisible(true)]
public abstract class CradleDocumentPane : WindowPane, IVsPersistDocData, IPersistFileFormat, IVsFileChangeEvents, IVsDocDataFileChangeControl
{
    private const uint FileFormat = 0;

    private uint docCookie;
    private IVsHierarchy? hierarchy;
    private uint itemId = VSConstants.VSITEMID_NIL;
    private bool reportedDirty;

    // 外面改了文件却没重新载入、或者文件被删了还留在编辑器里时为 true：编辑器里的和盘上的不一样，标成改过，关的时候 VS 会问要不要存。
    private bool differsFromDisk;

    private uint fileChangeCookie;
    private string? watchedPath;
    private int ignoreFileChanges;

    // 最近一次读盘、存盘时文件内容的哈希，文件不存在时为 null。变更通知来了先比内容，没变（包括自己存盘引起的通知）就不提示。
    private byte[]? diskHash;

    protected CradleDocumentPane() : base(null)
    {
    }

    /// <summary>正在编辑的文件的完整路径。</summary>
    public string FilePath { get; private set; } = string.Empty;

    internal bool IsClosed { get; private set; }

    /// <summary>读文件时出 IO 错误（多半是别的程序还在写）的连续次数，<see cref="ExternalChangePrompt"/> 用来决定还要不要再等。</summary>
    internal int BusyRetries { get; set; }

    internal bool HasUnsavedChanges => IsDocumentDirty || differsFromDisk;

    protected abstract string EditorFactoryGuid { get; }

    /// <summary>提示框标题，例如 "CUI Editor"。</summary>
    protected abstract string EditorName { get; }

    /// <summary>另存为对话框里的文件类型，格式同 <see cref="IPersistFileFormat.GetFormatList"/>："说明\n*.ext\n"，几个扩展名用分号隔开。</summary>
    protected abstract string FormatList { get; }

    protected abstract bool IsDocumentDirty { get; }

    /// <summary>把文件读进编辑器。<paramref name="isReload"/> 为 true 时是文件在外面被改之后重新载入。读不了时抛异常。</summary>
    protected abstract void LoadDocument(string path, bool isReload);

    /// <summary>写盘并把编辑器标成没改过，之后编辑的就是 <paramref name="path"/>。出错时抛异常，由这里提示。</summary>
    protected abstract void SaveDocument(string path);

    /// <summary>VS 的"保存副本"：写到 <paramref name="path"/>，编辑的还是原来的文件，脏标记不变。</summary>
    protected virtual void SaveDocumentCopy(string path) => throw new NotSupportedException(EditorName + " can't save a copy of the file.");

    /// <summary>不能存盘的原因（比如打开时没读出来的文件，存了会覆盖原文），保存时提示并取消。能存时为 null。</summary>
    protected virtual string? SaveBlockedReason() => null;

    /// <summary>文件改名、另存为之后调，<see cref="FilePath"/> 已经是新路径。</summary>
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
    /// 编辑器自己的删除、复制、剪切、粘贴、全选。焦点不在输入框里时调用：键盘和 Edit 菜单都走这里。
    /// <paramref name="execute"/> 为 false 时只返回现在能不能做（决定菜单项启用与否），不改动任何东西。
    /// 返回 false 时命令不启用，VS 照常把按键交给 WPF。
    /// </summary>
    protected virtual bool EditCommand(CradleEditCommand command, bool execute) => false;

    /// <summary>编辑器的脏标记变了时调，更新标签页上的 *。</summary>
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

    /// <summary>编辑器里自己的"保存"按钮调：和 Ctrl+S 一样走 VS 的保存。</summary>
    protected void SaveThroughVs()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (docCookie != 0 && Package.GetGlobalService(typeof(SVsRunningDocumentTable)) is IVsRunningDocumentTable table)
            table.SaveDocuments((uint)__VSRDTSAVEOPTIONS.RDTSAVEOPT_ForceSave, hierarchy, itemId, docCookie);
    }

    /// <summary>编辑器工厂建好窗格后调，VS 之后的 <see cref="LoadDocData"/> 对同一个文件不再读第二遍。</summary>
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

        // 工具栏上的撤消、重做按钮是 MultiLevel 的那两个，菜单和快捷键是另外两个。
        AddUndoCommand(commands, VSConstants.VSStd97CmdID.Undo, redo: false);
        AddUndoCommand(commands, VSConstants.VSStd97CmdID.MultiLevelUndo, redo: false);
        AddUndoCommand(commands, VSConstants.VSStd97CmdID.Redo, redo: true);
        AddUndoCommand(commands, VSConstants.VSStd97CmdID.MultiLevelRedo, redo: true);

        // 这五个是 VS 的 Edit 命令，Delete、Ctrl+C/X/V/A 会先走到这里，所以要自己注册。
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
        // 做不了时报"不支持"而不只是"禁用"：VS 照旧往下找别的处理者、把键交给 WPF，和没注册时一样。
        command.BeforeQueryStatus += (sender, _) =>
        {
            var self = (OleMenuCommand)sender;
            bool handled = RunEditCommand(edit, execute: false);
            self.Supported = handled;
            self.Enabled = handled;
        };
        commands.AddCommand(command);
    }

    // 输入框有焦点时由输入框执行，状态跟它能不能做一致；其它情况交给 <see cref="EditCommand"/>。返回 false 时 VS 把键交给 WPF。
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

    // 输入框拿着焦点时撤销框里的文字，和它自己收到 Ctrl+Z 时一样；框里没有可撤销的才撤销编辑器的操作。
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

    // 编辑器内容刚和盘上一致（读盘、存盘、重新载入之后）。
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

    // 另存为对话框的默认文件名：扩展名不在 FormatList 里时（用"打开方式"打开的别的文件）补上第一个。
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

    #region 文件在外面被改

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
        // 通知不一定在主线程上来，回到主线程再排队。
        _ = ThreadHelper.JoinableTaskFactory.StartOnIdle(() =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!IsClosed && ignoreFileChanges == 0)
                ExternalChangePrompt.Queue(this);
        });
        return VSConstants.S_OK;
    }

    public int DirectoryChanged(string pszDirectory) => VSConstants.S_OK;

    /// <summary>源代码管理等操作改文件前后调；忽略期间的改动不提示，恢复时把盘上的内容当成已知的。</summary>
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

    /// <summary>按盘上的内容重新载入。读不了时提示，编辑器内容不动。</summary>
    internal void ReloadFromDisk()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            LoadDocument(FilePath, isReload: true);
        }
        catch (Exception ex) when (!ErrorHandler.IsCriticalException(ex))
        {
            ShowMessage($"{FilePath}\n\nCouldn't reload the file: {ex.Message}");
            KeepEditorVersion();
            return;
        }

        AfterDiskSync();
    }

    /// <summary>不重新载入（或者文件删了还留着）：盘上现在的内容当成已知的，同一次改动不再问；编辑器标成改过。</summary>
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

    /// <summary>保存、另存为、保存副本都交给 IVsUIShell.SaveDocDataToFile，它处理完对话框、只读和源代码管理再调 <see cref="Save"/> 写盘。</summary>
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

    /// <summary>写盘。<paramref name="fRemember"/> 为 0 时是"保存副本"。</summary>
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

/// <summary>VS Edit 菜单里的编辑命令，对应 <see cref="CradleDocumentPane.EditCommand"/>。</summary>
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

    /// <summary>读不了，多半是别的程序还在写。</summary>
    Busy,
}
