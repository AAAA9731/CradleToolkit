using System;
using System.Windows;
using System.Windows.Controls;

namespace CradleToolkit.Editors;

/// <summary>共用外观 CradleTheme.xaml 在代码里的入口。只能在 UI 线程用。</summary>
internal static class CradleTheme
{
    public static readonly Uri Source = new("pack://application:,,,/CradleToolkit;component/Editors/CradleTheme.xaml");

    private static ResourceDictionary? dictionary;

    /// <summary>整个扩展共用的一份字典实例。</summary>
    public static ResourceDictionary Dictionary => dictionary ??= new ResourceDictionary { Source = Source };

    /// <summary>
    /// 把共用字典合并进 element.Resources，已经合并过就不再加。用在不在编辑器资源范围里的元素上：
    /// 代码建的对话框窗口，以及只设了 PlacementTarget、没挂在元素 ContextMenu 属性上的右键菜单。
    /// </summary>
    public static void Apply(FrameworkElement element)
    {
        bool merged = false;
        foreach (ResourceDictionary existing in element.Resources.MergedDictionaries)
        {
            if (ReferenceEquals(existing, Dictionary) || existing.Source == Source)
            {
                merged = true;
                break;
            }
        }
        if (!merged)
            element.Resources.MergedDictionaries.Add(Dictionary);
        // 隐式样式不作用在声明它的元素自己身上：菜单本身的样式直接设。
        if (element is ContextMenu menu && menu.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
            menu.Style = (Style)Dictionary[typeof(ContextMenu)];
    }

    /// <summary>按 x:Key 取共用字典里的样式，比如 CradleTheme.Style("CradleDialogButtonStyle")。</summary>
    public static Style Style(string key) => (Style)Dictionary[key];
}
