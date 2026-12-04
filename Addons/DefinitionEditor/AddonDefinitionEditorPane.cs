using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;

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

    protected override string EditorName => "Addon Definition Editor";

    protected override string FormatList => "CradleLoader Addons Definition (*.citem;*.cplugin;*.cskill)\n*.citem;*.cplugin;*.cskill\n";

    protected override bool IsDocumentDirty => control.ViewModel.IsDirty;

    protected override void LoadDocument(string path, bool isReload) => control.LoadFromFile(path);

    protected override void SaveDocument(string path) => control.SaveToFile(path);

    // 读不出来的文件编辑器只读，不存，免得覆盖原文。
    protected override string? SaveBlockedReason() => control.ViewModel.IsReadOnly
        ? $"{Path.GetFileName(FilePath)} couldn't be read ({control.ViewModel.StatusMessage}), so it isn't saved over."
        : null;
}
