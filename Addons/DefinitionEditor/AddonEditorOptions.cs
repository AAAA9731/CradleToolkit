using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Cui.CuiVisualEditor;

namespace CradleToolkit.Addons.DefinitionEditor;

/// <summary>One item category, matching one flag of vanilla <c>NelItem.CATEG</c> (stored as the enum name, several joined by |).</summary>
public sealed partial class AddonCategoryOption : ObservableObject
{
    public AddonCategoryOption(string flag, string label)
    {
        Flag = flag;
        Label = label;
    }

    public string Flag { get; }

    public string Label { get; }

    [ObservableProperty]
    private bool isSelected;

    /// <summary>
    /// Flags in vanilla CATEG that items can use. ENHANCER is not listed here; it is reserved for plugin items. Misspelled names are ignored by vanilla <c>NelItem.calcCateg</c>.
    /// Flags already replaced by uses and kinds are in <see cref="AddonRemovedCategories"/>, not here.
    /// </summary>
    public static IReadOnlyList<AddonCategoryOption> CreateAll() => new[]
    {
        new AddonCategoryOption("MTR", "材料"),
        new AddonCategoryOption("TOOL", "工具"),
        new AddonCategoryOption("FRUIT", "水果"),
        new AddonCategoryOption("WATER", "水"),
        new AddonCategoryOption("DUST", "粉尘"),
        new AddonCategoryOption("SPECIAL", "特殊"),
        new AddonCategoryOption("SPECIAL_USE", "特殊用途"),
        new AddonCategoryOption("ANC", "ANC"),
        new AddonCategoryOption("FOR_FISHING", "钓鱼"),
        new AddonCategoryOption("INDIVIDUAL_GRADE", "各等级分开"),
    };
}

/// <summary>Category flags the editor no longer offers, and what replaces them. Dropped when reading a file and not written on save; the generator warns about these flags on plain items.</summary>
internal static class AddonRemovedCategories
{
    /// <summary>Flag name (case-insensitive) to the reason given in the generator warning.</summary>
    public static IReadOnlyDictionary<string, string> Reasons { get; } = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase)
    {
        ["CURE_HP"] = "由使用效果设定",
        ["CURE_MP"] = "由使用效果设定",
        ["CURE_EP"] = "由使用效果设定",
        ["CURE_MP_CRACK"] = "由使用效果设定",
        ["SER_APPLY"] = "由使用效果设定",
        ["SER_CURE"] = "由使用效果设定",
        ["BOMB"] = "请用物品种类 Grenade（手雷）",
        ["BOTTLE"] = "不支持瓶子",
        ["FOOD"] = "请用物品种类 Food（食物）",
    };
}

/// <summary>One toggle in item uses or cooking: stores the name (such as HP or POISON); the UI shows an English label.</summary>
public sealed partial class AddonFlagOption : ObservableObject
{
    public AddonFlagOption(string name, string label)
    {
        Name = name;
        Label = label;
    }

    public string Name { get; }

    public string Label { get; }

    [ObservableProperty]
    private bool isSelected;

    /// <summary>Builds options from a (name, label) table, keeping the order.</summary>
    public static IReadOnlyList<AddonFlagOption> CreateAll(IEnumerable<KeyValuePair<string, string>> table) =>
        table.Select(pair => new AddonFlagOption(pair.Key, pair.Value)).ToList();
}

/// <summary>One row of the cooking effect table: effect and power. When a hand-written effect name is not recognized, Effect is null and the original text stays in UnknownName.</summary>
public sealed partial class AddonEffectRow : ObservableObject
{
    public AddonEffectRow(AddonFlagOption? effect, string name, string power)
    {
        this.effect = effect;
        UnknownName = effect == null ? name : string.Empty;
        this.power = power;
    }

    [ObservableProperty]
    private AddonFlagOption? effect;

    [ObservableProperty]
    private string power;

    /// <summary>Effect name: the selected entry's name, or the hand-written original text when not recognized.</summary>
    public string EffectName => Effect?.Name ?? UnknownName;

    /// <summary>Unrecognized hand-written effect name; cleared once an effect from the table is chosen.</summary>
    public string UnknownName { get; private set; }

    partial void OnEffectChanged(AddonFlagOption? value)
    {
        if (value != null)
        {
            UnknownName = string.Empty;
        }
    }
}

/// <summary>One entry in the skill Unlocked dropdown.</summary>
public sealed class AddonUnlockOption
{
    public AddonUnlockOption(AddonSkillUnlockPolicy policy, string label, string hint)
    {
        Policy = policy;
        Label = label;
        Hint = hint;
    }

    public AddonSkillUnlockPolicy Policy { get; }

    public string Label { get; }

    public string Hint { get; }

