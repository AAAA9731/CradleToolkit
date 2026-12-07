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
/// .cai editor: catalog on the left, Nodify canvas in the middle (automatic top-down layout), inspector on the right, diagnostics below.
/// Structural operations and undo live in <see cref="CaiEditorViewModel"/>; this class only handles mouse, keyboard and menus.
/// </summary>
public partial class CaiEditorControl : UserControl
{
    const string NodeFormat = "CradleToolkit.Cai.Node";
    const string PaletteFormat = "CradleToolkit.Cai.Palette";
    const string NodeTag = "cai-node";

    // Nodes are 200 wide; 26 on each side is the insertion zone, the middle is the child zone.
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

    /// <summary>Raised when the editor's IsDirty changes; <see cref="CaiEditorPane"/> forwards it to VS.</summary>
    public event EventHandler? DirtyChanged;

    /// <summary>Raised by the Save button; <see cref="CaiEditorPane"/> hands it to VS to save, same as Ctrl+S.</summary>
    public event EventHandler? SaveRequested;

    /// <summary>"Open behavior" in a SubTree's context menu; the argument is the full .cai path of the referenced behavior.</summary>
    public event Action<string>? OpenBehaviorRequested;

    public CaiEditorViewModel ViewModel => viewModel;
    public bool IsDirty => viewModel.IsDirty;
    public bool CanUndo => viewModel.CanUndo;
    public bool CanRedo => viewModel.CanRedo;
    public void Undo() => viewModel.Undo();
    public void Redo() => viewModel.Redo();

    /// <summary>Returns why saving is blocked when the structure has errors; null when saving is possible.</summary>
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

    /// <summary>Called after a rename: tells the view model the new path first, then revalidates; otherwise it would take its renamed self on disk as "another behavior table".</summary>
    public void UpdateFilePath(string filePath)
    {
        viewModel.SetSourcePath(filePath);
        viewModel.Revalidate();
    }

    // Zoom and pan are computed here: Nodify's ViewportSize may be larger than the actual control, and FitToScreen would draw the tree outside the control.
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

    /// <summary>Middle button pans, right button is for menus; Ctrl+wheel zooms, wheel pans vertically.</summary>
    static EditorGestures CreateGestures()
    {
        var gestures = new EditorGestures();
        gestures.Editor.Pan.Value = new Nodify.Interactivity.MouseGesture(MouseAction.MiddleClick);
        gestures.Editor.ZoomModifierKey = ModifierKeys.Control;
        gestures.Editor.PanWithMouseWheel = true;
        return gestures;
    }

    // ---------- Toolbar ----------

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

    // ---------- Keyboard ----------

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

    // ---------- Canvas mouse: select, drag positions, click output points to collapse ----------

    void Editor_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        nodeDragStart = e.GetPosition(Editor);
        if (IsOutputPoint(e.OriginalSource))
        {
            BeginOutputPress(e.OriginalSource);
            // Mark as handled: otherwise Nodify also starts a box selection, and on release the hit test lands on the selection overlay and misses the node below.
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
            // Shift-drag: reattach and insert, through the placement checks.
            if (dragged.IsRoot) return;
            viewModel.SelectOnly(dragged.Id);
            DragDrop.DoDragDrop(Editor, new DataObject(NodeFormat, dragged.Id), DragDropEffects.Move);
            ClearDropMarkers();
            return;
        }
        StartMove(dragged, point);
    }

    /// <summary>Starts dragging positions. When the dragged node is in a multi-selection, drags all selected nodes; otherwise only itself.</summary>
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

    /// <summary>During a position drag: updates nodes by the mouse offset from the press point. Canvas offset = screen offset / zoom.</summary>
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
        // This event bubbles: starting a drag moves capture from the node container to the Editor, and the container losing capture also arrives here; that does not mean the drag lost the mouse.
        if (!ReferenceEquals(e.OriginalSource, Editor)) return;
        if (moveSession != null) CancelMove();
        if (wireSession != null) CancelWire();
    }

    /// <summary>Cancels a position drag (Esc or lost mouse capture). Nodes return to their positions before the drag.</summary>
    void CancelMove()
    {
        if (moveSession == null) return;
        moveSession = null;
        Mouse.Capture(null);
        viewModel.CancelMove();
        Report("Move cancelled.", false);
    }

    // ---------- Drag and drop ----------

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

    /// <summary>Whether element is inside a node element (one with <see cref="NodeTag"/>).</summary>
    static bool IsInsideNode(DependencyObject? element)
    {
        for (DependencyObject? current = element; current != null; current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement fe && Equals(fe.Tag, NodeTag)) return true;
            if (current is Nodify.NodifyEditor) return false;
        }
        return false;
    }

    /// <summary>The nearest node element to the mouse (walks up the visual tree for an element with <see cref="NodeTag"/>).</summary>
    /// <summary>The node under the point. Hit-tests downward and takes the first one that belongs to a node: Nodify overlays (selection box etc.) may lie on top.</summary>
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

    // ---------- Inspector ----------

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

    void ParameterText_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
        CommitParameters();
    }

    void ParameterType_DropDownClosed(object sender, EventArgs e)
    {
        if (sender is ComboBox box && box.DataContext is CaiParameterRowViewModel row &&
            box.SelectedItem is string type && row.TypeName != type)
        {
            row.TypeName = type;
            CommitParameters();
        }
    }

    void ParameterRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CaiParameterRowViewModel row }) return;
        viewModel.RemoveParameterRow(row);
        CommitParameters();
    }

    void ParameterAdd_Click(object sender, RoutedEventArgs e) => viewModel.AddParameterRow();

    void CommitParameters()
    {
        if (!viewModel.TrySetBehaviorParameters(out string message)) Report(message, true);
    }

    void Diagnostics_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiagnosticsList.SelectedItem is not CaiDiagnosticItem { NodeId: not null } item) return;
        CaiNodeViewModel? node = viewModel.FindNode(item.NodeId);
        if (node == null) return;
        viewModel.SelectOnly(node.Id);
        Editor.BringIntoView(new Rect(node.Location, new Size(CaiNodeViewModel.Width, CaiNodeViewModel.Height)));
    }

    // ---------- Delete, copy, paste ----------

    List<string> SelectedIds() => viewModel.SelectedNodes.OfType<CaiNodeViewModel>().Select(n => n.Id).ToList();

    /// <summary>Deletes nodes and their subtrees. Asks first when a subtree has more than one node.</summary>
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

    /// <summary>Pastes as the last child of <paramref name="parentId"/>; as a detached subtree when null.</summary>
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

    // ---------- Status ----------

    /// <summary>Shows a result in the status bar; errors use CradleStatusErrorStyle (VS's validation error color).</summary>
    void Report(string text, bool isError)
    {
        viewModel.SetStatus(text);
        StatusBlock.Style = (Style)FindResource(isError ? "CradleStatusErrorStyle" : "CradleStatusTextStyle");
    }
}
