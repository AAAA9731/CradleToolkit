using System.Globalization;
using System.Windows.Media;

namespace CradleToolkit.Map.Rendering;

/// <summary>Converts .cmap color strings to WPF colors.</summary>
public static class MapColors
{
    /// <summary>
    /// Parses #RRGGBB or #RRGGBBAA; returns transparent when the format is wrong.
    /// WPF's ColorConverter uses #AARRGGBB, so this parses by hand.
    /// </summary>
    public static Color Parse(string text)
    {
        string hex = (text ?? "").Trim().TrimStart('#');
        if (hex.Length != 6 && hex.Length != 8) return Colors.Transparent;
        if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
            return Colors.Transparent;

        if (hex.Length == 6) value = (value << 8) | 0xFF;
        byte r = (byte)(value >> 24);
        byte g = (byte)(value >> 16);
        byte b = (byte)(value >> 8);
        byte a = (byte)value;
        return Color.FromArgb(a, r, g, b);
    }
}
