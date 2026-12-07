using System.Windows;
using System.Windows.Media;

namespace CradleToolkit.Editors;

/// <summary>
/// Line icons for editor toolbars, menus and buttons: stroked geometry on a 16x16 grid, used with CradleIconStyle (stroke color follows the VS theme text color).
/// In XAML write {x:Static editors:CradleIcons.Save}. Icons for CUI control types are in CuiIconCatalog.
/// </summary>
public static class CradleIcons
{
    public static Geometry Save { get; } = Make("M2,2 H11 L14,5 V14 H2 Z M5,2 V6 H10 V2 M4,10 H12");
    public static Geometry Lightning { get; } = Make("M9,1 L3,9 L7,9 L6,15 L13,6 L9,6 Z");
    public static Geometry Trash { get; } = Make("M4,4 H12 M6,4 V2 H10 V4 M5,4 L6,14 H10 L11,4");
    public static Geometry Unlink { get; } = Make("M3,10 L7,6 M9,10 L13,6");
    public static Geometry DragHandle { get; } = Make("M3,5 H13 M3,8 H13 M3,11 H13");
    public static Geometry Plus { get; } = Make("M8,3 V13 M3,8 H13");
    public static Geometry Close { get; } = Make("M3,3 L13,13 M13,3 L3,13");
    public static Geometry Code { get; } = Make("M5,4 L2,8 L5,12 M11,4 L14,8 L11,12");
    public static Geometry Export { get; } = Make("M3,11 V13 H13 V11 M8,9 V2 M5,5 L8,2 L11,5");
    public static Geometry Import { get; } = Make("M3,11 V13 H13 V11 M8,2 V9 M5,6 L8,9 L11,6");
    public static Geometry Check { get; } = Make("M3,8.5 L6.5,12 L13,4");
    public static Geometry Pencil { get; } = Make("M3,13 L3.6,10.4 L11,3 L13,5 L5.6,12.4 Z M9.5,4.5 L11.5,6.5");
    public static Geometry Image { get; } = Make("M2,3 H14 V13 H2 Z M2,11 L6,7 L9,10 L12,7 L14,9");

    public static Geometry Undo { get; } = Make("M5,3 L2,6 L5,9 M2,6 H10 A3.5,3.5 0 0 1 10,13 H6");
    public static Geometry Redo { get; } = Make("M11,3 L14,6 L11,9 M14,6 H6 A3.5,3.5 0 0 0 6,13 H10");
    public static Geometry Copy { get; } = Make("M5,5 H13 V14 H5 Z M3,11 V2 H10");
    public static Geometry FitView { get; } = Make("M2,6 V2 H6 M10,2 H14 V6 M14,10 V14 H10 M6,14 H2 V10");
    public static Geometry ExpandAll { get; } = Make("M3,3 H13 V13 H3 Z M8,5.5 V10.5 M5.5,8 H10.5");
    public static Geometry CollapseAll { get; } = Make("M3,3 H13 V13 H3 Z M5.5,8 H10.5");
    public static Geometry Arrange { get; } = Make("M6,2 H10 V5 H6 Z M2,11 H6 V14 H2 Z M10,11 H14 V14 H10 Z M8,5 V8 M4,8 H12 M4,8 V11 M12,8 V11");
    public static Geometry Refresh { get; } = Make("M13,8 A5,5 0 1 1 11.5,4.5 M12,1.5 V4.8 H8.7");
    public static Geometry FolderOpen { get; } = Make("M2,4 H6 L7.5,5.5 H14 V13 H2 Z");
    public static Geometry Grid { get; } = Make("M2,2 H14 V14 H2 Z M2,6.7 H14 M2,11.3 H14 M6.7,2 V14 M11.3,2 V14");
    public static Geometry Script { get; } = Make("M3,2 H10 L13,5 V14 H3 Z M10,2 V5 H13 M6.5,8 L5,9.5 L6.5,11 M9.5,8 L11,9.5 L9.5,11");
    public static Geometry Play { get; } = Make("M5,3 L13,8 L5,13 Z");
    public static Geometry ArrowUp { get; } = Make("M8,13 V3 M4,7 L8,3 L12,7");
    public static Geometry ArrowDown { get; } = Make("M8,3 V13 M4,9 L8,13 L12,9");
    public static Geometry Lock { get; } = Make("M4,7 H12 V14 H4 Z M5.5,7 V5 A2.5,2.5 0 0 1 10.5,5 V7");
    public static Geometry Link { get; } = Make("M6.5,9.5 L9.5,6.5 M7,5 L8.5,3.5 A2.5,2.5 0 0 1 12.5,7.5 L11,9 M9,11 L7.5,12.5 A2.5,2.5 0 0 1 3.5,8.5 L5,7");
    public static Geometry Warning { get; } = Make("M8,2 L14.5,13.5 H1.5 Z M8,6 V9.5 M8,11.3 V11.8");

    public static Geometry Search { get; } = Group(
        new EllipseGeometry(new Point(6.8, 6.8), 4.6, 4.6),
        new LineGeometry(new Point(10.3, 10.3), new Point(14, 14)));

    public static Geometry Eye { get; } = Group(
        Geometry.Parse("M1.5,8 Q8,2.5 14.5,8 Q8,13.5 1.5,8 Z"),
        new EllipseGeometry(new Point(8, 8), 2, 2));

    public static Geometry Settings { get; } = Group(
        Geometry.Parse("M2,4 H14 M2,8 H14 M2,12 H14"),
        new EllipseGeometry(new Point(5, 4), 1.6, 1.6),
        new EllipseGeometry(new Point(10.5, 8), 1.6, 1.6),
        new EllipseGeometry(new Point(7, 12), 1.6, 1.6));

    private static Geometry Make(string data)
    {
        Geometry geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    private static Geometry Group(params Geometry[] children)
    {
        var group = new GeometryGroup();
        foreach (Geometry child in children)
            group.Children.Add(child);
        group.Freeze();
        return group;
    }
}
