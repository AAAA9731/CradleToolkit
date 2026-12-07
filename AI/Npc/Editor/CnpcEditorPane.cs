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

    protected override string EditorName => "NPC 编辑器";

    protected override string FormatList => "CradleLoader NPC 定义 (*.cnpc)\n*.cnpc\n";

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

    // Do not save when unreadable (read-only), so the original is not overwritten; also do not save when fields are invalid (Id, numbers), so old values are not saved silently.
    protected override string? SaveBlockedReason()
    {
        if (control.ViewModel.IsReadOnly)
        {
            return $"{Path.GetFileName(FilePath)} 无法读取（{control.ViewModel.StatusMessage}），因此不会保存覆盖它。";
        }

        return control.ViewModel.SaveProblem.Length > 0
            ? $"{Path.GetFileName(FilePath)} 没有保存。 {control.ViewModel.SaveProblem}"
            : null;
    }
}
