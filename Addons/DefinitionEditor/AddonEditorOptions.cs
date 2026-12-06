using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Cui.CuiVisualEditor;

namespace CradleToolkit.Addons.DefinitionEditor;

/// <summary>物品分类里的一项，对应原版 <c>NelItem.CATEG</c> 的一个标志（存成枚举名，多个用 | 连）。</summary>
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
    /// 原版 CATEG 里能给物品用的标志。ENHANCER 没列在这里，留给插件物品。拼错的名字在原版 <c>NelItem.calcCateg</c> 里被忽略。
    /// 用途和种类已经替代的标志见 <see cref="AddonRemovedCategories"/>，这里不列。
    /// </summary>
    public static IReadOnlyList<AddonCategoryOption> CreateAll() => new[]
    {
        new AddonCategoryOption("MTR", "Material"),
        new AddonCategoryOption("TOOL", "Tool"),
        new AddonCategoryOption("FRUIT", "Fruit"),
        new AddonCategoryOption("WATER", "Water"),
        new AddonCategoryOption("DUST", "Dust"),
        new AddonCategoryOption("SPECIAL", "Special"),
        new AddonCategoryOption("SPECIAL_USE", "Special use"),
        new AddonCategoryOption("ANC", "ANC"),
        new AddonCategoryOption("FOR_FISHING", "Fishing"),
        new AddonCategoryOption("INDIVIDUAL_GRADE", "Grades kept apart"),
    };
}

/// <summary>编辑器不再提供的分类标志，和替代它们的办法。读文件时丢掉，存盘时不再写出；生成器对普通物品里的这些标志给警告。</summary>
internal static class AddonRemovedCategories
{
    /// <summary>标志名（不分大小写）到生成器警告里的原因。</summary>
    public static IReadOnlyDictionary<string, string> Reasons { get; } = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase)
    {
        ["CURE_HP"] = "the Use effect sets it",
        ["CURE_MP"] = "the Use effect sets it",
        ["CURE_EP"] = "the Use effect sets it",
        ["CURE_MP_CRACK"] = "the Use effect sets it",
        ["SER_APPLY"] = "the Use effect sets it",
        ["SER_CURE"] = "the Use effect sets it",
        ["BOMB"] = "use Kind Grenade",
        ["BOTTLE"] = "bottles aren't supported",
        ["FOOD"] = "use Kind Food",
    };
}

/// <summary>物品用途、料理里的一个开关项：存的是名字（如 HP、POISON），界面显示英文标签。</summary>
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

    /// <summary>按 (名字, 标签) 表建选项，顺序不变。</summary>
    public static IReadOnlyList<AddonFlagOption> CreateAll(IEnumerable<KeyValuePair<string, string>> table) =>
        table.Select(pair => new AddonFlagOption(pair.Key, pair.Value)).ToList();
}

/// <summary>料理效果表里的一行：效果和威力。手写的效果名认不出时 Effect 为 null，原文留在 UnknownName。</summary>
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

    /// <summary>效果名：选中的表项的名字，认不出时是手写的原文。</summary>
    public string EffectName => Effect?.Name ?? UnknownName;

    /// <summary>认不出的手写效果名；选了表里的效果后清空。</summary>
    public string UnknownName { get; private set; }

    partial void OnEffectChanged(AddonFlagOption? value)
    {
        if (value != null)
        {
            UnknownName = string.Empty;
        }
    }
}

/// <summary>技能 Unlocked 下拉里的一项。</summary>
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
        new AddonUnlockOption(AddonSkillUnlockPolicy.OwnItem, "When the item is obtained", "The skill is learned as soon as the player gets the item."),
        new AddonUnlockOption(AddonSkillUnlockPolicy.ConsumeOwnerItem, "When the item is used", "The skill is learned when the player uses the item and the use succeeds."),
        new AddonUnlockOption(AddonSkillUnlockPolicy.External, "Only from code", "The skill is learned only when your code calls CLAddonsAPI.SetSkillObtained."),
    };
}

/// <summary>技能"Skills menu tab"下拉里的一项。</summary>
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
        new AddonTabOption(AddonSkillTab.Attack, "Attack"),
        new AddonTabOption(AddonSkillTab.Magic, "Magic"),
        new AddonTabOption(AddonSkillTab.Defense, "Defense"),
        new AddonTabOption(AddonSkillTab.HP, "HP"),
        new AddonTabOption(AddonSkillTab.MP, "MP"),
    };
}

