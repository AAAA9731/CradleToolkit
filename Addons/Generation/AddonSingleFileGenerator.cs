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
                    progress?.GeneratorError(1, 0, warning, 0, 0);
                });
            byte[] bytes = Encoding.UTF8.GetBytes(generated);
            IntPtr buffer = Marshal.AllocCoTaskMem(bytes.Length);
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            outputFileContents[0] = buffer;
            outputSize = (uint)bytes.Length;
            return VSConstants.S_OK;
        }
        catch (Exception ex)
        {
            progress?.GeneratorError(0, 0, ex.Message, 0, 0);
            return VSConstants.E_FAIL;
        }
    }

    /// <param name="warn">不挡生成的提示（还没选所属物品），进错误列表的警告。</param>
    internal string Build(string path, string source, string defaultNamespace, Action<string>? warn = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string className = Path.GetFileNameWithoutExtension(path);
        if (!AddonIdentifier.IsValidName(className))
        {
            throw new AddonFormatException(
                "'" + className + "' cannot be used as a generated C# type name (not an identifier, or a C# keyword); rename the file.");
        }

        // 生成的类里有 Id 常量和转调方法，类名和它们同名编译不过（CS0542）。
        if (className is "Id" or "OnUse" or "OnExplode" or "OnEat" or "OnEquip" or "OnEnable" or "OnTrigger")
        {
            throw new AddonFormatException("'" + className + "' is a member name of the generated class; rename the file.");
        }

        CheckSiblingDefinitions(path, className);

        string namespaceName = string.IsNullOrWhiteSpace(defaultNamespace)
            ? CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.FallbackNamespace
            : defaultNamespace.Trim();
        if (!AddonIdentifier.IsValidNamespace(namespaceName))
        {
            throw new AddonFormatException("'" + namespaceName + "' is not a valid C# namespace.");
        }

        AddonDefinitionDocument document = Parse(source);
        Validate(document);
        CheckCallbacks(path, className, namespaceName, document);

        // 插件、技能还没选所属物品时不登记（运行时对没有所属物品的定义会报错跳过），只生成 Id 类，编译照常过。
        // 编辑器的所属物品字段下面有同样的提示。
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
    /// Icon 写的是 Res 里一张图的 id 时返回字段全名，生成代码交给运行时把图放进图标图集。
    /// 物品和技能写的既不是编号也找不到这张图时报错；插件找不到时当原版插件图标的帧名。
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

        throw new AddonFormatException("Icon '" + icon + "' isn't a game icon number, and no Res image has this id (like Icons.Potion: an Image entry in a .cres file).");
    }

    /// <summary>id 对上一张 Res 图时返回这张图（含磁盘路径）；对不上返回 null；对上好几张（不同命名空间）时报错。</summary>
    private static CradleToolkit.Cui.CuiVisualEditor.CradleImageResource? FindImage(string path, string id)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var images = CradleToolkit.Addons.ProjectSystem.AddonIcons.Matches(CradleToolkit.Addons.ProjectSystem.AddonIcons.CatalogFor(path), id);
        if (images.Count > 1)
        {
            throw new AddonFormatException("Several Res images are called " + id + " (" + string.Join(", ", images.Select(x => x.Reference)) + "). Write the full name.");
        }

        return images.Count == 1 ? images[0] : null;
    }

    /// <summary>id 对上一张 Res 图时返回它的字段全名；对不上返回 null；对上好几张（不同命名空间）时报错。</summary>
    private static string? FindResImage(string path, string id)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return FindImage(path, id)?.Reference;
    }

    /// <summary>法杖的 Look 只认 Res 里一张图的 id（不认游戏图标编号）；没写时返回 null。</summary>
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
            throw new AddonFormatException("Staff look '" + look + "' isn't the id of a Res image (like Icons.Staff: an Image entry in a .cres file).");
        }

        if (image.FilePath != null && File.Exists(image.FilePath))
        {
            string? problem = CradleToolkit.Addons.ProjectSystem.AddonStaffLooks.SizeProblem(image.FilePath);
            if (problem != null)
            {
                throw new AddonFormatException("Staff look '" + look + "': " + problem);
            }
        }

        return image.Reference;
    }

    /// <summary>同一文件夹里的 Potion.citem 和 Potion.cplugin 会生成两个同名的类（CS0102），报出来让作者改名。</summary>
    private static void CheckSiblingDefinitions(string path, string className)
    {
        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        foreach (string extension in new[] { ".citem", ".cplugin", ".cskill" })
        {
            string sibling = Path.Combine(directory, className + extension);
            if (!string.Equals(sibling, path, StringComparison.OrdinalIgnoreCase) && File.Exists(sibling))
            {
                throw new AddonFormatException(
                    Path.GetFileName(path) + " and " + Path.GetFileName(sibling) + " are in the same folder and would both generate class " + className + "; rename one of them.");
            }
        }
    }

    /// <summary>
    /// 开了回调（或技能有触发键）时，生成代码要转调回调文件里的方法。文件、方法、命名空间对不上时在这里报，
    /// 比编译时报"找不到 OnUse"好懂。回调文件在 VS 里开着时读编辑器里的内容。
    /// </summary>
    private static void CheckCallbacks(string path, string className, string namespaceName, AddonDefinitionDocument document)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        // 法杖和箱子没有回调，不检查。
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
            throw new AddonFormatException(fileName + " doesn't exist. Open " + Path.GetFileName(path) + " and click Go to " + callbacks[0] + " to create it.");
        }

        foreach (string callback in callbacks)
        {
            if (CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.FindMethodLine(text, className, callback) <= 0)
            {
                throw new AddonFormatException(fileName + " has no " + callback + " method in class " + className + ". Click Go to " + callback + " in the editor to add it.");
            }
        }

        // 命名空间：取文件里第一个 namespace 声明（含 file-scoped）；没有时类在全局命名空间。
        Match declared = Regex.Match(CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.BlankCommentsAndStrings(text), @"\bnamespace\s+([\w.]+)");
        string actual = declared.Success ? declared.Groups[1].Value : "(global)";
        if (!string.Equals(actual, namespaceName, StringComparison.Ordinal))
        {
            throw new AddonFormatException(
                fileName + " declares namespace " + actual + " but " + Path.GetFileName(path) + " generates into " + namespaceName
                + ", so the two halves of class " + className + " don't meet. Change the namespace in " + fileName + " (or move the files back).");
        }
    }

    /// <summary>法杖的属性、光球颜色、头的位置和光球形状，按运行时的解析规则检查。</summary>
    private static void ValidateStaff(ItemStaffDocument staff)
    {
        foreach (KeyValuePair<string, string> stat in staff.Stats)
        {
            if (!AddonStaffStats.TryParseValue(stat.Value, out _))
            {
                throw new AddonFormatException(
                    "Staff stats '" + stat.Value + "' aren't valid: write one number, or the grade 0 and grade 4 numbers, like 1 1.4.");
            }
        }

        if (!AddonColor.IsValidOptional(staff.Color))
        {
            throw new AddonFormatException("Color '" + staff.Color + "' must look like #RRGGBB or #AARRGGBB.");
        }

        if (float.IsNaN(staff.HeadX) || float.IsInfinity(staff.HeadX) || float.IsNaN(staff.HeadY) || float.IsInfinity(staff.HeadY))
        {
            throw new AddonFormatException("HeadX and HeadY must be numbers.");
        }

        if (!AddonStaffStats.TryParseGlowPath(staff.GlowPath ?? string.Empty, out string glowError))
        {
            throw new AddonFormatException("Glow shape: " + glowError);
        }
    }

    /// <summary>手雷的类型、伤害、MP 伤害、半径和颜色，按运行时的解析规则检查。</summary>
    private static void ValidateGrenade(ItemGrenadeDocument grenade)
    {
        if (AddonGrenadeTypes.Find(grenade.Type.Trim()) == null)
        {
            throw new AddonFormatException(
                "Grenade type '" + grenade.Type + "' isn't one of: " + string.Join(", ", AddonGrenadeTypes.All.Select(type => type.Name)) + ".");
        }

        CheckGrenadeNumbers("Damage", grenade.Damage, radius: false);
        CheckGrenadeNumbers("MP damage", grenade.MpDamage, radius: false);
        CheckGrenadeNumbers("Radius", grenade.Radius, radius: true);

        if (!AddonColor.IsValidOptional(grenade.Color))
        {
            throw new AddonFormatException("Color '" + grenade.Color + "' must look like #RRGGBB or #AARRGGBB.");
        }
    }

    /// <summary>一个数，或 Grade 0 和 Grade 4 两个数；都不能是负数。半径还不能是 0。</summary>
    private static void CheckGrenadeNumbers(string field, string text, bool radius)
    {
        if (!AddonGradeValues.TryParse((text ?? string.Empty).Trim(), out float[] values) || values.Length == 0)
        {
            throw new AddonFormatException(
                field + " '" + text + "' isn't valid: write one number, or the grade 0 and grade 4 numbers, like 220 350.");
        }

        if (radius && values.Any(number => number == 0f))
        {
            throw new AddonFormatException("The grenade radius can't be 0.");
        }
    }

    /// <summary>箱子的奖品和颜色，按运行时的解析规则检查。</summary>
    private static void ValidateChest(ItemChestDocument chest)
    {
        if (!AddonChestPrizes.TryParse(chest.Prizes ?? string.Empty, out var prizes, out string prizeError))
        {
            throw new AddonFormatException(prizeError);
        }

        if (prizes.Count == 0)
        {
            throw new AddonFormatException("A chest needs at least one prize.");
        }

        if (!AddonColor.IsValidOptional(chest.Color))
        {
            throw new AddonFormatException("Color '" + chest.Color + "' must look like #RRGGBB or #AARRGGBB.");
        }
    }

    /// <summary>食物的饱腹、效果和消化速度，按运行时的解析规则检查。</summary>
    private static void ValidateFood(ItemFoodDocument food)
    {
        if (food.Fullness < 1 || food.Fullness > AddonFoodEffects.MaxFullness)
        {
            throw new AddonFormatException("Fullness must be a whole number from 1 to " + AddonFoodEffects.MaxFullness + ".");
        }

        if (!string.IsNullOrWhiteSpace(food.Effects) && !AddonFoodEffects.TryParse(food.Effects, out _, out string effectError))
        {
            throw new AddonFormatException(effectError);
        }

        if (float.IsNaN(food.DigestRate) || float.IsInfinity(food.DigestRate) || food.DigestRate <= 0f)
        {
            throw new AddonFormatException("Digest rate must be a number above 0.");
        }
    }

    /// <summary>Use 和 Cooking 的取值按运行时的解析规则检查（AddonItemEffects），错误信息直接给作者看。</summary>
    private static void ValidateItemEffects(ItemDefinitionDocument item)
    {
        var use = item.Use;
        if (!use.IsEmpty)
        {
            ValidateStatuses(use.Cure);
            ValidateStatuses(use.Apply);

            if (float.IsNaN(use.GradeMultiplier) || float.IsInfinity(use.GradeMultiplier) || use.GradeMultiplier < 0f)
            {
                throw new AddonFormatException("GradeMultiplier must be a number, 0 or more.");
            }

            if (use.ApplyLevel < 0)
            {
                throw new AddonFormatException("ApplyLevel can't be negative.");
            }
        }

        var cooking = item.Cooking;
        if (!cooking.IsEmpty)
        {
            var types = AddonItemEffects.Names(AddonItemEffects.CookingTypes);
            if (!types.Contains(cooking.Type))
            {
                throw new AddonFormatException("Ingredient type '" + cooking.Type + "' isn't one of: " + string.Join(", ", types) + ".");
            }

            if (cooking.Fullness < 0)
            {
                throw new AddonFormatException("Fullness can't be negative.");
            }

            if (!string.IsNullOrWhiteSpace(cooking.Effects) && !AddonItemEffects.TryParseCookingEffects(cooking.Effects, out _))
            {
                throw new AddonFormatException(
                    "Cooking effects '" + cooking.Effects + "' should look like MAXHP:45|ATK_MAGIC:40 (known effects: "
                    + string.Join(", ", AddonItemEffects.Names(AddonItemEffects.CookingEffects)) + ").");
            }
        }
    }

    private static void ValidateStatuses(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !AddonItemEffects.TryParseList(value, AddonItemEffects.Names(AddonItemEffects.Statuses), out _))
        {
            throw new AddonFormatException(
                "Status '" + value + "' isn't one of: " + string.Join(", ", AddonItemEffects.Names(AddonItemEffects.Statuses)) + ".");
        }
    }

    /// <summary>普通物品的分类里还写着已删的标志（编辑器不再提供）时，每个标志给一条提示；生成时忽略它。</summary>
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
                yield return "Category flag '" + flag + "' isn't used any more (" + reason + "); it's ignored.";
            }
        }
    }

    private static string? MissingOwner(AddonDefinitionDocument document) => document switch
    {
        PluginDefinitionDocument plugin when string.IsNullOrWhiteSpace(plugin.ItemId) =>
            "Pick the item this plugin belongs to. Until then it isn't added to the game.",
        SkillDefinitionDocument skill when string.IsNullOrWhiteSpace(skill.ItemId) =>
            "Pick the item this skill belongs to. Until then it isn't added to the game.",
        _ => null,
    };

    private AddonDefinitionDocument Parse(string source) =>
        CradleToolkit.Addons.ProjectSystem.AddonDocumentFiles.Parse(Kind, source);

    /// <summary>编辑器在字段下面给同样的提示；这里的消息进错误列表。</summary>
    private static void Validate(AddonDefinitionDocument document)
    {
        if (!AddonIdentifier.IsValidId(document.Id))
        {
            throw new AddonFormatException(
                "'" + document.Id + "' is not a valid id. Use lowercase letters and digits with a dot, for example mymod.potion.");
        }

        switch (document)
        {
            case ItemDefinitionDocument item:
                if (item.Price < 0 || item.StackLimit < 1)
                {
                    throw new AddonFormatException("Price can't be negative and the stack limit must be at least 1.");
                }

                if (!AddonColor.IsValidOptional(item.Color))
                {
                    throw new AddonFormatException("Color '" + item.Color + "' must look like #RRGGBB or #AARRGGBB.");
                }

                // 法杖、手雷、箱子、食物不写用途和食材，那两块数据不生成，也不查。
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
                    throw new AddonFormatException("'" + plugin.ItemId + "' is not a valid item id.");
                }

                if (plugin.Cost < 0)
                {
                    throw new AddonFormatException("The slot cost can't be negative.");
                }

                break;
            case SkillDefinitionDocument skill:
                if (!string.IsNullOrWhiteSpace(skill.ItemId) && !AddonIdentifier.IsValidId(skill.ItemId))
                {
                    throw new AddonFormatException("'" + skill.ItemId + "' is not a valid item id.");
                }

                if (!AddonSkillKeys.IsValidOptional(skill.TriggerKey))
                {
                    throw new AddonFormatException("Trigger key '" + skill.TriggerKey + "' isn't valid. Record it again in the editor (click the Trigger keys box and press the keys), or write game buttons like ba+z or keyboard keys like Ctrl+G.");
                }

                break;
        }
    }
}
