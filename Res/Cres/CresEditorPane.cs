using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Res.Cres;

[ComVisible(true)]
[Guid("4f7c2e18-93ab-4d65-8e2f-1b6a0c5d9e74")]
public sealed class CresEditorPane : CradleDocumentPane
{
    private readonly CresEditorControl control = new CresEditorControl();

    public CresEditorPane()
    {
        control.ViewModel.PropertyChanged += (_, args) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (args.PropertyName == nameof(CresEditorViewModel.IsDirty))
            {
                OnDocumentDirtyChanged();
            }
        };
        control.SaveRequested += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            SaveThroughVs();
        };
    }

    public override object Content => control;

    protected override string EditorFactoryGuid => CresEditorFactory.GuidString;

    protected override string EditorName => Strings.Res_ResourceEditor;

    protected override string FormatList => Strings.Res_CradleLoaderResourceListCresCres;

    protected override bool IsDocumentDirty => control.ViewModel.IsDirty;

    protected override void LoadDocument(string path, bool isReload) => control.LoadFromFile(path, isReload);

    protected override void SaveDocument(string path) => control.SaveToFile(path);

    protected override bool EditCommand(CradleEditCommand command, bool execute) => control.EditCommand(command, execute);

    protected override bool CanUndo => control.ViewModel.CanUndo;

    protected override bool CanRedo => control.ViewModel.CanRedo;

    protected override void Undo() => control.Undo();

    protected override void Redo() => control.Redo();

    protected override void OnFilePathChanged(string path) => control.UpdateFilePath(path);

    // Do not save when the file could not be read (read-only), so the original is not overwritten.
    protected override string? SaveBlockedReason() => control.ViewModel.IsReadOnly
        ? string.Format(Strings.Res_CouldnTBeReadSoIt, Path.GetFileName(FilePath), control.ViewModel.StatusMessage)
        : null;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            control.Close();
        }

        base.Dispose(disposing);
    }
}
