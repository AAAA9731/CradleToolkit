using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.DefinitionEditor;

[ComVisible(true)]
[Guid("6abf6d5a-e1f4-4507-beba-ae8e8b73bdfa")]
public sealed class AddonDefinitionEditorPane : CradleDocumentPane
{
    private readonly AddonDefinitionEditorControl control = new AddonDefinitionEditorControl();

    public AddonDefinitionEditorPane()
    {
        control.ViewModel.PropertyChanged += (_, args) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (args.PropertyName == nameof(AddonDefinitionEditorViewModel.IsDirty))
            {
                OnDocumentDirtyChanged();
            }
        };
    }

    public override object Content => control;

    protected override string EditorFactoryGuid => AddonDefinitionEditorFactory.GuidString;

    protected override string EditorName => Strings.Addons_AddonDefinitionEditor;

    protected override string FormatList => Strings.Addons_CradleLoaderAddonsDefinitionCitemCpluginCskill;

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

    protected override void SaveDocument(string path) => control.SaveToFile(path);

    protected override void OnFilePathChanged(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.UpdateFilePath(path);
    }

    // While recording a trigger key, all keys go to the recorder so VS does not treat them as shortcuts (Ctrl+G, F5 and so on).
    protected override bool PreProcessMessage(ref System.Windows.Forms.Message m)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!control.ViewModel.IsRecordingTrigger)
        {
            return base.PreProcessMessage(ref m);
        }

        switch (m.Msg)
        {
            case 0x0100: // WM_KEYDOWN
            case 0x0104: // WM_SYSKEYDOWN
            case 0x0101: // WM_KEYUP
            case 0x0105: // WM_SYSKEYUP
            {
                bool down = m.Msg == 0x0100 || m.Msg == 0x0104;
                string? name = AddonKeyRecorder.FromVirtualKey((int)m.WParam.ToInt64(), m.LParam.ToInt64());
                if (down && name == "Escape")
                {
                    control.ViewModel.CancelRecording();
                }
                else if (name != null)
                {
                    control.ViewModel.RecordKey(name, down);
                }

                return true;
            }
            case 0x0102: // WM_CHAR
            case 0x0106: // WM_SYSCHAR
                return true;
            default:
                return base.PreProcessMessage(ref m);
        }
    }

    // Do not save when the file could not be read (read-only), so the original is not overwritten; also do not save when a number is invalid (SaveProblem), so it is not silently saved as the default.
    protected override string? SaveBlockedReason()
    {
        if (control.ViewModel.IsReadOnly)
        {
            return string.Format(Strings.Addons_CouldnTBeReadSoIt, Path.GetFileName(FilePath), control.ViewModel.StatusMessage);
        }

        return control.ViewModel.SaveProblem.Length > 0
            ? string.Format(Strings.Addons_IsnTSaved, Path.GetFileName(FilePath), control.ViewModel.SaveProblem)
            : null;
    }
}
