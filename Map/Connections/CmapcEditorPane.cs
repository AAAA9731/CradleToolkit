using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Connections;

[ComVisible(true)]
[Guid("821ac649-70ee-4a1c-86d3-e5c44c230836")]
public sealed class CmapcEditorPane : CradleDocumentPane
{
    private readonly CmapcEditorControl control = new CmapcEditorControl();

    public CmapcEditorPane()
    {
        control.DirtyChanged += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OnDocumentDirtyChanged();
        };
        control.SaveRequested += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            SaveThroughVs();
        };
        control.OpenMapRequested += path =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, path);
        };
    }

    public override object Content => control;

    protected override string EditorFactoryGuid => CmapcEditorFactory.GuidString;

    protected override string EditorName => Strings.Map_CMapConnections2;

    protected override string FormatList => Strings.Map_CradleLoaderMapConnectionsCmapcCmapc;

    protected override bool IsDocumentDirty => control.IsDirty;

    protected override string? SaveBlockedReason() => control.SaveBlockedReason;

    protected override bool CanUndo => control.CanUndo;

    protected override bool CanRedo => control.CanRedo;

    protected override void Undo() => control.Undo();

    protected override void Redo() => control.Redo();

    protected override bool EditCommand(CradleEditCommand command, bool execute) => control.EditCommand(command, execute);

    protected override void LoadDocument(string path, bool isReload) => control.LoadFile(path, isReload);

    protected override void SaveDocument(string path) => control.SaveFile(path);

    // After a rename or Save As, the path the connection graph keeps follows: the check for other .cmapc files in the project and file names in errors use it.
    protected override void OnFilePathChanged(string path) => control.Graph.FilePath = path;
}
