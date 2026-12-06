using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.AI.BehaviorEditor;

[ComVisible(true)]
[Guid("55ED681A-0A69-47B5-89A4-0AF088A9D10E")]
public sealed class CaiEditorPane : CradleDocumentPane
{
    readonly CaiEditorControl control = new CaiEditorControl();

    public CaiEditorPane()
    {
        control.DirtyChanged += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OnDocumentDirtyChanged();
        };
        control.SaveRequested += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            SaveThroughVs();
        };
        control.OpenBehaviorRequested += path =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, path);
        };
    }

    public override object Content => control;

    protected override string EditorFactoryGuid => CaiEditorFactory.GuidString;

    protected override string EditorName => "CradleLoader AI Tree";

    protected override string FormatList => "CradleLoader AI Behavior (*.cai)\n*.cai\n";

    protected override bool IsDocumentDirty => control.IsDirty;

    protected override void LoadDocument(string path, bool isReload) => control.LoadFile(path);

    protected override bool EditCommand(CradleEditCommand command, bool execute) => control.EditCommand(command, execute);

    protected override void SaveDocument(string path) => control.SaveFile(path);

    // 改名后、保存前也要用新路径：行为表按文件所在的项目目录找，旧路径会把改名后的自己当成另一个文件。
    protected override void OnFilePathChanged(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.UpdateFilePath(path);
    }

    protected override string? SaveBlockedReason() => control.SaveBlockedReason;

    protected override bool CanUndo => control.CanUndo;

    protected override bool CanRedo => control.CanRedo;

    protected override void Undo() => control.Undo();

    protected override void Redo() => control.Redo();
}
