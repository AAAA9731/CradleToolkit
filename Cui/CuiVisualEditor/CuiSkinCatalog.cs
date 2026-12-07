using System;
using System.Collections.Generic;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>How a button skin is drawn in the editor; at runtime the game's skin classes are used, so this is only an approximation.</summary>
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

/// <summary>A game button skin: the string written in Skin, the name shown in the panel, how the preview draws it, and whether text is centered.</summary>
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
/// Game button skins: a .cui Button generates <c>designer.addButton</c>, which creates a <c>nel.aBtnNel</c>; the skin is chosen by string in
/// <c>aBtnNel.makeButtonSkin</c>, and what is not there goes to <c>XX.aBtn.makeButtonSkin</c>. Every key listed here really exists in one of the two.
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
    /// Size each game skin uses when Width and Height are 0 (decompiled from each skin class's constructor: the defaults when width and height are 0 or below).
    /// Normal buttons 190×32, rows 300×20, check boxes and radio dots 140×14, mini buttons 28×28, mini links 20×20, links 140×20, popup pickers 130×130.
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

    /// <summary>Entry for a skin key; for keys not in the table, guesses a drawing style by prefix (<c>row_xxx</c> as a row, <c>mini_xxx</c> as a mini button...).</summary>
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
