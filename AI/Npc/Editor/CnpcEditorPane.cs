using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.AI.Npc.Editor;

[ComVisible(true)]
[Guid("b214e874-3cdd-4dfc-8679-6641c40b8a85")]
public sealed class CnpcEditorPane : CradleDocumentPane
{
    private readonly CnpcEditorControl control = new CnpcEditorControl();

    public CnpcEditorPane()
    {
        control.ViewModel.PropertyChanged += (_, args) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (args.PropertyName == nameof(CnpcEditorViewModel.IsDirty))
            {
                OnDocumentDirtyChanged();
            }
        };
    }

    public override object Content => control;

    protected override string EditorFactoryGuid => CnpcEditorFactory.GuidString;

    protected override string EditorName => "NPC Editor";

    protected override string FormatList => "CradleLoader NPC Definition (*.cnpc)\n*.cnpc\n";

    protected override bool IsDocumentDirty => control.ViewModel.IsDirty;

    protected override bool CanUndo => control.ViewModel.CanUndo;

    protected override bool CanRedo => control.ViewModel.CanRedo;

    protected override void Undo()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.ViewModel.Undo();
    }

    protected override void Redo()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.ViewModel.Redo();
    }

    protected override void LoadDocument(string path, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.LoadFromFile(path, isReload);
    }

    protected override void SaveDocument(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.SaveToFile(path);
    }

    protected override void OnFilePathChanged(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.UpdateFilePath(path);
    }

    // 读不出来（只读）时不保存，免得覆盖原文；有字段填错（Id、数字）时也不保存，免得悄悄存成旧值。
    protected override string? SaveBlockedReason()
    {
        if (control.ViewModel.IsReadOnly)
        {
            return $"{Path.GetFileName(FilePath)} couldn't be read ({control.ViewModel.StatusMessage}), so it isn't saved over.";
        }

        return control.ViewModel.SaveProblem.Length > 0
            ? $"{Path.GetFileName(FilePath)} isn't saved. {control.ViewModel.SaveProblem}"
            : null;
    }
}
