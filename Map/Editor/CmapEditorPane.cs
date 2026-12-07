using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using System.Runtime.InteropServices;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor;

[ComVisible(true)]
[Guid("D887C233-10B2-4A9F-B260-B1254980754D")]
public sealed class CmapEditorPane : CradleDocumentPane
{
    private readonly MapEditorControl _control = new MapEditorControl();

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

    protected override string EditorName => Strings.Map_CMapEditor2;

    protected override string FormatList => Strings.Map_CradleLoaderMapCmapCmap;

    protected override bool IsDocumentDirty => _control.IsDirty;

    protected override bool CanUndo => _control.CanUndo;

    protected override bool CanRedo => _control.CanRedo;

    protected override void Undo() => _control.Undo();

    protected override void Redo() => _control.Redo();

    protected override bool EditCommand(CradleEditCommand command, bool execute) => _control.EditCommand(command, execute);

    protected override void LoadDocument(string path, bool isReload) => _control.LoadFile(path);

    protected override void SaveDocument(string path) => _control.SaveFile(path);

    // After a rename the C# events button must point to the new .cmap.cs (MapCodeBehind.OnRenamed has already renamed the file), so the path follows.
    protected override void OnFilePathChanged(string path) => _control.UpdateFilePath(path);
}
