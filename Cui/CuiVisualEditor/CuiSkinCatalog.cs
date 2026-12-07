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
        new CuiSkin("normal", "Button", CuiSkinKind.Normal, centered: true),
        new CuiSkin("normal_dark", "Button (dark)", CuiSkinKind.NormalDark, centered: true),
        new CuiSkin("row", "Row (list item)", CuiSkinKind.Row),
        new CuiSkin("row_center", "Row, centered", CuiSkinKind.Row, centered: true),
        new CuiSkin("row_dark", "Row (dark)", CuiSkinKind.RowDark),
        new CuiSkin("row_dark_center", "Row (dark), centered", CuiSkinKind.RowDark, centered: true),
        new CuiSkin("row_tab", "Tab", CuiSkinKind.Tab, centered: true),
        new CuiSkin("row_toggle", "Row with on/off switch", CuiSkinKind.Toggle),
        new CuiSkin("checkbox", "Check box", CuiSkinKind.CheckBox),
        new CuiSkin("checkbox_small", "Check box (small)", CuiSkinKind.CheckBox),
        new CuiSkin("checkbox_dark", "Check box (dark)", CuiSkinKind.CheckBoxDark),
        new CuiSkin("radio", "Radio dot", CuiSkinKind.Radio),
        new CuiSkin("mini", "Mini button", CuiSkinKind.Mini, centered: true),
        new CuiSkin("mini_dark", "Mini button (dark)", CuiSkinKind.MiniDark, centered: true),
        new CuiSkin("mini_sort", "Mini sort button", CuiSkinKind.Mini, centered: true),
        new CuiSkin("url", "Link", CuiSkinKind.Link),
        new CuiSkin("mini_link", "Link (small)", CuiSkinKind.Link),
        new CuiSkin("popper", "Pop-up selector", CuiSkinKind.Popper),
        new CuiSkin("transparent", "Text only (no frame)", CuiSkinKind.Transparent),
        new CuiSkin("kadomaru_icon", "Rounded icon", CuiSkinKind.Icon, centered: true),
        new CuiSkin("keycon_label", "Key label", CuiSkinKind.KeyCap, centered: true),
        new CuiSkin("blackwin", "Row (black window)", CuiSkinKind.RowDark),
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
