using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Crafting;

/// <summary>Document pane for .cct: saving, the dirty marker, undo/redo and external change prompts are handled by <see cref="CradleDocumentPane"/>.</summary>
[ComVisible(true)]
[Guid("a3d8f1e6-5b2c-4e7a-8d90-14c6b7f2e5a8")]
public sealed class CctEditorPane : CradleDocumentPane
{
    private readonly CctEditorControl control = new CctEditorControl();

    public CctEditorPane()
    {
        control.ViewModel.PropertyChanged += (_, args) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (args.PropertyName == nameof(CctEditorViewModel.IsDirty))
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

    protected override string EditorFactoryGuid => CctEditorFactory.GuidString;

    protected override string EditorName => Strings.Crafting_CraftTableEditor;

    protected override string FormatList => Strings.Crafting_CradleLoaderCraftTableCctCct;

    protected override bool IsDocumentDirty => control.ViewModel.IsDirty;

    protected override void LoadDocument(string path, bool isReload) => control.LoadFromFile(path, isReload);

    protected override void SaveDocument(string path) => control.SaveToFile(path);

    protected override void OnFilePathChanged(string path) => control.UpdateFilePath(path);

    // A file that could not be read when opened is read-only and not saved, so the original is not overwritten.
    protected override string? SaveBlockedReason() => control.ViewModel.IsReadOnly
        ? string.Format(Strings.Crafting_CouldnTBeReadSoIt, Path.GetFileName(FilePath), control.ViewModel.StatusMessage)
        : null;

    protected override bool CanUndo => control.ViewModel.CanUndo;

    protected override bool CanRedo => control.ViewModel.CanRedo;

    protected override void Undo() => control.ViewModel.Undo();

    protected override void Redo() => control.ViewModel.Redo();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            control.Close();
        }

        base.Dispose(disposing);
    }
}
