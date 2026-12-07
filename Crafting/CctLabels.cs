using System.Collections.Generic;
using System.Linq;
using CradleLoader.Crafting.Authoring;

namespace CradleToolkit.Crafting;

/// <summary>English names shown to people on the editor page. The game's category names (VEGI and the like) appear only when saving and in errors.</summary>
internal static class CctLabels
{
    public static readonly IReadOnlyList<CctOption> KindOptions = new[]
    {
        new CctOption(CctRecipeKind.Cook, "Cooking"),
        new CctOption(CctRecipeKind.Alchemy, "Alchemy pot"),
        new CctOption(CctRecipeKind.Aroma, "Aroma"),
        new CctOption(CctRecipeKind.Actihol, "Actihol"),
    };

    public static readonly IReadOnlyList<CctOption> UnlockOptions = new[]
    {
        new CctOption(CctUnlock.Start, "Start (known from the start of a game)"),
        new CctOption(CctUnlock.Book, "Book (needs the recipe book)"),
    };

    public static readonly IReadOnlyList<CctOption> TargetKindOptions = new[]
    {
        new CctOption(CctTargetKind.Item, "Item"),
        new CctOption(CctTargetKind.Category, "Category"),
        new CctOption(CctTargetKind.ItemCategory, "Item category"),
        new CctOption(CctTargetKind.Recipe, "Recipe"),
    };

    /// <summary>English names of ingredient categories, one to one with <see cref="CctCategories.RecipeCategories"/>.</summary>
    private static readonly Dictionary<string, string> RecipeCategoryNames = new Dictionary<string, string>
    {
        ["WHEAT"] = "Wheat", ["VEGI"] = "Vegetable", ["MEAT"] = "Meat", ["FISH"] = "Fish", ["FRUIT"] = "Fruit",
        ["MUSH"] = "Mushroom", ["EGG"] = "Egg", ["WATER"] = "Water", ["FROMNOEL"] = "From Noel", ["FLOWER"] = "Flower",
        ["SEASONING"] = "Seasoning", ["HERB"] = "Herb", ["OTHER"] = "Other", ["CRAFTMATERIAL"] = "Craft material",
        ["JEWEL"] = "Jewel", ["ENEMY"] = "Enemy", ["CUSHION"] = "Cushion", ["BEAN"] = "Bean", ["MILK"] = "Milk",
    };

    /// <summary>English names of item categories, one to one with <see cref="CctCategories.ItemCategories"/>.</summary>
    private static readonly Dictionary<string, string> ItemCategoryNames = new Dictionary<string, string>
    {
        ["INDIVIDUAL_GRADE"] = "Individual grade", ["CURE_HP"] = "Cures HP", ["CURE_MP"] = "Cures MP", ["CURE_EP"] = "Cures EP",
        ["MTR"] = "Material", ["FOR_FISHING"] = "For fishing", ["WATER"] = "Water", ["CURE_MP_CRACK"] = "Cures MP (crack)",
        ["SER_APPLY"] = "Serum apply", ["SER_CURE"] = "Serum cure", ["FRUIT"] = "Fruit", ["FOOD"] = "Food", ["DUST"] = "Dust",
        ["ANC"] = "Ancient", ["TOOL"] = "Tool", ["SPECIAL"] = "Special", ["SPECIAL_USE"] = "Special use",
        ["ENHANCER"] = "Enhancer", ["BOMB"] = "Bomb", ["BOTTLE"] = "Bottle",
    };

    public static string KindLabel(CctRecipeKind kind) => kind switch
    {
        CctRecipeKind.Cook => "Cooking",
        CctRecipeKind.Alchemy => "Alchemy pot",
        CctRecipeKind.Aroma => "Aroma",
        CctRecipeKind.Actihol => "Actihol",
        _ => kind.ToString(),
    };

    public static string TargetKindLabel(CctTargetKind kind) => kind switch
    {
        CctTargetKind.Item => "Item",
        CctTargetKind.Category => "Category",
        CctTargetKind.ItemCategory => "Item category",
        CctTargetKind.Recipe => "Recipe",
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
                return parts.Length == 0 ? "" : string.Join(" or ", parts.Select(RecipeCategoryName));
            case CctTargetKind.ItemCategory:
                return parts.Length == 0 ? "" : string.Join(" and ", parts.Select(ItemCategoryName));
            default:
                return target ?? "";
        }
    }
}
