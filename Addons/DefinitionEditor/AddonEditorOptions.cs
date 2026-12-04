using System.Collections.Generic;
using System.IO;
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
    /// </summary>
    public static IReadOnlyList<AddonCategoryOption> CreateAll() => new[]
    {
        new AddonCategoryOption("MTR", "Material"),
        new AddonCategoryOption("TOOL", "Tool"),
        new AddonCategoryOption("FOOD", "Food"),
        new AddonCategoryOption("FRUIT", "Fruit"),
        new AddonCategoryOption("WATER", "Water"),
        new AddonCategoryOption("DUST", "Dust"),
        new AddonCategoryOption("BOMB", "Bomb"),
        new AddonCategoryOption("BOTTLE", "Bottle"),
        new AddonCategoryOption("SPECIAL", "Special"),
        new AddonCategoryOption("SPECIAL_USE", "Special use"),
        new AddonCategoryOption("CURE_HP", "Restores HP"),
        new AddonCategoryOption("CURE_MP", "Restores MP"),
        new AddonCategoryOption("CURE_EP", "Restores EP"),
        new AddonCategoryOption("CURE_MP_CRACK", "Repairs MP crack"),
        new AddonCategoryOption("SER_APPLY", "Applies a status"),
        new AddonCategoryOption("SER_CURE", "Cures a status"),
        new AddonCategoryOption("ANC", "ANC"),
        new AddonCategoryOption("FOR_FISHING", "Fishing"),
        new AddonCategoryOption("INDIVIDUAL_GRADE", "Grades kept apart"),
    };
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
            if (CuiProjectLocator.IsBuildOutput(file))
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
