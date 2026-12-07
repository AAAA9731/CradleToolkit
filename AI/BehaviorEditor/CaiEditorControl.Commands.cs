#nullable enable
using System.Collections.Generic;
using System.Windows.Input;
using CradleToolkit.Editors;

namespace CradleToolkit.AI.BehaviorEditor;

public partial class CaiEditorControl
{
    /// <summary>
    /// VS Edit commands (Delete, Ctrl+C/X/V and the Edit menu) applied to nodes. When an input box has focus the pane base class already hands them to it;
    /// not handled while a combo box has focus or while dragging/drawing a wire; returns false so VS passes the key to WPF as usual.
    /// </summary>
    internal bool EditCommand(CradleEditCommand command, bool execute)
    {
        if (moveSession != null || wireSession != null || IsTextInput(Keyboard.FocusedElement)) return false;
        CaiNodeViewModel? selected = viewModel.SelectedNode;
        switch (command)
        {
            case CradleEditCommand.Delete:
                List<string> ids = SelectedIds();
                if (ids.Count == 0) return false;
                if (execute) DeleteNodes(ids);
                return true;
            case CradleEditCommand.Copy:
                if (selected == null) return false;
                if (execute) CopyNode(selected.Id);
                return true;
            case CradleEditCommand.Cut:
                if (selected == null || viewModel.IsRoot(selected.Id)) return false;
                if (execute) CutNode(selected.Id);
                return true;
            case CradleEditCommand.Paste:
                if (GetClipboardText() == null) return false;
                if (execute) PasteFromClipboard(selected?.Id);
                return true;
            default:
                return false;
        }
    }
}