    public static IReadOnlyList<AddonUnlockOption> All { get; } = new[]
    {
        new AddonUnlockOption(AddonSkillUnlockPolicy.OwnItem, "获得物品时", "玩家一拿到物品，就学会这个技能。"),
        new AddonUnlockOption(AddonSkillUnlockPolicy.ConsumeOwnerItem, "使用物品时", "玩家使用物品并且使用成功时，学会这个技能。"),
        new AddonUnlockOption(AddonSkillUnlockPolicy.External, "仅由代码", "只有当你的代码调用 CLAddonsAPI.SetSkillObtained 时，才会学会这个技能。"),
    };
}

/// <summary>One entry in the skill "Skills menu tab" dropdown.</summary>
public sealed class AddonTabOption
{
    public AddonTabOption(AddonSkillTab tab, string label)
    {
        Tab = tab;
        Label = label;
    }

    public AddonSkillTab Tab { get; }

    public string Label { get; }

    public static IReadOnlyList<AddonTabOption> All { get; } = new[]
    {
        new AddonTabOption(AddonSkillTab.Attack, "攻击"),
        new AddonTabOption(AddonSkillTab.Magic, "魔法"),
        new AddonTabOption(AddonSkillTab.Defense, "防御"),
        new AddonTabOption(AddonSkillTab.HP, "HP"),
        new AddonTabOption(AddonSkillTab.MP, "MP"),
    };
}

/// <summary>One entry in the item kind dropdown: plain item, staff (generation calls SetStaff), grenade (SetGrenade), chest (SetChest) or food (SetFood).</summary>
public sealed class AddonItemKindOption
{
    public AddonItemKindOption(AddonItemKind kind, string label)
    {
        Kind = kind;
        Label = label;
    }

    public AddonItemKind Kind { get; }

    public string Label { get; }

    public static IReadOnlyList<AddonItemKindOption> All { get; } = new[]
    {
        new AddonItemKindOption(AddonItemKind.Item, "物品"),
        new AddonItemKindOption(AddonItemKind.Staff, "法杖"),
        new AddonItemKindOption(AddonItemKind.Grenade, "手雷"),
        new AddonItemKindOption(AddonItemKind.Chest, "宝箱"),
        new AddonItemKindOption(AddonItemKind.Food, "食物"),
    };
}

/// <summary>One row of the staff attribute table: Grade 0 and Grade 4 multiplier texts; an empty Grade 4 equals Grade 0.</summary>
public sealed partial class AddonStaffStatRow : ObservableObject
{
    public AddonStaffStatRow(AddonStaffStat stat)
    {
        Stat = stat;
    }

    public AddonStaffStat Stat { get; }

    // Shown in the UI as a Chinese name: looked up by Name (CradleLoader's English identifier), falling back to the English name CradleLoader gives when not found.
    public string Label => Stat.Label;

    public bool Advanced => Stat.Advanced;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string grade0 = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string grade4 = string.Empty;

    /// <summary>Grade 0 must be a number; Grade 4, if given, must also be a number. Empty when there is no problem.</summary>
    public string Error => IsAmount(Grade0) && (Grade4.Trim().Length == 0 || IsAmount(Grade4))
        ? string.Empty
        : "请写一个 0 或更大的数字。";

    public static IReadOnlyList<AddonStaffStatRow> CreateAll() => AddonStaffStats.All.Select(stat => new AddonStaffStatRow(stat)).ToList();

    /// <summary>0 or a positive finite decimal.</summary>
    private static bool IsAmount(string text) =>
        float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && value >= 0 && !float.IsInfinity(value);
}

/// <summary>One entry in the grenade type dropdown: Name is the Type written by generation, Label is the name in the UI; on type change the values take this type's defaults.</summary>
public sealed class AddonGrenadeTypeOption
{
    public AddonGrenadeTypeOption(AddonGrenadeType type)
    {
        Type = type;
    }

    public AddonGrenadeType Type { get; }

    public string Name => Type.Name;

    public string Label => Type.Label;

    public static IReadOnlyList<AddonGrenadeTypeOption> All { get; } = AddonGrenadeTypes.All.Select(type => new AddonGrenadeTypeOption(type)).ToList();
}

/// <summary>One row of the grenade value table (damage, MP damage, radius): Grade 0 and Grade 4 numbers; an empty Grade 4 equals Grade 0.</summary>
public sealed partial class AddonGrenadeStatRow : ObservableObject
{
    private const string NumberProblem = "请写一个 0 或更大的数字。";
    private const string RadiusProblem = "半径不能为 0。";

    public AddonGrenadeStatRow(string label, bool notZero)
    {
        Label = label;
        NotZero = notZero;
    }

    public string Label { get; }

