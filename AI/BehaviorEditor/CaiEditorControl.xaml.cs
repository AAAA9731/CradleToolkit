#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CradleLoader.AI.Authoring;
using Nodify.Interactivity;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>
/// .cai 编辑器：左边目录，中间 Nodify 画布（自上而下自动排版），右边检查器，下面诊断。
/// 结构操作和撤销都在 <see cref="CaiEditorViewModel"/>；这里只处理鼠标、键盘和菜单。
/// </summary>
public partial class CaiEditorControl : UserControl
{
    const string NodeFormat = "CradleToolkit.Cai.Node";
    const string PaletteFormat = "CradleToolkit.Cai.Palette";
    const string NodeTag = "cai-node";

    // 节点宽 200，两侧各 26 为插入区，中间为子节点区。
    const double EdgeZone = 26;

    readonly CaiEditorViewModel viewModel = new CaiEditorViewModel();
    Point paletteDragStart;
    Point nodeDragStart;
    CaiNodeViewModel? nodeDragCandidate;
    CaiMoveSession? moveSession;
    Point moveStart;
    double moveZoom = 1;
    string? clipboardFallback;

    public CaiEditorControl()
    {
        InitializeComponent();
        DataContext = viewModel;
        Editor.InputGestures = CreateGestures();
        viewModel.DirtyChanged += (_, _) => DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>编辑器的 IsDirty 变化时发出，由 <see cref="CaiEditorPane"/> 转给 VS。</summary>
    public event EventHandler? DirtyChanged;

    /// <summary>"保存"按钮发出，由 <see cref="CaiEditorPane"/> 交给 VS 保存，和 Ctrl+S 一样。</summary>
    public event EventHandler? SaveRequested;

    /// <summary>SubTree 右键 "Open behavior"，参数是被引用行为的 .cai 完整路径。</summary>
    public event Action<string>? OpenBehaviorRequested;

    public CaiEditorViewModel ViewModel => viewModel;
    public bool IsDirty => viewModel.IsDirty;
    public bool CanUndo => viewModel.CanUndo;
    public bool CanRedo => viewModel.CanRedo;
    public void Undo() => viewModel.Undo();
    public void Redo() => viewModel.Redo();

    /// <summary>结构有错误时不能存盘，返回原因；能存时为 null。</summary>
    public string? SaveBlockedReason => viewModel.SaveBlockedReason;

    public void LoadFile(string filePath)
    {
        CaiDocument document = !File.Exists(filePath) || new FileInfo(filePath).Length == 0
            ? CaiEditorViewModel.CreateNew(Path.GetFileNameWithoutExtension(filePath))
            : CaiJson.Load(filePath);
        viewModel.SetSourcePath(filePath);
        viewModel.Load(document);
        RequestFit();
    }

    public void SaveFile(string filePath)
    {
        viewModel.SetSourcePath(filePath);
        CaiJson.Save(filePath, viewModel.PrepareForSave());
        viewModel.MarkSaved();
        viewModel.Revalidate();
    }

    /// <summary>改名之后调：先把新路径告诉视图模型，再重新校验，否则它会把磁盘上改名后的自己当成"别的行为表"。</summary>
    public void UpdateFilePath(string filePath)
    {
        viewModel.SetSourcePath(filePath);
        viewModel.Revalidate();
    }

    // 缩放和平移自己算：Nodify 的 ViewportSize 可能比实际控件大，FitToScreen 会把树画到控件外面。
    public void FitToView()
    {
        Rect extent = Editor.ItemsExtent;
        if (Editor.ActualWidth <= 0 || Editor.ActualHeight <= 0 || extent.Width <= 0) return;
        const double margin = 40;
        double zoom = Math.Min(Editor.ActualWidth / (extent.Width + 2 * margin), Editor.ActualHeight / (extent.Height + 2 * margin));
        zoom = Math.Max(Editor.MinViewportZoom, Math.Min(Editor.MaxViewportZoom, Math.Min(zoom, 1)));
        double visibleWidth = Editor.ActualWidth / zoom;
        double visibleHeight = Editor.ActualHeight / zoom;
        Editor.ViewportZoom = zoom;
        Editor.ViewportLocation = new Point(
            extent.X + extent.Width / 2 - visibleWidth / 2,
            extent.Y + extent.Height / 2 - visibleHeight / 2);
    }

    bool fitPending;

    // Nodify's FitToScreen does nothing while no containers exist, so wait for a frame with item extents.
    void RequestFit()
    {
        if (fitPending) return;
        fitPending = true;
        CompositionTarget.Rendering += FitWhenLaidOut;
    }

    void FitWhenLaidOut(object? sender, EventArgs e)
    {
        if (Editor.ActualWidth <= 0 || Editor.ItemsExtent.Width <= 0) return;
        CompositionTarget.Rendering -= FitWhenLaidOut;
        fitPending = false;
        FitToView();
    }

    /// <summary>平移用中键，右键留给菜单；Ctrl+滚轮缩放，滚轮上下平移。</summary>
    static EditorGestures CreateGestures()
    {
        var gestures = new EditorGestures();
        gestures.Editor.Pan.Value = new Nodify.Interactivity.MouseGesture(MouseAction.MiddleClick);
        gestures.Editor.ZoomModifierKey = ModifierKeys.Control;
        gestures.Editor.PanWithMouseWheel = true;
        return gestures;
    }

    // ---------- 工具栏 ----------

    void Undo_Click(object sender, RoutedEventArgs e) => viewModel.Undo();
    void Redo_Click(object sender, RoutedEventArgs e) => viewModel.Redo();
    void Fit_Click(object sender, RoutedEventArgs e) => FitToView();
    void ExpandAll_Click(object sender, RoutedEventArgs e)
    {
        viewModel.SetCollapsedAll(false);
        RequestFit();
    }

    void CollapseAll_Click(object sender, RoutedEventArgs e)
    {
        viewModel.SetCollapsedAll(true);
        RequestFit();
    }
    void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    void PaletteSearch_TextChanged(object sender, TextChangedEventArgs e)
        => viewModel.FilterPalette(((TextBox)sender).Text);

    // ---------- 键盘 ----------

    void Root_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && wireSession != null)
        {
            CancelWire();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && moveSession != null)
        {
            CancelMove();
            e.Handled = true;
            return;
        }
        if (IsTextInput(Keyboard.FocusedElement)) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            DeleteNodes(SelectedIds());
        }
        else if (ctrl && e.Key == Key.C)
        {
            CopySelected();
        }
        else if (ctrl && e.Key == Key.X)
        {
            CutSelected();
        }
        else if (ctrl && e.Key == Key.V)
        {
            PasteFromClipboard(viewModel.SelectedNode?.Id);
        }
        else if (ctrl && e.Key == Key.D0)
        {
            FitToView();
        }
        else
        {
            return;
        }
        e.Handled = true;
    }

    static bool IsTextInput(object? focused) => focused is TextBoxBase || focused is ComboBox;

    // ---------- 画布鼠标：选择、拖动位置、点输出点折叠 ----------

    void Editor_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        nodeDragStart = e.GetPosition(Editor);
        if (IsOutputPoint(e.OriginalSource))
        {
            BeginOutputPress(e.OriginalSource);
            // 标成已处理：不然 Nodify 同时开始框选，松手时命中测试落在框选的覆盖层上，找不到下面的节点。
            e.Handled = true;
            return;
        }
        wireCandidate = null;
        FrameworkElement? element = NodeElementAt(nodeDragStart);
        nodeDragCandidate = element?.DataContext as CaiNodeViewModel;
    }

    void Editor_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (moveSession != null)
        {
            MoveTo(e.GetPosition(Editor));
            return;
        }
        if (wireSession != null)
        {
            UpdateWireAt(e.GetPosition(Editor));
            return;
        }
        if (wireCandidate != null)
        {
            Point from = e.GetPosition(Editor);
            if (e.LeftButton != MouseButtonState.Pressed || !IsBeyondThreshold(nodeDragStart, from)) return;
            CaiNodeViewModel source = wireCandidate;
            wireCandidate = null;
            BeginWireFrom(source, from);
            return;
        }
        if (nodeDragCandidate == null || e.LeftButton != MouseButtonState.Pressed) return;
        Point point = e.GetPosition(Editor);
        if (!IsBeyondThreshold(nodeDragStart, point)) return;

        CaiNodeViewModel dragged = nodeDragCandidate;
        nodeDragCandidate = null;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            // Shift 拖：改挂和插入，走放置判定。
            if (dragged.IsRoot) return;
            viewModel.SelectOnly(dragged.Id);
            DragDrop.DoDragDrop(Editor, new DataObject(NodeFormat, dragged.Id), DragDropEffects.Move);
            ClearDropMarkers();
            return;
        }
        StartMove(dragged, point);
    }

    /// <summary>开始拖动位置。被拖的节点在多选里时拖全部选中的节点，否则只拖它自己。</summary>
    void StartMove(CaiNodeViewModel dragged, Point point)
    {
        List<string> ids;
        if (viewModel.SelectedNodes.Contains(dragged))
        {
            ids = SelectedIds();
        }
        else
        {
            viewModel.SelectOnly(dragged.Id);
            ids = new List<string> { dragged.Id };
        }
        CaiMoveSession? session = viewModel.BeginMove(ids);
        if (session == null) return;
        moveSession = session;
        moveStart = nodeDragStart;
        moveZoom = Editor.ViewportZoom;
        Mouse.Capture(Editor);
        MoveTo(point);
    }

    /// <summary>位置拖动中：按鼠标相对按下点的位移更新节点。画布坐标 = 屏幕位移 / 缩放。</summary>
    void MoveTo(Point point)
    {
        if (moveSession == null) return;
        viewModel.UpdateMove(moveSession, MoveDelta(point));
    }

    Vector MoveDelta(Point point)
        => new Vector((point.X - moveStart.X) / moveZoom, (point.Y - moveStart.Y) / moveZoom);

    void Editor_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        nodeDragCandidate = null;
        if (wireSession != null)
        {
            FinishWire(e.GetPosition(Editor));
            return;
        }
        if (wireCandidate != null)
        {
            CaiNodeViewModel output = wireCandidate;
            wireCandidate = null;
            if (output.OutputFilled) viewModel.SetCollapsed(output.Id, !output.IsCollapsed);
            return;
        }
        if (moveSession == null) return;
        CaiMoveSession session = moveSession;
        Vector delta = MoveDelta(e.GetPosition(Editor));
        moveSession = null;
        Mouse.Capture(null);
        if (viewModel.EndMove(session, delta)) Report($"Moved {session.Moved.Count} node(s).", false);
    }

    void Editor_LostMouseCapture(object sender, MouseEventArgs e)
    {
        // 这个事件会冒泡：开始拖动时把捕获从节点容器拿到 Editor，容器失去捕获也会传到这里，那不算拖动丢了鼠标。
        if (!ReferenceEquals(e.OriginalSource, Editor)) return;
        if (moveSession != null) CancelMove();
        if (wireSession != null) CancelWire();
    }

    /// <summary>取消位置拖动（Esc 或丢失鼠标捕获）。节点回到拖动前的位置。</summary>
    void CancelMove()
    {
        if (moveSession == null) return;
        moveSession = null;
        Mouse.Capture(null);
        viewModel.CancelMove();
        Report("Move cancelled.", false);
    }

    // ---------- 拖放 ----------

    void Palette_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => paletteDragStart = e.GetPosition(null);

    void Palette_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (!IsBeyondThreshold(paletteDragStart, e.GetPosition(null))) return;
        if (PaletteList.SelectedItem is not CaiPaletteItem item) return;
        DragDrop.DoDragDrop(PaletteList, new DataObject(PaletteFormat, item), DragDropEffects.Copy);
    }

    void Palette_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PaletteList.SelectedItem is not CaiPaletteItem item) return;
        string? parentId = viewModel.SelectedNode?.Id;
        if (parentId == null)
        {
            Report("Select a node first. Double-click adds the palette node as its last child.", true);
            return;
        }
        bool ok = viewModel.TryAddChild(parentId, item.Descriptor, out string message);
        Report(message, !ok);
    }

    void Editor_DragOver(object sender, DragEventArgs e)
    {
        ClearDropMarkers();
        e.Handled = true;
        string? movingId = e.Data.GetData(NodeFormat) as string;
        bool fromPalette = e.Data.GetData(PaletteFormat) is CaiPaletteItem;
        if (movingId == null && !fromPalette)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        FrameworkElement? element = NodeElementAt(e.GetPosition(Editor));
        if (element == null)
        {
            e.Effects = fromPalette ? DragDropEffects.Copy : DragDropEffects.None;
            Report(fromPalette
                ? "Release to add a free node here."
                : "Drop onto a node: its centre adds a last child, its left or right edge inserts beside it.", false);
            return;
        }

        var node = (CaiNodeViewModel)element.DataContext;
        CaiDropPosition position = PositionIn(element, e.GetPosition(element));
        CaiDropPlan plan = viewModel.PlanDrop(movingId, node.Id, position);
        node.DropMarker = plan.IsValid ? MarkerFor(position) : CaiDropMarker.Rejected;
        e.Effects = plan.IsValid
            ? (movingId != null ? DragDropEffects.Move : DragDropEffects.Copy)
            : DragDropEffects.None;
        Report(plan.IsValid ? plan.Message : "Rejected: " + plan.Message, !plan.IsValid);
    }

    void Editor_DragLeave(object sender, DragEventArgs e) => ClearDropMarkers();

    void Editor_Drop(object sender, DragEventArgs e)
    {
        ClearDropMarkers();
        e.Handled = true;
        string? movingId = e.Data.GetData(NodeFormat) as string;
        var palette = e.Data.GetData(PaletteFormat) as CaiPaletteItem;
        FrameworkElement? element = NodeElementAt(e.GetPosition(Editor));
        if (element == null)
        {
            if (palette != null) DropPaletteOnBlank(e, palette);
            else Report("Nothing dropped: drop onto a node.", true);
            return;
        }

        var node = (CaiNodeViewModel)element.DataContext;
        CaiDropPosition position = PositionIn(element, e.GetPosition(element));
        string message;
        bool ok = false;
        if (movingId != null)
            ok = viewModel.TryDrop(movingId, null, node.Id, position, out message);
        else if (palette != null)
            ok = viewModel.TryDrop(null, palette.Descriptor, node.Id, position, out message);
        else
            message = string.Empty;
        Report(ok ? message : "Rejected: " + message, !ok);
    }

    void ClearDropMarkers()
    {
        foreach (CaiNodeViewModel node in viewModel.Nodes)
            node.DropMarker = CaiDropMarker.None;
    }

    /// <summary>element 是否在某个节点元素（带 <see cref="NodeTag"/>）里面。</summary>
    static bool IsInsideNode(DependencyObject? element)
    {
        for (DependencyObject? current = element; current != null; current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement fe && Equals(fe.Tag, NodeTag)) return true;
            if (current is Nodify.NodifyEditor) return false;
        }
        return false;
    }

    /// <summary>离鼠标最近的节点元素（沿可视树往上找带 <see cref="NodeTag"/> 的元素）。</summary>
    /// <summary>该点下的节点。逐个命中往下找，取第一个属于节点的：上面可能盖着 Nodify 的覆盖层（框选框等）。</summary>
    FrameworkElement? NodeElementAt(Point editorPoint)
    {
        FrameworkElement? found = null;
        VisualTreeHelper.HitTest(Editor, null, result =>
        {
            for (DependencyObject? current = result.VisualHit; current != null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is FrameworkElement element && Equals(element.Tag, NodeTag) && element.DataContext is CaiNodeViewModel)
                {
                    found = element;
                    return HitTestResultBehavior.Stop;
                }
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(editorPoint));
        return found;
    }

    static CaiDropPosition PositionIn(FrameworkElement element, Point local)
    {
        if (local.X < EdgeZone) return CaiDropPosition.Before;
        if (local.X > element.ActualWidth - EdgeZone) return CaiDropPosition.After;
        return CaiDropPosition.Child;
    }

    static CaiDropMarker MarkerFor(CaiDropPosition position) => position switch
    {
        CaiDropPosition.Before => CaiDropMarker.Before,
        CaiDropPosition.After => CaiDropMarker.After,
        _ => CaiDropMarker.Child,
    };

    static bool IsBeyondThreshold(Point from, Point to)
        => Math.Abs(to.X - from.X) > SystemParameters.MinimumHorizontalDragDistance ||
           Math.Abs(to.Y - from.Y) > SystemParameters.MinimumVerticalDragDistance;

    // ---------- 检查器 ----------

    void NodeText_LostFocus(object sender, RoutedEventArgs e) => CommitNodeText(sender);

    void NodeText_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitNodeText(sender);
        e.Handled = true;
    }

    void CommitNodeText(object sender)
    {
        if (sender is not FrameworkElement { DataContext: CaiNodeViewModel node }) return;
        if (!viewModel.TrySetNodeText(node.Id, NameBox.Text, DescriptionBox.Text, out string message))
            Report(message, true);
    }

    void PortText_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitPortText(sender);
        e.Handled = true;
    }

    void PortText_LostFocus(object sender, RoutedEventArgs e) => CommitPortText(sender);

    void CommitPortText(object sender)
    {
        if (sender is not TextBox box || box.DataContext is not CaiPortRowViewModel row) return;
        BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
        row.CommitText();
    }

    void BehaviorPick_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedItem: CaiBehaviorOption option, DataContext: CaiPortRowViewModel row }) return;
        row.Text = option.Id;
        row.CommitBehavior();
    }

    void PortRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CaiPortRowViewModel row }) row.Remove();
    }

    void AttributeText_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
        CommitAttributes();
    }

    void AttributeType_DropDownClosed(object sender, EventArgs e)
    {
        if (sender is ComboBox box && box.DataContext is CaiAttributeRowViewModel row &&
            box.SelectedItem is string type && row.TypeName != type)
        {
            row.TypeName = type;
            CommitAttributes();
        }
    }

    void AttributeRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CaiAttributeRowViewModel row }) return;
        viewModel.RemoveAttributeRow(row);
        CommitAttributes();
    }

    void AttributeAdd_Click(object sender, RoutedEventArgs e) => viewModel.AddAttributeRow();

    void CommitAttributes()
    {
        if (!viewModel.TrySetBehaviorAttributes(out string message)) Report(message, true);
    }

    void Diagnostics_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiagnosticsList.SelectedItem is not CaiDiagnosticItem { NodeId: not null } item) return;
        CaiNodeViewModel? node = viewModel.FindNode(item.NodeId);
        if (node == null) return;
        viewModel.SelectOnly(node.Id);
        Editor.BringIntoView(new Rect(node.Location, new Size(CaiNodeViewModel.Width, CaiNodeViewModel.Height)));
    }

    // ---------- 删除、复制、粘贴 ----------

    List<string> SelectedIds() => viewModel.SelectedNodes.OfType<CaiNodeViewModel>().Select(n => n.Id).ToList();

    /// <summary>删除节点和子树。子树超过一个节点时先确认。</summary>
    void DeleteNodes(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0) return;
        int total = ids.Sum(id => viewModel.SubtreeSize(id));
        if (total > 1 &&
            MessageBox.Show($"Delete {ids.Count} node(s) and their children? {total} node(s) in total will be removed.",
                "Delete nodes", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        bool ok = viewModel.TryDelete(ids, out string message);
        Report(message, !ok);
    }

    bool CopyNode(string id)
    {
        string? text = viewModel.CopySubtree(id);
        if (text == null) return false;
        SetClipboard(text);
        Report($"Copied {viewModel.SubtreeSize(id)} node(s).", false);
        return true;
    }

    void CopySelected()
    {
        CaiNodeViewModel? node = viewModel.SelectedNode;
        if (node == null) Report("Select a node to copy.", true);
        else CopyNode(node.Id);
    }

    void CutSelected()
    {
        CaiNodeViewModel? node = viewModel.SelectedNode;
        if (node == null)
        {
            Report("Select a node to cut.", true);
            return;
        }
        CutNode(node.Id);
    }

    void CutNode(string id)
    {
        if (viewModel.IsRoot(id))
        {
            Report("The root cannot be cut.", true);
            return;
        }
        if (CopyNode(id)) DeleteNodes(new List<string> { id });
    }

    /// <summary>粘贴为 <paramref name="parentId"/> 的最后一个子节点；为 null 时粘成游离子树。</summary>
    void PasteFromClipboard(string? parentId)
    {
        bool ok = viewModel.TryPaste(parentId, GetClipboardText(), out string message);
        if (ok && parentId == null) message += " It is detached until you attach it or delete it.";
        Report(message, !ok);
    }

    void SetClipboard(string text)
    {
        clipboardFallback = text;
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            Report("The clipboard is busy. The copy is kept in the editor; paste again.", true);
        }
    }

    string? GetClipboardText()
    {
        try
        {
            if (Clipboard.ContainsText()) return Clipboard.GetText();
        }
        catch (ExternalException)
        {
            return clipboardFallback;
        }
        return clipboardFallback;
    }

    // ---------- 状态 ----------

    /// <summary>在状态栏显示结果；错误用 CradleStatusErrorStyle（VS 的验证错误色）。</summary>
    void Report(string text, bool isError)
    {
        viewModel.SetStatus(text);
        StatusBlock.Style = (Style)FindResource(isError ? "CradleStatusErrorStyle" : "CradleStatusTextStyle");
    }
}
