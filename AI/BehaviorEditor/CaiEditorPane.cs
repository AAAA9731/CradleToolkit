using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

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

    protected override string EditorName => Strings.AI_CradleLoaderAITree2;

    protected override string FormatList => Strings.AI_CradleLoaderAIBehaviorCaiCai;

    protected override bool IsDocumentDirty => control.IsDirty;

    protected override void LoadDocument(string path, bool isReload) => control.LoadFile(path);

    protected override bool EditCommand(CradleEditCommand command, bool execute) => control.EditCommand(command, execute);

    protected override void SaveDocument(string path) => control.SaveFile(path);

    // Use the new path after a rename even before saving: the behavior table is found by the file's project folder, and the old path would treat the renamed self as another file.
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
