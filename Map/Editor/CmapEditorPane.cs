using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using System.Runtime.InteropServices;

namespace CradleToolkit.Map.Editor;

[ComVisible(true)]
[Guid("D887C233-10B2-4A9F-B260-B1254980754D")]
public sealed class CmapEditorPane : CradleDocumentPane
{
    private readonly CmapEditorControl _control = new CmapEditorControl();

    public CmapEditorPane()
    {
        _control.DirtyChanged += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OnDocumentDirtyChanged();
        };
        _control.SaveRequested += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            SaveThroughVs();
        };
    }

    public override object Content => _control;

    protected override string EditorFactoryGuid => CmapEditorFactory.GuidString;

    protected override string EditorName => "CMap Blueprint";

    protected override string FormatList => "CradleLoader Map (*.cmap)\n*.cmap\n";

    protected override bool IsDocumentDirty => _control.IsDirty;

    protected override void LoadDocument(string path, bool isReload) => _control.LoadFile(path);

    protected override void SaveDocument(string path) => _control.SaveFile(path);
}
