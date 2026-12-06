#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nodify;
using Nodify.Events;
using Nodify.Interactivity;
using CradleToolkit.Editors;

namespace CradleToolkit.Map.Connections;

/// <summary>
/// .cmapc 编辑器：上面是 Nodify 画布（每张 .cmap 一个节点，接口之间拉线），下面是诊断列表。
/// 数据和规则都在 <see cref="CmapcGraphViewModel"/>；这里只处理鼠标、键盘和按钮。右键菜单在 CmapcEditorControl.Menus.cs。
/// </summary>
public partial class CmapcEditorControl : UserControl
{
    private readonly CmapcGraphViewModel graph = new CmapcGraphViewModel();
    private const int MaxFitAttempts = 20;
    private bool fitPending;
    private int fitAttempts;

    public CmapcEditorControl()
    {
        InitializeComponent();
        DataContext = graph;
        Editor.InputGestures = CreateGestures();
        graph.StateChanged += (_, _) => DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>脏标记、撤销状态变了时发出，由 <see cref="CmapcEditorPane"/> 转给 VS。</summary>
    public event EventHandler? DirtyChanged;

    /// <summary>"保存"按钮发出，由 <see cref="CmapcEditorPane"/> 交给 VS 保存，和 Ctrl+S 一样。</summary>
    public event EventHandler? SaveRequested;

    /// <summary>右键菜单的"Open map"，参数是 .cmap 的完整路径。</summary>
    public event Action<string>? OpenMapRequested;

    public CmapcGraphViewModel Graph => graph;

    public bool IsDirty => graph.IsDirty;

    public bool CanUndo => graph.CanUndo;

    public bool CanRedo => graph.CanRedo;

    public void Undo() => graph.Undo();

    public void Redo() => graph.Redo();

    /// <summary>读不了原文件时不能存盘，存了会覆盖它；返回原因。能存时为 null。</summary>
    public string? SaveBlockedReason => graph.LoadError.Length == 0 ? null : "This file can't be read, so it can't be saved: " + graph.LoadError;

    public void LoadFile(string filePath, bool isReload)
    {
        graph.Load(filePath, isReload);
        RequestFit();
    }

    public void SaveFile(string filePath) => graph.Save(filePath);

    // ---------- 工具栏 ----------

    private void Undo_Click(object sender, RoutedEventArgs e) => graph.Undo();

    private void Redo_Click(object sender, RoutedEventArgs e) => graph.Redo();

    private void AutoArrange_Click(object sender, RoutedEventArgs e)
    {
        graph.AutoArrange();
        RequestFit();
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => FitToView();

    private void Reload_Click(object sender, RoutedEventArgs e) => graph.ReloadMaps();

    private void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    // ---------- 画布 ----------

    /// <summary>拖动节点结束时 Nodify 发出，位置变了就记一步撤销。</summary>
    private void Editor_ItemsMoved(object sender, ItemsMovedEventArgs e) => graph.NodesMoved();

    /// <summary>诊断行双击：选中它对应的连线。</summary>
    private void Diagnostics_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox list && list.SelectedItem is CmapcDiagnosticItem { Link: { } link })
        {
            graph.SelectedLinks.Clear();
            graph.SelectedLinks.Add(link);
        }
    }

    /// <summary>VS 的 Delete 命令：删除选中的连线。没有选中连线时返回 false。</summary>
    public bool EditCommand(CradleEditCommand command, bool execute)
    {
        if (command != CradleEditCommand.Delete || graph.SelectedLinks.Count == 0 || Keyboard.FocusedElement is ComboBox) return false;
        if (execute) graph.DeleteLinks(graph.SelectedLinks.ToList());
        return true;
    }

    private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is ComboBox) return;
        Key key = CradleKeys.Of(e);
        if (key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!EditCommand(CradleEditCommand.Delete, execute: false)) return;
            EditCommand(CradleEditCommand.Delete, execute: true);
        }
        else if (key == Key.D0 && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FitToView();
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    // 缩放和平移自己算：Nodify 的 ViewportSize 可能比实际控件大，FitToScreen 会把图画到控件外面。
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

    // Nodify 在没有容器时 FitToScreen 什么也不做，所以等布局出来、有了接口的范围再缩放；最多等几帧。
    private void RequestFit()
    {
        if (fitPending || graph.Nodes.Count == 0) return;
        fitPending = true;
        fitAttempts = 0;
        CompositionTarget.Rendering += FitWhenLaidOut;
    }

    private void FitWhenLaidOut(object? sender, EventArgs e)
    {
        if (Editor.ActualWidth <= 0 || Editor.ItemsExtent.Width <= 0)
        {
            if (++fitAttempts < MaxFitAttempts) return;
        }
        else
        {
            FitToView();
        }

        CompositionTarget.Rendering -= FitWhenLaidOut;
        fitPending = false;
    }

    /// <summary>平移用中键，右键留给菜单；Ctrl+滚轮缩放，滚轮上下平移。</summary>
    private static EditorGestures CreateGestures()
    {
        var gestures = new EditorGestures();
        gestures.Editor.Pan.Value = new Nodify.Interactivity.MouseGesture(MouseAction.MiddleClick);
        gestures.Editor.ZoomModifierKey = ModifierKeys.Control;
        gestures.Editor.PanWithMouseWheel = true;
        return gestures;
    }
}