    /// <summary>Cannot be 0 (radius).</summary>
    public bool NotZero { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string grade0 = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string grade4 = string.Empty;

    /// <summary>Grade 0 must be one number; Grade 4, if given, must also be one number. Empty when there is no problem.</summary>
    public string Error
    {
        get
        {
            if (!TryAmount(Grade0, out float low))
            {
                return NumberProblem;
            }

            if (Grade4.Trim().Length == 0)
            {
                return NotZero && low == 0f ? RadiusProblem : string.Empty;
            }

            if (!TryAmount(Grade4, out float high))
            {
                return NumberProblem;
            }

            return NotZero && (low == 0f || high == 0f) ? RadiusProblem : string.Empty;
        }
    }

    /// <summary>One number, 0 or positive; two numbers or empty do not count.</summary>
    private static bool TryAmount(string text, out float value)
    {
        if (AddonGradeValues.TryParse(text.Trim(), out float[] values) && values.Length == 1)
        {
            value = values[0];
            return true;
        }

        value = 0f;
        return false;
    }
}

/// <summary>One row of the chest prize table. Item, count and weight are text box contents, with errors reported on the row; quality is a 0 to 4 dropdown.</summary>
public sealed partial class AddonChestPrizeRow : ObservableObject
{
    public AddonChestPrizeRow(string item, string count, int grade, string weight)
    {
        this.item = item;
        this.count = count;
        this.grade = grade;
        this.weight = weight;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string item;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string count;

    [ObservableProperty]
    private int grade;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string weight;

    /// <summary>Item must not be empty or contain whitespace, <c>:</c> or <c>|</c>; count and weight are 1 to 99. Empty when there is no problem.</summary>
    public string Error
    {
        get
        {
            string name = Item.Trim();
            if (name.Length == 0 || name.Any(c => char.IsWhiteSpace(c) || c == ':' || c == '|'))
            {
                return "物品名不能为空，也不能包含空格或 ':' / '|'。";
            }

            if (!IsInRange(Count))
            {
                return "数量必须是 1 到 99。";
            }

            return IsInRange(Weight) ? string.Empty : "权重必须是 1 到 99。";
        }
    }

    /// <summary>An integer from 1 to 99.</summary>
    private static bool IsInRange(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value >= 1 && value <= 99;
}

/// <summary>One .citem in the project, for choosing the owning item of plugins and skills.</summary>
public sealed class AddonProjectItem
{
    public AddonProjectItem(string id, string name, string relativePath, string path)
    {
        Id = id;
        Name = name;
        RelativePath = relativePath;
        Path = path;
    }

    public string Id { get; }

    public string Name { get; }

    public string RelativePath { get; }

    public string Path { get; }

    /// <summary>All readable .citem files in the project (excluding bin/obj), sorted by file path.</summary>
    internal static List<AddonProjectItem> Scan(string? projectDir, ClangKeyCatalog? texts)
    {
        var result = new List<AddonProjectItem>();
        if (string.IsNullOrEmpty(projectDir) || !Directory.Exists(projectDir))
        {
            return result;
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(projectDir, "*.citem", SearchOption.AllDirectories);
        }
        catch
        {
            return result;
        }

        foreach (string file in files)
        {
            if (CuiProjectLocator.IsBuildOutput(projectDir!, file))
            {
                continue;
            }

            try
            {
                ItemDefinitionDocument item = ItemDefinitionDocument.Parse(File.ReadAllText(file));
                string relative = file.Substring(projectDir!.TrimEnd('\\').Length).TrimStart('\\');
                string name = AddonText.Display(item.NameKey, texts);
                result.Add(new AddonProjectItem(item.Id, name.Length == 0 ? System.IO.Path.GetFileNameWithoutExtension(file) : name, relative, file));
            }
            catch
            {
                // Unreadable .citem files are not listed.
            }
        }

        result.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, System.StringComparison.OrdinalIgnoreCase));
        return result;
    }
}

/// <summary>How text in a definition (literal text or <c>&amp;&amp;key</c>) is shown in the editor.</summary>
internal static class AddonText
{
    /// <summary>Roughly what the game shows: <c>&amp;&amp;key</c> is looked up in the project's .clang, showing the key when not found. At runtime the lookup order is the game's text table, the CradleLoader string table, then the key.</summary>
    public static string Display(string? raw, ClangKeyCatalog? texts)
    {
        if (CradleLoader.Localization.LocalizedString.TryGetKey(raw ?? string.Empty, out string key))
        {
            return texts != null && texts.TryGet(key, out string text) ? text : key;
        }

        return raw ?? string.Empty;
    }

    /// <summary>The line under the field: for <c>&amp;&amp;key</c>, the text found or a note that it was not found; empty for literal text.</summary>
    public static string Resolution(string? raw, ClangKeyCatalog? texts, out bool missing)
    {
        missing = false;
        if (!CradleLoader.Localization.LocalizedString.TryGetKey(raw ?? string.Empty, out string key))
        {
            return string.Empty;
        }

        if (texts != null && texts.TryGet(key, out string text))
        {
            return "→ " + text.Replace("\r", " ").Replace("\n", " ");
        }

        missing = true;
        return "\"" + key + "\" 不在这个项目的 .clang 文件里。如果它是游戏的键，就使用游戏自带的文字。";
    }
}
