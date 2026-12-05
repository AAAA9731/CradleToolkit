using System.Globalization;
using System.Windows.Media;

namespace CradleToolkit.Map.Rendering;

/// <summary>.cmap 颜色串转 WPF 颜色。</summary>
public static class MapColors
{
    /// <summary>
    /// 解析 #RRGGBB 或 #RRGGBBAA；格式不对时返回透明色。
    /// WPF 的 ColorConverter 用 #AARRGGBB，所以这里手动解析。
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
