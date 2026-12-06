using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using System.Runtime.InteropServices;

namespace CradleToolkit.Map.Editor;

[ComVisible(true)]
[Guid("D887C233-10B2-4A9F-B260-B1254980754D")]
public sealed class CmapEditorPane : CradleDocumentPane
{
    private readonly MapEditorControl _control = new MapEditorControl();

    public CmapEditorPane()
    {
        _control.DirtyChanged += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OnDocumentDirtyChanged();
        };
        _control.SaveRequested += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            SaveThroughVs();
        };
    }

    public override object Content => _control;

    protected override string EditorFactoryGuid => CmapEditorFactory.GuidString;

    protected override string EditorName => "CMap Editor";

    protected override string FormatList => "CradleLoader Map (*.cmap)\n*.cmap\n";

    protected override bool IsDocumentDirty => _control.IsDirty;

    protected override bool CanUndo => _control.CanUndo;

    protected override bool CanRedo => _control.CanRedo;

    protected override void Undo() => _control.Undo();

    protected override void Redo() => _control.Redo();

    protected override bool EditCommand(CradleEditCommand command, bool execute) => _control.EditCommand(command, execute);

    protected override void LoadDocument(string path, bool isReload) => _control.LoadFile(path);

    protected override void SaveDocument(string path) => _control.SaveFile(path);

    // 改名后 C# 事件按钮要指向新的 .cmap.cs（MapCodeBehind.OnRenamed 已经改了文件名），所以路径要跟着走。
    protected override void OnFilePathChanged(string path) => _control.UpdateFilePath(path);
}
