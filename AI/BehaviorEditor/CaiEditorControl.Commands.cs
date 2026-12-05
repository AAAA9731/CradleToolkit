#nullable enable
using System.Collections.Generic;
using System.Windows.Input;
using CradleToolkit.Editors;

namespace CradleToolkit.AI.BehaviorEditor;

public partial class CaiEditorControl
{
    /// <summary>
    /// VS 的 Edit 命令（Delete、Ctrl+C/X/V 和 Edit 菜单）落到节点上。焦点在输入框时窗格基类已交给输入框；
    /// 焦点在下拉框、或正在拖动/拉线时不接，返回 false 让 VS 照常把键交给 WPF。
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