/// <summary>物品种类下拉里的一项：普通物品，法杖（生成时调用 SetStaff），手雷（SetGrenade），箱子（SetChest）或食物（SetFood）。</summary>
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
        new AddonItemKindOption(AddonItemKind.Item, "Item"),
        new AddonItemKindOption(AddonItemKind.Staff, "Staff"),
        new AddonItemKindOption(AddonItemKind.Grenade, "Grenade"),
        new AddonItemKindOption(AddonItemKind.Chest, "Chest"),
        new AddonItemKindOption(AddonItemKind.Food, "Food"),
    };
}

/// <summary>法杖属性表里的一行：Grade 0 和 Grade 4 两个倍率文本；Grade 4 留空时等于 Grade 0。</summary>
public sealed partial class AddonStaffStatRow : ObservableObject
{
    public AddonStaffStatRow(AddonStaffStat stat)
    {
        Stat = stat;
    }

    public AddonStaffStat Stat { get; }

    public string Label => Stat.Label;

    public bool Advanced => Stat.Advanced;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string grade0 = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string grade4 = string.Empty;

    /// <summary>Grade 0 必须是数；Grade 4 写了也必须是数。没问题时为空串。</summary>
    public string Error => IsAmount(Grade0) && (Grade4.Trim().Length == 0 || IsAmount(Grade4))
        ? string.Empty
        : "Write a number, 0 or more.";

    public static IReadOnlyList<AddonStaffStatRow> CreateAll() => AddonStaffStats.All.Select(stat => new AddonStaffStatRow(stat)).ToList();

    /// <summary>0 或正的有限小数。</summary>
    private static bool IsAmount(string text) =>
        float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && value >= 0 && !float.IsInfinity(value);
}

/// <summary>手雷类型下拉里的一项：Name 是生成时写的 Type，Label 是界面上的名字；换类型时数值用这个类型的默认值。</summary>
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

/// <summary>手雷数值表里的一行（伤害、MP 伤害、半径）：Grade 0 和 Grade 4 两个数，Grade 4 留空时等于 Grade 0。</summary>
public sealed partial class AddonGrenadeStatRow : ObservableObject
{
    private const string NumberProblem = "Write a number, 0 or more.";
    private const string RadiusProblem = "The radius can't be 0.";

    public AddonGrenadeStatRow(string label, bool notZero)
    {
        Label = label;
        NotZero = notZero;
    }

    public string Label { get; }

    /// <summary>不能是 0（半径）。</summary>
    public bool NotZero { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string grade0 = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    private string grade4 = string.Empty;

    /// <summary>Grade 0 必须是一个数；Grade 4 写了也必须是一个数。没问题时为空串。</summary>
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

    /// <summary>一个 0 或正数；两个数或空都不算。</summary>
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

/// <summary>宝箱奖品表里的一行。物品、数量、权重是文本框里的字，写错时在行上报错；品质是 0 到 4 的下拉。</summary>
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

    /// <summary>物品不能空，不能含空白、<c>:</c> 或 <c>|</c>；数量和权重是 1 到 99。没有问题时为空串。</summary>
    public string Error
    {
        get
        {
            string name = Item.Trim();
            if (name.Length == 0 || name.Any(c => char.IsWhiteSpace(c) || c == ':' || c == '|'))
            {
                return "Item can't be empty and can't contain spaces or ':' / '|'.";
            }

            if (!IsInRange(Count))
            {
                return "Count must be 1 to 99.";
            }

            return IsInRange(Weight) ? string.Empty : "Weight must be 1 to 99.";
        }
    }

    /// <summary>1 到 99 的整数。</summary>
    private static bool IsInRange(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value >= 1 && value <= 99;
}

/// <summary>项目里的一个 .citem，给插件和技能选所属物品。</summary>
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

    /// <summary>项目里所有读得出来的 .citem（不含 bin/obj），按文件路径排序。</summary>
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
                // 读不出来的 .citem 不列。
            }
        }

        result.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, System.StringComparison.OrdinalIgnoreCase));
        return result;
    }
}

/// <summary>定义里的文本（直接的文字或 <c>&amp;&amp;key</c>）在编辑器里怎么显示。</summary>
internal static class AddonText
{
    /// <summary>游戏里大致显示成什么：<c>&amp;&amp;key</c> 查项目的 .clang，查不到显示 key。运行时的查表顺序是原版文本表、CradleLoader 文案表、key。</summary>
    public static string Display(string? raw, ClangKeyCatalog? texts)
    {
        if (CradleLoader.Localization.LocalizedString.TryGetKey(raw ?? string.Empty, out string key))
        {
            return texts != null && texts.TryGet(key, out string text) ? text : key;
        }

        return raw ?? string.Empty;
    }

    /// <summary>字段下面那一行：<c>&amp;&amp;key</c> 时给查到的文案，或说明没查到；直接写的文字返回空串。</summary>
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
        return "\"" + key + "\" isn't in this project's .clang files. If it's a game key, the game's text is used.";
    }
}
