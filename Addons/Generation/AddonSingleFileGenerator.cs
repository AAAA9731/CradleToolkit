using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using CradleLoader.Addons.Authoring;

namespace CradleToolkit.Addons.Generation;

public abstract class AddonSingleFileGenerator : IVsSingleFileGenerator
{
    protected abstract AddonDocumentKind Kind { get; }

    protected abstract string SourceExtension { get; }

    public int DefaultExtension(out string extension)
    {
        extension = SourceExtension + ".g.cs";
        return VSConstants.S_OK;
    }

    public int Generate(
        string inputFilePath,
        string inputFileContents,
        string defaultNamespace,
        IntPtr[] outputFileContents,
        out uint outputSize,
        IVsGeneratorProgress progress)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        outputSize = 0;

        try
        {
            string generated = Build(inputFilePath, inputFileContents, defaultNamespace,
                warning =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    GeneratorOutput.Warning(progress, warning, 0, 0);
                });
            return GeneratorOutput.Write(GeneratorOutput.WithHashLine(inputFileContents, generated), outputFileContents, out outputSize);
        }
        catch (Exception ex)
        {
            return GeneratorOutput.Fail(progress, inputFilePath, inputFileContents, ex, outputFileContents, out outputSize);
        }
    }

    /// <param name="warn">Hints that do not block generation (no owning item chosen yet), reported as warnings in the Error List.</param>
    internal string Build(string path, string source, string defaultNamespace, Action<string>? warn = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string className = Path.GetFileNameWithoutExtension(path);
        if (!AddonIdentifier.IsValidName(className))
        {
            throw new AddonFormatException(
                "'" + className + "' 不能用作生成的 C# 类型名（不是标识符，或者是 C# 关键字）。请给文件改名。");
        }

        // The generated class has an Id constant and forwarding methods; a class with the same name as them does not compile (CS0542).
        if (className is "Id" or "OnUse" or "OnExplode" or "OnEat" or "OnEquip" or "OnEnable" or "OnTrigger")
        {
            throw new AddonFormatException("'" + className + "' 是生成类的成员名。请给文件改名。");
        }

        // Name clashes in the same folder (same output file or class name, such as Potion.citem and Potion.cplugin) are reported here; this replaces the old check that only covered three definition kinds.
        GeneratedNameClash.ThrowIfClashing(path);

        string namespaceName = string.IsNullOrWhiteSpace(defaultNamespace)
            ? CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.FallbackNamespace
            : defaultNamespace.Trim();
        if (!AddonIdentifier.IsValidNamespace(namespaceName))
        {
            throw new AddonFormatException("'" + namespaceName + "' 不是合法的 C# 命名空间。");
        }

        AddonDefinitionDocument document = Parse(source);
        Validate(document);
        CheckCallbacks(path, className, namespaceName, document);

        // Plugins and skills with no owning item are not registered (the runtime reports and skips definitions without one); only the Id class is generated, and it still compiles.
        // The editor shows the same hint under the owning item field.
        string? missingOwner = MissingOwner(document);
        if (missingOwner != null)
        {
            warn?.Invoke(missingOwner);
        }

        foreach (string removed in RemovedCategoryWarnings(document))
        {
            warn?.Invoke(removed);
        }

        return AddonCSharpEmitter.Emit(document, className, namespaceName, SourceExtension, register: missingOwner == null,
            iconImage: ResolveIconImage(path, document),
            staffLookImage: document is ItemDefinitionDocument item ? ResolveStaffLook(path, item) : null);
    }

    /// <summary>
    /// When Icon is the id of a Res image, returns the field's full name so the generated code lets the runtime put the image into the icon atlas.
    /// For items and skills, reports an error when it is neither an index nor a known image; for plugins, an unknown value is treated as a vanilla plugin icon frame name.
    /// </summary>
    private static string? ResolveIconImage(string path, AddonDefinitionDocument document)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string icon = (CradleToolkit.Addons.ProjectSystem.AddonIcons.IconOf(document) ?? string.Empty).Trim();
        if (icon.Length == 0 || (document.Kind != AddonDocumentKind.Plugin && CradleToolkit.Addons.ProjectSystem.AddonIcons.IsGameIconNumber(icon)))
        {
            return null;
        }

        string? reference = FindResImage(path, icon);
        if (reference != null)
        {
            return reference;
        }

        if (document.Kind == AddonDocumentKind.Plugin)
        {
            return null;
        }

        throw new AddonFormatException("图标 '" + icon + "' 不是游戏图标编号，Res 里也没有这个 id 的图片（例如 Icons.Potion：.cres 文件里的一个 Image 条目）。");
    }

    /// <summary>Returns the image (with disk path) when the id matches one Res image; null when none matches; reports an error when several match (different namespaces).</summary>
    private static CradleToolkit.Cui.CuiVisualEditor.CradleImageResource? FindImage(string path, string id)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var images = CradleToolkit.Addons.ProjectSystem.AddonIcons.Matches(CradleToolkit.Addons.ProjectSystem.AddonIcons.CatalogFor(path), id);
        if (images.Count > 1)
        {
            throw new AddonFormatException("Res 里有好几张图片叫 " + id + " (" + string.Join("、", images.Select(x => x.Reference)) + "）。请写完整的名字。");
        }

        return images.Count == 1 ? images[0] : null;
    }

    /// <summary>Returns the field's full name when the id matches one Res image; null when none matches; reports an error when several match (different namespaces).</summary>
    private static string? FindResImage(string path, string id)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return FindImage(path, id)?.Reference;
    }

    /// <summary>Staff Look accepts only the id of a Res image (not a game icon index); returns null when empty.</summary>
    private static string? ResolveStaffLook(string path, ItemDefinitionDocument item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (item.ItemKind != AddonItemKind.Staff)
        {
            return null;
        }

        string look = (item.Staff.Look ?? string.Empty).Trim();
        if (look.Length == 0)
        {
            return null;
        }

        CradleToolkit.Cui.CuiVisualEditor.CradleImageResource? image = FindImage(path, look);
        if (image == null)
        {
            throw new AddonFormatException("法杖外观 '" + look + "' 不是 Res 图片的 id（例如 Icons.Staff：.cres 文件里的一个 Image 条目）。");
        }

        if (image.FilePath != null && File.Exists(image.FilePath))
        {
            string? problem = CradleToolkit.Addons.ProjectSystem.AddonStaffLooks.SizeProblem(image.FilePath);
            if (problem != null)
            {
                throw new AddonFormatException("法杖外观 '" + look + "：" + problem);
            }
        }

        return image.Reference;
    }

    /// <summary>
    /// When callbacks are on (or a skill has a trigger key), the generated code forwards to methods in the callback file. Mismatched files, methods or namespaces are reported here,
    /// which is clearer than a compile error saying "OnUse not found". When the callback file is open in VS, the editor's content is read.
    /// </summary>
    private static void CheckCallbacks(string path, string className, string namespaceName, AddonDefinitionDocument document)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        // Staffs and chests have no callbacks, so they are not checked.
        if (document is ItemDefinitionDocument item && (item.ItemKind == AddonItemKind.Staff || item.ItemKind == AddonItemKind.Chest))
        {
            return;
        }

        var callbacks = new List<string>();
        if (document.HasCallback)
        {
            callbacks.Add(document.CallbackName);
        }

        if (document is SkillDefinitionDocument { HasTrigger: true })
        {
            callbacks.Add(SkillDefinitionDocument.TriggerCallbackName);
        }

        if (callbacks.Count == 0)
        {
            return;
        }

        string codeBehindPath = CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.PathOf(path);
        string fileName = Path.GetFileName(codeBehindPath);
        string? text = CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.ReadText(codeBehindPath);
        if (text == null)
        {
            throw new AddonFormatException(fileName + " 不存在。请打开 " + Path.GetFileName(path) + " 并点击“转到 " + callbacks[0] + " ”来创建它。");
        }

        foreach (string callback in callbacks)
        {
            if (CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.FindMethodLine(text, className, callback) <= 0)
            {
                throw new AddonFormatException(fileName + " 里没有 " + callback + " 方法（类 " + className + "）。请在编辑器里点击“转到 " + callback + " ”来添加它。");
            }
        }

        // Namespace: the first namespace declaration in the file (including file-scoped); without one the class is in the global namespace.
        Match declared = Regex.Match(CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.BlankCommentsAndStrings(text), @"\bnamespace\s+([\w.]+)");
        string actual = declared.Success ? declared.Groups[1].Value : "(global)";
        if (!string.Equals(actual, namespaceName, StringComparison.Ordinal))
        {
            throw new AddonFormatException(
                fileName + " 声明的命名空间是 " + actual + "，但 " + Path.GetFileName(path) + " 生成到的是 " + namespaceName
                + "，所以类 " + className + " 的两半对不上。请修改 " + fileName + "（或者把文件挪回去）。");
        }
    }

    /// <summary>Checks staff attributes, orb color, head position and orb shape by the runtime's parsing rules.</summary>
    private static void ValidateStaff(ItemStaffDocument staff)
    {
        foreach (KeyValuePair<string, string> stat in staff.Stats)
        {
            if (!AddonStaffStats.TryParseValue(stat.Value, out _))
            {
                throw new AddonFormatException(
                    "法杖属性 '" + stat.Value + "' 不合法：请写一个数字，或写出 0 级和 4 级两个数字，例如 1 1.4。");
            }
        }

        if (!AddonColor.IsValidOptional(staff.Color))
        {
            throw new AddonFormatException("颜色 '" + staff.Color + "' 应该是 #RRGGBB 或 #AARRGGBB 的格式。");
        }

        if (float.IsNaN(staff.HeadX) || float.IsInfinity(staff.HeadX) || float.IsNaN(staff.HeadY) || float.IsInfinity(staff.HeadY))
        {
            throw new AddonFormatException("HeadX 和 HeadY 必须是数字。");
        }

        if (!AddonStaffStats.TryParseGlowPath(staff.GlowPath ?? string.Empty, out string glowError))
        {
            throw new AddonFormatException("光晕形状：" + glowError);
        }
    }

    /// <summary>Checks grenade type, damage, MP damage, radius and color by the runtime's parsing rules.</summary>
    private static void ValidateGrenade(ItemGrenadeDocument grenade)
    {
        if (AddonGrenadeTypes.Find(grenade.Type.Trim()) == null)
        {
            throw new AddonFormatException(
                "手雷类型 '" + grenade.Type + "' 不是以下之一：" + string.Join("、", AddonGrenadeTypes.All.Select(type => type.Name)) + "。");
        }

        CheckGrenadeNumbers("伤害", grenade.Damage, radius: false);
        CheckGrenadeNumbers("MP 伤害", grenade.MpDamage, radius: false);
        CheckGrenadeNumbers("半径", grenade.Radius, radius: true);

        if (!AddonColor.IsValidOptional(grenade.Color))
        {
            throw new AddonFormatException("颜色 '" + grenade.Color + "' 应该是 #RRGGBB 或 #AARRGGBB 的格式。");
        }
    }

    /// <summary>One number, or two numbers for Grade 0 and Grade 4; neither can be negative. Radius also cannot be 0.</summary>
    private static void CheckGrenadeNumbers(string field, string text, bool radius)
    {
        if (!AddonGradeValues.TryParse((text ?? string.Empty).Trim(), out float[] values) || values.Length == 0)
        {
            throw new AddonFormatException(
                field + " '" + text + "' 不合法：请写一个数字，或写出 0 级和 4 级两个数字，例如 220 350。");
        }

        if (radius && values.Any(number => number == 0f))
        {
            throw new AddonFormatException("手雷半径不能为 0。");
        }
    }

    /// <summary>Checks chest prizes and color by the runtime's parsing rules.</summary>
    private static void ValidateChest(ItemChestDocument chest)
    {
        if (!AddonChestPrizes.TryParse(chest.Prizes ?? string.Empty, out var prizes, out string prizeError))
        {
            throw new AddonFormatException(prizeError);
        }

        if (prizes.Count == 0)
        {
            throw new AddonFormatException("宝箱至少需要一个奖励。");
        }

        if (!AddonColor.IsValidOptional(chest.Color))
        {
            throw new AddonFormatException("颜色 '" + chest.Color + "' 应该是 #RRGGBB 或 #AARRGGBB 的格式。");
        }
    }

    /// <summary>Checks food fullness, effects and digestion speed by the runtime's parsing rules.</summary>
    private static void ValidateFood(ItemFoodDocument food)
    {
        if (food.Fullness < 1 || food.Fullness > AddonFoodEffects.MaxFullness)
        {
            throw new AddonFormatException("饱腹必须是 1 到 " + AddonFoodEffects.MaxFullness + " 之间的整数。");
        }

        if (!string.IsNullOrWhiteSpace(food.Effects) && !AddonFoodEffects.TryParse(food.Effects, out _, out string effectError))
        {
            throw new AddonFormatException(effectError);
        }

        if (float.IsNaN(food.DigestRate) || float.IsInfinity(food.DigestRate) || food.DigestRate <= 0f)
        {
            throw new AddonFormatException("消化速度必须是大于 0 的数字。");
        }
    }

    /// <summary>Checks Use and Cooking values by the runtime's parsing rules (AddonItemEffects); error messages go straight to the author.</summary>
    private static void ValidateItemEffects(ItemDefinitionDocument item)
    {
        var use = item.Use;
        if (!use.IsEmpty)
        {
            ValidateStatuses(use.Cure);
            ValidateStatuses(use.Apply);

            if (float.IsNaN(use.GradeMultiplier) || float.IsInfinity(use.GradeMultiplier) || use.GradeMultiplier < 0f)
            {
                throw new AddonFormatException("GradeMultiplier 必须是 0 或更大的数字。");
            }

            if (use.ApplyLevel < 0)
            {
                throw new AddonFormatException("ApplyLevel 不能为负数。");
            }
        }

        var cooking = item.Cooking;
        if (!cooking.IsEmpty)
        {
            var types = AddonItemEffects.Names(AddonItemEffects.CookingTypes);
            if (!types.Contains(cooking.Type))
            {
                throw new AddonFormatException("材料类型 '" + cooking.Type + "' 不是以下之一：" + string.Join("、", types) + "。");
            }

            if (cooking.Fullness < 0)
            {
                throw new AddonFormatException("饱腹不能为负数。");
            }

            if (!string.IsNullOrWhiteSpace(cooking.Effects) && !AddonItemEffects.TryParseCookingEffects(cooking.Effects, out _))
            {
                throw new AddonFormatException(
                    "料理效果 '" + cooking.Effects + "' 应该像 MAXHP:45|ATK_MAGIC:40 这样写（已知效果： "
                    + string.Join("、", AddonItemEffects.Names(AddonItemEffects.CookingEffects)) + "）。");
            }
        }
    }

    private static void ValidateStatuses(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !AddonItemEffects.TryParseList(value, AddonItemEffects.Names(AddonItemEffects.Statuses), out _))
        {
            throw new AddonFormatException(
                "状态 '" + value + "' 不是以下之一：" + string.Join("、", AddonItemEffects.Names(AddonItemEffects.Statuses)) + "。");
        }
    }

    /// <summary>One hint per removed flag (no longer offered by the editor) still written in a plain item's categories; generation ignores it.</summary>
    private static IEnumerable<string> RemovedCategoryWarnings(AddonDefinitionDocument document)
    {
        if (document is not ItemDefinitionDocument { ItemKind: AddonItemKind.Item } item)
        {
            yield break;
        }

        foreach (string part in (item.Category ?? string.Empty).Split('|'))
        {
            string flag = part.Trim();
            if (CradleToolkit.Addons.DefinitionEditor.AddonRemovedCategories.Reasons.TryGetValue(flag, out string? reason))
            {
                yield return "分类标记 '" + flag + "' 已不再使用（" + reason + "）；已忽略。";
            }
        }
    }

    private static string? MissingOwner(AddonDefinitionDocument document) => document switch
    {
        PluginDefinitionDocument plugin when string.IsNullOrWhiteSpace(plugin.ItemId) =>
            "请选择这个插件所属的物品。在那之前它不会加入游戏。",
        SkillDefinitionDocument skill when string.IsNullOrWhiteSpace(skill.ItemId) =>
            "请选择这个技能所属的物品。在那之前它不会加入游戏。",
        _ => null,
    };

    private AddonDefinitionDocument Parse(string source) =>
        CradleToolkit.Addons.ProjectSystem.AddonDocumentFiles.Parse(Kind, source);

    /// <summary>The editor shows the same hint under the field; these messages go to the Error List.</summary>
    private static void Validate(AddonDefinitionDocument document)
    {
        if (!AddonIdentifier.IsValidId(document.Id))
        {
            throw new AddonFormatException(
                "'" + document.Id + "' 不是合法的 id。请用小写字母和数字，各部分之间用点分隔，例如 mymod.potion。");
        }

        switch (document)
        {
            case ItemDefinitionDocument item:
                if (item.Price < 0 || item.StackLimit < 1)
                {
                    throw new AddonFormatException("价格不能为负数，堆叠上限至少为 1。");
                }

                if (!AddonColor.IsValidOptional(item.Color))
                {
                    throw new AddonFormatException("颜色 '" + item.Color + "' 应该是 #RRGGBB 或 #AARRGGBB 的格式。");
                }

                // Staffs, grenades, chests and food do not write uses and ingredients, so those two sections are neither generated nor checked.
                if (item.ItemKind == AddonItemKind.Staff)
                {
                    ValidateStaff(item.Staff);
                }
                else if (item.ItemKind == AddonItemKind.Grenade)
                {
                    ValidateGrenade(item.Grenade);
                }
                else if (item.ItemKind == AddonItemKind.Chest)
                {
                    ValidateChest(item.Chest);
                }
                else if (item.ItemKind == AddonItemKind.Food)
                {
                    ValidateFood(item.Food);
                }
                else
                {
                    ValidateItemEffects(item);
                }

                break;
            case PluginDefinitionDocument plugin:
                if (!string.IsNullOrWhiteSpace(plugin.ItemId) && !AddonIdentifier.IsValidId(plugin.ItemId))
                {
                    throw new AddonFormatException("'" + plugin.ItemId + "' 不是合法的物品 id。");
                }

                if (plugin.Cost < 0)
                {
                    throw new AddonFormatException("槽位占用不能为负数。");
                }

                break;
            case SkillDefinitionDocument skill:
                if (!string.IsNullOrWhiteSpace(skill.ItemId) && !AddonIdentifier.IsValidId(skill.ItemId))
                {
                    throw new AddonFormatException("'" + skill.ItemId + "' 不是合法的物品 id。");
                }

                if (!AddonSkillKeys.IsValidOptional(skill.TriggerKey))
                {
                    throw new AddonFormatException("触发键 '" + skill.TriggerKey + "' 不合法。请在编辑器里重新录制（点击“触发键”框并按下按键），或写游戏按键（如 ba+z）或键盘按键（如 Ctrl+G）。");
                }

                break;
        }
    }
}
