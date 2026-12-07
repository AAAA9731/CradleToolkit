using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using CradleToolkit.Editors;

namespace CradleToolkit.Cui.CuiVisualEditor.Controls
{
    /// <summary>
    /// Line icons for CUI control types: stroked geometry on a 16x16 grid (used with IconPathStyle; stroke color follows the VS theme text color).
    /// In XAML use {x:Static controls:CuiIconCatalog.Text} directly; to get one by element type use <see cref="ElementTypeToIconConverter"/>. General icons are in <see cref="CradleIcons"/>.
    /// </summary>
    public static class CuiIconCatalog
    {

        public static Geometry Button { get; } = Geometry.Parse("M2,5 H14 V11 H2 Z");
        public static Geometry Text { get; } = Geometry.Parse("M3,4 H13 M8,4 V12");
        public static Geometry LineBreak { get; } = Geometry.Parse("M11,3 V9 H4 M6,7 L4,9 L6,11");
        public static Geometry Separator { get; } = Geometry.Parse("M2,8 H14");
        public static Geometry ButtonMulti { get; } = Geometry.Parse("M2,2 H7 V7 H2 Z M9,2 H14 V7 H9 Z M2,9 H7 V14 H2 Z M9,9 H14 V14 H9 Z");
        public static Geometry Checks { get; } = Geometry.Parse("M2,2 H12 V12 H2 Z M4,7 L7,10 L11,4");
        public static Geometry ColorCell { get; } = Geometry.Parse("M2,2 H14 V14 H2 Z M2,14 L14,2");
        public static Geometry Custom { get; } = Geometry.Parse("M2,2 H14 V14 H2 Z M4,5 L4,11 M6,4 L6,12 M9,9 L11,7 L9,5 M11,7 H14");
        public static Geometry Fallback { get; } = Geometry.Parse("M2,2 H14 V14 H2 Z");
        public static Geometry StateFlow { get; } = Geometry.Parse("M2,8 H9 M6,4 L10,8 L6,12 M11,3 H14 V6 M11,10 H14 V13");

        public static Geometry Radio { get; } = BuildGroup(
            new EllipseGeometry(new Point(8, 8), 6, 6),
            new EllipseGeometry(new Point(8, 8), 2, 2));

        public static Geometry Slider { get; } = BuildGroup(
            new LineGeometry(new Point(2, 8), new Point(14, 8)),
            new EllipseGeometry(new Point(10, 8), 2.2, 2.2));

        public static Geometry Input { get; } = BuildGroup(
            new RectangleGeometry(new Rect(2, 4, 12, 8)),
            new LineGeometry(new Point(5, 6), new Point(5, 10)));

        public static Geometry NumCounter { get; } = BuildGroup(
            new RectangleGeometry(new Rect(2, 4, 5, 8)),
            new RectangleGeometry(new Rect(9, 4, 5, 8)));


        public static Geometry ForElementType(CuiElementType type)
        {
            switch (type)
            {
                case CuiElementType.Button: return Button;
                case CuiElementType.Text: return Text;
                case CuiElementType.LineBreak: return LineBreak;
                case CuiElementType.Separator: return Separator;
                case CuiElementType.ButtonMulti: return ButtonMulti;
                case CuiElementType.Checks: return Checks;
                case CuiElementType.Radio: return Radio;
                case CuiElementType.Slider: return Slider;
                case CuiElementType.Input: return Input;
                case CuiElementType.NumCounter: return NumCounter;
                case CuiElementType.ColorCell: return ColorCell;
                case CuiElementType.Image: return CradleIcons.Image;
                case CuiElementType.Custom: return Custom;
                case CuiElementType.ListBegin:
                case CuiElementType.ListEnd: return ButtonMulti;
                case CuiElementType.SearchBar: return CradleIcons.Search;
                case CuiElementType.CanvasBegin:
                case CuiElementType.CanvasEnd:
                case CuiElementType.PanelBegin:
                case CuiElementType.PanelEnd: return ButtonMulti;
                default: return Fallback;
            }
        }

        private static Geometry BuildGroup(params Geometry[] children)
        {
            var group = new GeometryGroup();
            foreach (var child in children)
                group.Children.Add(child);
            return group;
        }
    }

    public class ElementTypeToIconConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is CuiElementType type ? CuiIconCatalog.ForElementType(type) : null;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
