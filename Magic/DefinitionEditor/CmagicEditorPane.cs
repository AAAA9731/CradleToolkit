using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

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

    protected override string EditorName => Strings.Magic_MagicDefinitionEditor;

    protected override string FormatList => Strings.Magic_CradleLoaderMagicDefinitionCmagicCmagic;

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
            return string.Format(Strings.Magic_CouldnTBeReadSoIt, Path.GetFileName(FilePath), control.ViewModel.StatusMessage);
        }

        return control.ViewModel.SaveProblem.Length > 0
            ? string.Format(Strings.Magic_IsnTSaved, Path.GetFileName(FilePath), control.ViewModel.SaveProblem)
            : null;
    }
}
