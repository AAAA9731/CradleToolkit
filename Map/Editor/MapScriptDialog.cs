using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.PlatformUI;

namespace CradleToolkit.Map.Editor;

/// <summary>编辑地图脚本（原版 .cmd 事件脚本语言原文）的对话框。确定后由调用方写回文档，算一步撤销。</summary>
internal sealed class MapScriptDialog : DialogWindow
{
    private readonly TextBox _text = new TextBox();

    public MapScriptDialog(string mapKey, string script)
    {
        Title = "地图脚本 - " + mapKey;
        Width = 760;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CradleTheme.Apply(this);
        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);

        // 和别的对话框一个样子：标题、灰字说明、内容、右下角按钮。
        var root = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };
        var title = new TextBlock { Text = "地图脚本", Style = CradleTheme.Style("CradleDialogTitleStyle") };
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);
        var note = new TextBlock
        {
            Text = "用游戏自己的事件脚本语言编写（原版地图旁边的 .cmd 文件）。"
                 + "玩家进入这张地图时，CradleLoader 会把它保存为 m2d/" + mapKey + ".cmd 供游戏读取。"
                 + "用 %DEFINE_ON_POINT <layer>..<key> 把事件绑定到标记点。留空表示没有脚本。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 12),
            Style = CradleTheme.Style("CradleCaptionStyle"),
        };
        DockPanel.SetDock(note, Dock.Top);
        root.Children.Add(note);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        // OK 不设成默认按钮：框里按回车是换行。
        var ok = new Button { Content = "确定", IsDefault = false, Style = CradleTheme.Style("CradleDialogButtonStyle") };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new Thickness(8, 0, 0, 0), Style = CradleTheme.Style("CradleDialogButtonStyle") };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        _text.Style = CradleTheme.Style("CradleKeyTextBoxStyle");
        _text.Text = script;
        _text.AcceptsReturn = true;
        _text.AcceptsTab = true;
        _text.FontFamily = new FontFamily("Consolas");
        _text.TextWrapping = TextWrapping.NoWrap;
        _text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _text.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        root.Children.Add(_text);

        Content = root;
        Loaded += (_, _) => _text.Focus();
    }

    /// <summary>编辑后的脚本；换行统一成 \n。</summary>
    public string Script => _text.Text.Replace("\r\n", "\n");
}
