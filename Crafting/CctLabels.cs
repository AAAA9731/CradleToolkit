using System.Collections.Generic;
using System.Linq;
using CradleLoader.Crafting.Authoring;

namespace CradleToolkit.Crafting;

/// <summary>English names shown to people on the editor page. The game's category names (VEGI and the like) appear only when saving and in errors.</summary>
internal static class CctLabels
{
    public static readonly IReadOnlyList<CctOption> KindOptions = new[]
    {
        new CctOption(CctRecipeKind.Cook, "料理"),
        new CctOption(CctRecipeKind.Alchemy, "炼金釜"),
        new CctOption(CctRecipeKind.Aroma, "香氛"),
        new CctOption(CctRecipeKind.Actihol, "Actihol"),
    };

    public static readonly IReadOnlyList<CctOption> UnlockOptions = new[]
    {
        new CctOption(CctUnlock.Start, "开局就会（游戏开始时已学会）"),
        new CctOption(CctUnlock.Book, "要配方书（需要先有配方书）"),
    };

    public static readonly IReadOnlyList<CctOption> TargetKindOptions = new[]
    {
        new CctOption(CctTargetKind.Item, "物品"),
        new CctOption(CctTargetKind.Category, "分类"),
        new CctOption(CctTargetKind.ItemCategory, "物品分类"),
        new CctOption(CctTargetKind.Recipe, "配方"),
    };

    /// <summary>English names of ingredient categories, one to one with <see cref="CctCategories.RecipeCategories"/>.</summary>
    private static readonly Dictionary<string, string> RecipeCategoryNames = new Dictionary<string, string>
    {
        ["WHEAT"] = "小麦", ["VEGI"] = "蔬菜", ["MEAT"] = "肉", ["FISH"] = "鱼", ["FRUIT"] = "水果",
        ["MUSH"] = "蘑菇", ["EGG"] = "蛋", ["WATER"] = "水", ["FROMNOEL"] = "来自 Noel", ["FLOWER"] = "花",
        ["SEASONING"] = "调味料", ["HERB"] = "草药", ["OTHER"] = "其他", ["CRAFTMATERIAL"] = "制作材料",
        ["JEWEL"] = "宝石", ["ENEMY"] = "敌人", ["CUSHION"] = "坐垫", ["BEAN"] = "豆", ["MILK"] = "奶",
    };

    /// <summary>English names of item categories, one to one with <see cref="CctCategories.ItemCategories"/>.</summary>
    private static readonly Dictionary<string, string> ItemCategoryNames = new Dictionary<string, string>
    {
        ["INDIVIDUAL_GRADE"] = "各等级分开", ["CURE_HP"] = "治疗 HP", ["CURE_MP"] = "治疗 MP", ["CURE_EP"] = "治疗 EP",
        ["MTR"] = "材料", ["FOR_FISHING"] = "用于钓鱼", ["WATER"] = "水", ["CURE_MP_CRACK"] = "治疗 MP（裂痕）",
        ["SER_APPLY"] = "血清涂抹", ["SER_CURE"] = "血清治疗", ["FRUIT"] = "水果", ["FOOD"] = "食物", ["DUST"] = "粉尘",
        ["ANC"] = "古代", ["TOOL"] = "工具", ["SPECIAL"] = "特殊", ["SPECIAL_USE"] = "特殊用途",
        ["ENHANCER"] = "增强插件", ["BOMB"] = "炸弹", ["BOTTLE"] = "瓶子",
    };

    public static string KindLabel(CctRecipeKind kind) => kind switch
    {
        CctRecipeKind.Cook => "料理",
        CctRecipeKind.Alchemy => "炼金釜",
        CctRecipeKind.Aroma => "香氛",
        CctRecipeKind.Actihol => "Actihol",
        _ => kind.ToString(),
    };

    public static string TargetKindLabel(CctTargetKind kind) => kind switch
    {
        CctTargetKind.Item => "物品",
        CctTargetKind.Category => "分类",
        CctTargetKind.ItemCategory => "物品分类",
        CctTargetKind.Recipe => "配方",
        _ => kind.ToString(),
    };

    public static string RecipeCategoryName(string key) => RecipeCategoryNames.TryGetValue(key, out string? name) ? name : key;

    /// <summary>
    /// Item icon indices the game uses for ingredient categories, per vanilla RCP.getRPICategIcon (same in 0.29j and 0.30i); categories vanilla gives no icon (FROMNOEL, OTHER, CUSHION) are 0.
    /// Item categories (NelItem.CATEG) have no vanilla icons, so this is the only table.
    /// </summary>
    private static readonly Dictionary<string, int> RecipeCategoryIcons = new Dictionary<string, int>
    {
        ["WHEAT"] = 21, ["VEGI"] = 24, ["MEAT"] = 25, ["FISH"] = 26, ["FRUIT"] = 2, ["MUSH"] = 8, ["EGG"] = 27, ["WATER"] = 6,
        ["FLOWER"] = 31, ["SEASONING"] = 32, ["CRAFTMATERIAL"] = 43, ["JEWEL"] = 44, ["ENEMY"] = 41, ["HERB"] = 31, ["BEAN"] = 58, ["MILK"] = 60,
    };

    public static int RecipeCategoryIcon(string key) => RecipeCategoryIcons.TryGetValue(key, out int icon) ? icon : 0;

    public static string ItemCategoryName(string key) => ItemCategoryNames.TryGetValue(key, out string? name) ? name : key;

    /// <summary>How a target is written in a row: categories joined with "or" (any one), item categories with "and" (all). Shown as is when it cannot be written.</summary>
    public static string TargetText(CctTargetKind kind, string target)
    {
        string[] parts = CctCategories.Split(target);
        switch (kind)
        {
            case CctTargetKind.Category:
                return parts.Length == 0 ? "" : string.Join("或", parts.Select(RecipeCategoryName));
            case CctTargetKind.ItemCategory:
                return parts.Length == 0 ? "" : string.Join(" and ", parts.Select(ItemCategoryName));
            default:
                return target ?? "";
        }
    }
}
