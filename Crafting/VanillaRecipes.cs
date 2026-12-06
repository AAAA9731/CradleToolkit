// 原版配方的 key 表（游戏 0.30i，共 54 条）。Recipe 类的材料可以指向它们；数据来自游戏的 Data/recipe。
// 只用来做选择列表，没有这张表也不影响加载：编辑器里仍可手写任何 key，加载器安装时再查。
using System.Collections.Generic;
using CradleLoader.Crafting.Authoring;

namespace CradleToolkit.Crafting;

/// <summary>一条原版配方：配方 key 和它所在的台子。</summary>
internal sealed class CctVanillaRecipe
{
    public CctVanillaRecipe(string key, CctRecipeKind kind)
    {
        Key = key;
        Kind = kind;
    }

    public string Key { get; }

    public CctRecipeKind Kind { get; }
}

internal static class CctVanillaRecipes
{
    public static readonly IReadOnlyList<CctVanillaRecipe> All = new CctVanillaRecipe[]
    {
        new CctVanillaRecipe("bread", CctRecipeKind.Cook),
        new CctVanillaRecipe("sandwich", CctRecipeKind.Cook),
        new CctVanillaRecipe("burger", CctRecipeKind.Cook),
        new CctVanillaRecipe("salad", CctRecipeKind.Cook),
        new CctVanillaRecipe("oil", CctRecipeKind.Cook),
        new CctVanillaRecipe("steak", CctRecipeKind.Cook),
        new CctVanillaRecipe("fried_vegi", CctRecipeKind.Cook),
        new CctVanillaRecipe("fried_egg", CctRecipeKind.Cook),
        new CctVanillaRecipe("soup", CctRecipeKind.Cook),
        new CctVanillaRecipe("morning_set", CctRecipeKind.Cook),
        new CctVanillaRecipe("stew", CctRecipeKind.Cook),
        new CctVanillaRecipe("ration", CctRecipeKind.Cook),
        new CctVanillaRecipe("supersalad", CctRecipeKind.Cook),
        new CctVanillaRecipe("herbtea", CctRecipeKind.Cook),
        new CctVanillaRecipe("tortilla", CctRecipeKind.Cook),
        new CctVanillaRecipe("taco", CctRecipeKind.Cook),
        new CctVanillaRecipe("cream", CctRecipeKind.Cook),
        new CctVanillaRecipe("parfait", CctRecipeKind.Cook),
        new CctVanillaRecipe("waffle", CctRecipeKind.Cook),
        new CctVanillaRecipe("fried_potato", CctRecipeKind.Cook),
        new CctVanillaRecipe("fried_chicken", CctRecipeKind.Cook),
        new CctVanillaRecipe("fried_demon", CctRecipeKind.Cook),
        new CctVanillaRecipe("energydrink", CctRecipeKind.Cook),
        new CctVanillaRecipe("bottle0", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("mtr_bottle_life0", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("gummy_hp0", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("gummy_mp0", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("lunchbox", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("tool_woodchiper", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("mtr_elecboard", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("mtr_woodchip", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("throw_bomb", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("throw_lightbomb", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("throw_magicbomb", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("throwattach_enpower", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("throwattach_long", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("throwattach_suction", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("throwattach_chaser", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("throwattach_sensor", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("mtr_fishpond_feed", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("fishrod", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("precious_ooparts_cc_sporner", CctRecipeKind.Alchemy),
        new CctVanillaRecipe("aloma_water", CctRecipeKind.Aroma),
        new CctVanillaRecipe("yangkueifei", CctRecipeKind.Actihol),
        new CctVanillaRecipe("cassisorange", CctRecipeKind.Actihol),
        new CctVanillaRecipe("soltywolf", CctRecipeKind.Actihol),
        new CctVanillaRecipe("applecider", CctRecipeKind.Actihol),
        new CctVanillaRecipe("gintonic", CctRecipeKind.Actihol),
        new CctVanillaRecipe("sparklingwine", CctRecipeKind.Actihol),
        new CctVanillaRecipe("syotyusoda", CctRecipeKind.Actihol),
        new CctVanillaRecipe("amaretto", CctRecipeKind.Actihol),
        new CctVanillaRecipe("spirytus", CctRecipeKind.Actihol),
        new CctVanillaRecipe("liquir_ale", CctRecipeKind.Actihol),
        new CctVanillaRecipe("liquir_mead", CctRecipeKind.Actihol),
    };
}
