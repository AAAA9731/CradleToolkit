using System;
using System.Windows;
using System.Windows.Controls;

namespace CradleToolkit.Editors;

/// <summary>Code entry point for the shared look in CradleTheme.xaml. UI thread only.</summary>
internal static class CradleTheme
{
    public static readonly Uri Source = new("pack://application:,,,/CradleToolkit;component/Editors/CradleTheme.xaml");

    private static ResourceDictionary? dictionary;

    /// <summary>The single dictionary instance shared by the whole extension.</summary>
    public static ResourceDictionary Dictionary => dictionary ??= new ResourceDictionary { Source = Source };

    /// <summary>
    /// Merges the shared dictionary into element.Resources, unless already merged. For elements outside an editor's resource scope:
    /// dialog windows built in code, and context menus that only set PlacementTarget and are not attached to an element's ContextMenu property.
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
        // Implicit styles do not apply to the element that declares them, so set the menu's own style directly.
        if (element is ContextMenu menu && menu.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
            menu.Style = (Style)Dictionary[typeof(ContextMenu)];
    }

    /// <summary>Gets a style from the shared dictionary by x:Key, for example CradleTheme.Style("CradleDialogButtonStyle").</summary>
    public static Style Style(string key) => (Style)Dictionary[key];
}
