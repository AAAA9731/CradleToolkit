using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Magic.DefinitionEditor;

/// <summary>Document pane of the <c>.cmagic</c> editor.</summary>
[ComVisible(true)]
[Guid("6f2c9a41-4d8b-4a1e-9c4f-2f5a7b0d1e63")]
public sealed class CmagicEditorPane : CradleDocumentPane
{
    private readonly CmagicEditorControl control = new CmagicEditorControl();

    public CmagicEditorPane()
    {
        control.ViewModel.PropertyChanged += (_, e) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (e.PropertyName == nameof(CmagicEditorViewModel.IsDirty))
            {
                OnDocumentDirtyChanged();
            }
        };
    }

    public override object Content => control;

    protected override string EditorFactoryGuid => CmagicEditorFactory.GuidString;

    protected override string EditorName => "Magic Definition Editor";

    protected override string FormatList => "CradleLoader Magic Definition (*.cmagic)\n*.cmagic\n";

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

    // Don't save when unreadable (read-only), to avoid overwriting the original; also not when numbers or custom properties are invalid (SaveProblem), to avoid silently saving 0.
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
