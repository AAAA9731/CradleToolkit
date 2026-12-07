using System;
using System.Collections.Generic;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>按钮皮肤在编辑器里怎么画；运行时用的是原版的皮肤类，这里只是近似。</summary>
internal enum CuiSkinKind
{
    Normal,
    NormalDark,
    Row,
    RowDark,
    Tab,
    CheckBox,
    CheckBoxDark,
    Radio,
    Toggle,
    Mini,
    MiniDark,
    Link,
    Popper,
    Transparent,
    KeyCap,
    Icon,
}

/// <summary>一种原版按钮皮肤：Skin 里填的字符串、面板里显示的名字、预览画法、文字是否居中。</summary>
internal sealed class CuiSkin
{
    public CuiSkin(string key, string displayName, CuiSkinKind kind, bool centered = false)
    {
        Key = key;
        DisplayName = displayName;
        Kind = kind;
        Centered = centered;
    }

    public string Key { get; }
    public string DisplayName { get; }
    public CuiSkinKind Kind { get; }
    public bool Centered { get; }
}

/// <summary>
/// 原版按钮皮肤：.cui 的 Button 生成 <c>designer.addButton</c>，建的是 <c>nel.aBtnNel</c>，皮肤按字符串在
/// <c>aBtnNel.makeButtonSkin</c> 里选，那里没有的再交给 <c>XX.aBtn.makeButtonSkin</c>。这里列的都是两处真有的键。
/// </summary>
internal static class CuiSkinCatalog
{
    public static readonly IReadOnlyList<CuiSkin> Buttons = new[]
    {
        new CuiSkin("normal", "按钮", CuiSkinKind.Normal, centered: true),
        new CuiSkin("normal_dark", "按钮（深色）", CuiSkinKind.NormalDark, centered: true),
        new CuiSkin("row", "行（列表项）", CuiSkinKind.Row),
        new CuiSkin("row_center", "行（居中）", CuiSkinKind.Row, centered: true),
        new CuiSkin("row_dark", "行（深色）", CuiSkinKind.RowDark),
        new CuiSkin("row_dark_center", "行（深色，居中）", CuiSkinKind.RowDark, centered: true),
        new CuiSkin("row_tab", "页签", CuiSkinKind.Tab, centered: true),
        new CuiSkin("row_toggle", "带开关的行", CuiSkinKind.Toggle),
        new CuiSkin("checkbox", "勾选框", CuiSkinKind.CheckBox),
        new CuiSkin("checkbox_small", "勾选框（小）", CuiSkinKind.CheckBox),
        new CuiSkin("checkbox_dark", "勾选框（深色）", CuiSkinKind.CheckBoxDark),
        new CuiSkin("radio", "单选点", CuiSkinKind.Radio),
        new CuiSkin("mini", "小按钮", CuiSkinKind.Mini, centered: true),
        new CuiSkin("mini_dark", "小按钮（深色）", CuiSkinKind.MiniDark, centered: true),
        new CuiSkin("mini_sort", "小排序按钮", CuiSkinKind.Mini, centered: true),
        new CuiSkin("url", "链接", CuiSkinKind.Link),
        new CuiSkin("mini_link", "链接（小）", CuiSkinKind.Link),
        new CuiSkin("popper", "弹出选择框", CuiSkinKind.Popper),
        new CuiSkin("transparent", "纯文字（无边框）", CuiSkinKind.Transparent),
        new CuiSkin("kadomaru_icon", "圆角图标", CuiSkinKind.Icon, centered: true),
        new CuiSkin("keycon_label", "按键标签", CuiSkinKind.KeyCap, centered: true),
        new CuiSkin("blackwin", "行（黑色窗口）", CuiSkinKind.RowDark),
    };

    /// <summary>
    /// Width、Height 填 0 时原版皮肤自己定的大小（反编译各皮肤类的构造函数：宽高不大于 0 时用的默认值）。
    /// 普通按钮 190×32，行类 300×20，勾选框、单选点 140×14，小按钮 28×28，小链接 20×20，链接 140×20，弹出选择 130×130。
    /// </summary>
    public static (double Width, double Height) DefaultSize(string key)
    {
        key ??= "";
        if (key.StartsWith("row", StringComparison.Ordinal) || key.StartsWith("blackwin", StringComparison.Ordinal) || key == "ui_category")
            return (300, 20);
        if (key.StartsWith("checkbox", StringComparison.Ordinal) || key.StartsWith("radio", StringComparison.Ordinal))
            return (140, 14);
        return key switch
        {
            "mini" or "mini_dark" or "mini_sort" or "mini_fixcolor" => (28, 28),
            "mini_link" => (20, 20),
            "url" => (140, 20),
            "popper" => (130, 130),
            _ => (190, 32),
        };
    }

    static readonly Dictionary<string, CuiSkin> ByKey = Index();

    static Dictionary<string, CuiSkin> Index()
    {
        var map = new Dictionary<string, CuiSkin>(StringComparer.Ordinal);
        foreach (CuiSkin skin in Buttons)
            map[skin.Key] = skin;
        return map;
    }

    /// <summary>皮肤键对应的条目；不在表里的按前缀猜一个画法（<c>row_xxx</c> 当行、<c>mini_xxx</c> 当小按钮……）。</summary>
    public static CuiSkin Find(string key)
    {
        key = (key ?? "").Trim();
        if (key.Length == 0)
            return ByKey["normal"];
        if (ByKey.TryGetValue(key, out CuiSkin skin))
            return skin;

        CuiSkinKind kind =
            key.StartsWith("checkbox", StringComparison.Ordinal) ? (key.Contains("dark") ? CuiSkinKind.CheckBoxDark : CuiSkinKind.CheckBox) :
            key.StartsWith("radio", StringComparison.Ordinal) ? CuiSkinKind.Radio :
            key.StartsWith("row", StringComparison.Ordinal) || key.StartsWith("blackwin", StringComparison.Ordinal) ? (key.Contains("dark") || key.StartsWith("blackwin", StringComparison.Ordinal) ? CuiSkinKind.RowDark : CuiSkinKind.Row) :
            key.StartsWith("mini", StringComparison.Ordinal) ? (key.Contains("dark") ? CuiSkinKind.MiniDark : CuiSkinKind.Mini) :
            key.StartsWith("keycon", StringComparison.Ordinal) ? CuiSkinKind.KeyCap :
            key.StartsWith("kadomaru", StringComparison.Ordinal) ? CuiSkinKind.Icon :
            key.Contains("dark") ? CuiSkinKind.NormalDark : CuiSkinKind.Normal;
        return new CuiSkin(key, key, kind, centered: key.EndsWith("_center", StringComparison.Ordinal));
    }
}
