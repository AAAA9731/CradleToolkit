using System.Collections.Generic;
using System.Linq;
using CradleLoader.Crafting.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.Crafting;

/// <summary>English names shown to people on the editor page. The game's category names (VEGI and the like) appear only when saving and in errors.</summary>
internal static class CctLabels
{
    public static readonly IReadOnlyList<CctOption> KindOptions = new[]
    {
        new CctOption(CctRecipeKind.Cook, Strings.Crafting_Cooking),
        new CctOption(CctRecipeKind.Alchemy, Strings.Crafting_AlchemyPot),
        new CctOption(CctRecipeKind.Aroma, Strings.Crafting_Aroma),
        new CctOption(CctRecipeKind.Actihol, "Actihol"),
    };

    public static readonly IReadOnlyList<CctOption> UnlockOptions = new[]
    {
        new CctOption(CctUnlock.Start, Strings.Crafting_StartKnownFromTheStartOf),
        new CctOption(CctUnlock.Book, Strings.Crafting_BookNeedsTheRecipeBook),
    };

    public static readonly IReadOnlyList<CctOption> TargetKindOptions = new[]
    {
        new CctOption(CctTargetKind.Item, Strings.Crafting_Item),
        new CctOption(CctTargetKind.Category, Strings.Crafting_Category),
        new CctOption(CctTargetKind.ItemCategory, Strings.Crafting_ItemCategory),
        new CctOption(CctTargetKind.Recipe, Strings.Crafting_Recipe),
    };

    /// <summary>English names of ingredient categories, one to one with <see cref="CctCategories.RecipeCategories"/>.</summary>
    private static readonly Dictionary<string, string> RecipeCategoryNames = new Dictionary<string, string>
    {
        ["WHEAT"] = Strings.Crafting_Wheat, ["VEGI"] = Strings.Crafting_Vegetable, ["MEAT"] = Strings.Crafting_Meat, ["FISH"] = Strings.Crafting_Fish, ["FRUIT"] = Strings.Crafting_Fruit,
        ["MUSH"] = Strings.Crafting_Mushroom, ["EGG"] = Strings.Crafting_Egg, ["WATER"] = Strings.Crafting_Water, ["FROMNOEL"] = Strings.Crafting_FromNoel, ["FLOWER"] = Strings.Crafting_Flower,
        ["SEASONING"] = Strings.Crafting_Seasoning, ["HERB"] = Strings.Crafting_Herb, ["OTHER"] = Strings.Crafting_Other, ["CRAFTMATERIAL"] = Strings.Crafting_CraftMaterial,
        ["JEWEL"] = Strings.Crafting_Jewel, ["ENEMY"] = Strings.Crafting_Enemy, ["CUSHION"] = Strings.Crafting_Cushion, ["BEAN"] = Strings.Crafting_Bean, ["MILK"] = Strings.Crafting_Milk,
    };

    /// <summary>English names of item categories, one to one with <see cref="CctCategories.ItemCategories"/>.</summary>
    private static readonly Dictionary<string, string> ItemCategoryNames = new Dictionary<string, string>
    {
        ["INDIVIDUAL_GRADE"] = Strings.Crafting_IndividualGrade, ["CURE_HP"] = Strings.Crafting_CuresHP, ["CURE_MP"] = Strings.Crafting_CuresMP, ["CURE_EP"] = Strings.Crafting_CuresEP,
        ["MTR"] = Strings.Crafting_Material, ["FOR_FISHING"] = Strings.Crafting_ForFishing, ["WATER"] = Strings.Crafting_Water, ["CURE_MP_CRACK"] = Strings.Crafting_CuresMPCrack,
        ["SER_APPLY"] = Strings.Crafting_SerumApply, ["SER_CURE"] = Strings.Crafting_SerumCure, ["FRUIT"] = Strings.Crafting_Fruit, ["FOOD"] = Strings.Crafting_Food, ["DUST"] = Strings.Crafting_Dust,
        ["ANC"] = Strings.Crafting_Ancient, ["TOOL"] = Strings.Crafting_Tool, ["SPECIAL"] = Strings.Crafting_Special, ["SPECIAL_USE"] = Strings.Crafting_SpecialUse,
        ["ENHANCER"] = Strings.Crafting_Enhancer, ["BOMB"] = Strings.Crafting_Bomb, ["BOTTLE"] = Strings.Crafting_Bottle,
    };

    public static string KindLabel(CctRecipeKind kind) => kind switch
    {
        CctRecipeKind.Cook => Strings.Crafting_Cooking,
        CctRecipeKind.Alchemy => Strings.Crafting_AlchemyPot,
        CctRecipeKind.Aroma => Strings.Crafting_Aroma,
        CctRecipeKind.Actihol => "Actihol",
        _ => kind.ToString(),
    };

    public static string TargetKindLabel(CctTargetKind kind) => kind switch
    {
        CctTargetKind.Item => Strings.Crafting_Item,
        CctTargetKind.Category => Strings.Crafting_Category,
        CctTargetKind.ItemCategory => Strings.Crafting_ItemCategory,
        CctTargetKind.Recipe => Strings.Crafting_Recipe,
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
                return parts.Length == 0 ? "" : string.Join(Strings.Crafting_Or, parts.Select(RecipeCategoryName));
            case CctTargetKind.ItemCategory:
                return parts.Length == 0 ? "" : string.Join(" and ", parts.Select(ItemCategoryName));
            default:
                return target ?? "";
        }
    }
}
