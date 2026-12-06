using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CradleToolkit.Editors;

namespace CradleToolkit.Map.Editor;

/// <summary>WPF 输入：把屏幕坐标换成地图像素后交给工具方法。中键或按住空格拖动平移，右键松开时弹菜单。</summary>
public sealed partial class MapCanvas
{
    private bool _spaceHeld;
    private bool _panning;
    private Point _panAnchor;

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.ChangedButton == MouseButton.Right) return;

        CaptureMouse();
        Point screen = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && _spaceHeld))
        {
            _panning = true;
            _panAnchor = screen;
        }
        else
        {
            PointerDown(ToMap(screen), e.ChangedButton, Keyboard.Modifiers);
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point screen = e.GetPosition(this);
        if (_panning)
        {
            PanBy(screen - _panAnchor);
            _panAnchor = screen;
        }

        Point map = ToMap(screen);
        CursorMoved?.Invoke(this, new MapCursorEventArgs(new Point(map.X / CellPixels, map.Y / CellPixels)));
        if (!_panning) PointerMove(map, Keyboard.Modifiers);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        // 右键松开不标已处理：WPF 只在右键 MouseUp 没被处理时才发 ContextMenuOpening、弹菜单。
        if (e.ChangedButton == MouseButton.Right) return;
        if (_panning)
        {
            if (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Left) _panning = false;
        }
        else
        {
            PointerUp(ToMap(e.GetPosition(this)), e.ChangedButton, Keyboard.Modifiers);
        }
        ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <summary>
    /// 丢失鼠标捕获（Alt+Tab 切走、模态框抢焦点等）时收尾：结束平移；拖动中已做的编辑保留，只结束这一笔。
    /// 框选直接放弃，不按丢捕获时的位置去选。正常松开时 OnMouseUp 已先结束拖动，_drag 此时为 None，不会重复收尾。
    /// </summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _panning = false;
        if (_drag != DragMode.None) StopDrag();
        InvalidateVisual();
    }

    /// <summary>WPF 在右键松开时触发。菜单按光标位置重建；没有内容时取消弹出。</summary>
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        base.OnContextMenuOpening(e);
        Point cursor = e.CursorLeft >= 0 ? new Point(e.CursorLeft, e.CursorTop) : Mouse.GetPosition(this);
        e.Handled = !UpdateContextMenuAt(ToMap(cursor));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        WheelAt(e.GetPosition(this), e.Delta, Keyboard.Modifiers);
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (IsMouseCaptured) return;
        _cursorMap = null;
        _hover = null;
        CursorMoved?.Invoke(this, new MapCursorEventArgs(null));
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        Key key = CradleKeys.Of(e);
        if (key == Key.Space)
        {
            _spaceHeld = true;
            e.Handled = true;
            return;
        }
        if (KeyCommand(key, Keyboard.Modifiers)) e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (CradleKeys.Of(e) == Key.Space) _spaceHeld = false;
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _spaceHeld = false;
    }

    /// <summary>
    /// 滚轮（delta 为 WPF 的 MouseWheelEventArgs.Delta，每档 120）：纵向滚动，Shift 横向，
    /// Ctrl 以光标为中心缩放。每档滚动 60 屏幕像素。
    /// </summary>
    internal void WheelAt(Point screen, int delta, ModifierKeys modifiers)
    {
        if ((modifiers & ModifierKeys.Control) != 0)
        {
            SetZoom(_zoom * Math.Pow(1.1, delta / 120.0), screen);
            return;
        }

        double step = delta / 2.0;
        _origin = (modifiers & ModifierKeys.Shift) != 0
            ? new Point(_origin.X + step, _origin.Y)
            : new Point(_origin.X, _origin.Y + step);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>按屏幕像素平移视图（中键或空格拖动时每次鼠标移动调用）。</summary>
    internal void PanBy(Vector screenDelta)
    {
        _origin = new Point(_origin.X + screenDelta.X, _origin.Y + screenDelta.Y);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }
}
