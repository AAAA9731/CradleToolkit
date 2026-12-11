using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
#if !CRADLE_VSCODE
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
#endif
using CradleLoader.Addons.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.Generation;

public abstract class AddonSingleFileGenerator
#if !CRADLE_VSCODE
    : IVsSingleFileGenerator
#endif
{
    protected abstract AddonDocumentKind Kind { get; }

    protected abstract string SourceExtension { get; }

#if !CRADLE_VSCODE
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
#endif

    /// <param name="warn">Hints that do not block generation (no owning item chosen yet), reported as warnings in the Error List.</param>
    internal string Build(string path, string source, string defaultNamespace, Action<string>? warn = null)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        string className = Path.GetFileNameWithoutExtension(path);
        if (!AddonIdentifier.IsValidName(className))
        {
            throw new AddonFormatException(
                "'" + className + Strings.Addons_CannotBeUsedAsAGenerated);
        }

        // The generated class has an Id constant and forwarding methods; a class with the same name as them does not compile (CS0542).
        if (className is "Id" or "OnUse" or "OnExplode" or "OnEat" or "OnEquip" or "OnEnable" or "OnTrigger")
        {
            throw new AddonFormatException("'" + className + Strings.Addons_IsAMemberNameOfThe);
        }

        // Name clashes in the same folder (same output file or class name, such as Potion.citem and Potion.cplugin) are reported here; this replaces the old check that only covered three definition kinds.
        GeneratedNameClash.ThrowIfClashing(path);

        string namespaceName = string.IsNullOrWhiteSpace(defaultNamespace)
            ? CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.FallbackNamespace
            : defaultNamespace.Trim();
        if (!AddonIdentifier.IsValidNamespace(namespaceName))
        {
            throw new AddonFormatException("'" + namespaceName + Strings.Addons_IsNotAValidCNamespace);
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
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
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

        throw new AddonFormatException(Strings.Addons_Icon2 + icon + Strings.Addons_IsnTAGameIconNumber);
    }

    /// <summary>Returns the image (with disk path) when the id matches one Res image; null when none matches; reports an error when several match (different namespaces).</summary>
    private static CradleToolkit.Cui.CuiVisualEditor.CradleImageResource? FindImage(string path, string id)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        var images = CradleToolkit.Addons.ProjectSystem.AddonIcons.Matches(CradleToolkit.Addons.ProjectSystem.AddonIcons.CatalogFor(path), id);
        if (images.Count > 1)
        {
            throw new AddonFormatException(Strings.Addons_SeveralResImagesAreCalled + id + " (" + string.Join(Strings.Addons_Symbol3, images.Select(x => x.Reference)) + Strings.Addons_WriteTheFullName);
        }

        return images.Count == 1 ? images[0] : null;
    }

    /// <summary>Returns the field's full name when the id matches one Res image; null when none matches; reports an error when several match (different namespaces).</summary>
    private static string? FindResImage(string path, string id)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        return FindImage(path, id)?.Reference;
    }

    /// <summary>Staff Look accepts only the id of a Res image (not a game icon index); returns null when empty.</summary>
    private static string? ResolveStaffLook(string path, ItemDefinitionDocument item)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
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
            throw new AddonFormatException(Strings.Addons_StaffLook + look + Strings.Addons_IsnTTheIdOfA);
        }

        if (image.FilePath != null && File.Exists(image.FilePath))
        {
            string? problem = CradleToolkit.Addons.ProjectSystem.AddonStaffLooks.SizeProblem(image.FilePath);
            if (problem != null)
            {
                throw new AddonFormatException(Strings.Addons_StaffLook + look + Strings.Addons_Symbol4 + problem);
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
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif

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
            throw new AddonFormatException(fileName + Strings.Addons_DoesnTExistOpen + Path.GetFileName(path) + Strings.Addons_AndClickGoTo + callbacks[0] + Strings.Addons_ToCreateIt);
        }

        foreach (string callback in callbacks)
        {
            if (CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.FindMethodLine(text, className, callback) <= 0)
            {
                throw new AddonFormatException(fileName + Strings.Addons_HasNo + callback + Strings.Addons_MethodInClass + className + Strings.Addons_ClickGoTo + callback + Strings.Addons_InTheEditorToAddIt);
            }
        }

        // Namespace: the first namespace declaration in the file (including file-scoped); without one the class is in the global namespace.
        Match declared = Regex.Match(CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.BlankCommentsAndStrings(text), @"\bnamespace\s+([\w.]+)");
        string actual = declared.Success ? declared.Groups[1].Value : "(global)";
        if (!string.Equals(actual, namespaceName, StringComparison.Ordinal))
        {
            throw new AddonFormatException(
                fileName + Strings.Addons_DeclaresNamespace + actual + Strings.Addons_But + Path.GetFileName(path) + Strings.Addons_GeneratesInto + namespaceName
                + Strings.Addons_SoTheTwoHalvesOfClass + className + Strings.Addons_DonTMeetChangeTheNamespace + fileName + Strings.Addons_OrMoveTheFilesBack);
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
                    Strings.Addons_StaffStats + stat.Value + Strings.Addons_ArenTValidWriteOneNumber);
            }
        }

        if (!AddonColor.IsValidOptional(staff.Color))
        {
            throw new AddonFormatException(Strings.Addons_Color2 + staff.Color + Strings.Addons_MustLookLikeRRGGBBOrAARRGGBB);
        }

        if (float.IsNaN(staff.HeadX) || float.IsInfinity(staff.HeadX) || float.IsNaN(staff.HeadY) || float.IsInfinity(staff.HeadY))
        {
            throw new AddonFormatException(Strings.Addons_HeadXAndHeadYMustBeNumbers);
        }

        if (!AddonStaffStats.TryParseGlowPath(staff.GlowPath ?? string.Empty, out string glowError))
        {
            throw new AddonFormatException(Strings.Addons_GlowShape2 + glowError);
        }
    }

    /// <summary>Checks grenade type, damage, MP damage, radius and color by the runtime's parsing rules.</summary>
    private static void ValidateGrenade(ItemGrenadeDocument grenade)
    {
        if (AddonGrenadeTypes.Find(grenade.Type.Trim()) == null)
        {
            throw new AddonFormatException(
                Strings.Addons_GrenadeType + grenade.Type + Strings.Addons_IsnTOneOf + string.Join(Strings.Addons_Symbol3, AddonGrenadeTypes.All.Select(type => type.Name)) + Strings.Addons_Symbol5);
        }

        CheckGrenadeNumbers(Strings.Addons_Damage, grenade.Damage, radius: false);
        CheckGrenadeNumbers(Strings.Addons_MPDamage, grenade.MpDamage, radius: false);
        CheckGrenadeNumbers(Strings.Addons_Radius, grenade.Radius, radius: true);

        if (!AddonColor.IsValidOptional(grenade.Color))
        {
            throw new AddonFormatException(Strings.Addons_Color2 + grenade.Color + Strings.Addons_MustLookLikeRRGGBBOrAARRGGBB);
        }
    }

    /// <summary>One number, or two numbers for Grade 0 and Grade 4; neither can be negative. Radius also cannot be 0.</summary>
    private static void CheckGrenadeNumbers(string field, string text, bool radius)
    {
        if (!AddonGradeValues.TryParse((text ?? string.Empty).Trim(), out float[] values) || values.Length == 0)
        {
            throw new AddonFormatException(
                field + " '" + text + Strings.Addons_IsnTValidWriteOneNumber);
        }

        if (radius && values.Any(number => number == 0f))
        {
            throw new AddonFormatException(Strings.Addons_TheGrenadeRadiusCanTBe);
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
            throw new AddonFormatException(Strings.Addons_AChestNeedsAtLeastOne);
        }

        if (!AddonColor.IsValidOptional(chest.Color))
        {
            throw new AddonFormatException(Strings.Addons_Color2 + chest.Color + Strings.Addons_MustLookLikeRRGGBBOrAARRGGBB);
        }
    }

    /// <summary>Checks food fullness, effects and digestion speed by the runtime's parsing rules.</summary>
    private static void ValidateFood(ItemFoodDocument food)
    {
        if (food.Fullness < 1 || food.Fullness > AddonFoodEffects.MaxFullness)
        {
            throw new AddonFormatException(Strings.Addons_FullnessMustBeAWholeNumber + AddonFoodEffects.MaxFullness + Strings.Addons_Symbol6);
        }

        if (!string.IsNullOrWhiteSpace(food.Effects) && !AddonFoodEffects.TryParse(food.Effects, out _, out string effectError))
        {
            throw new AddonFormatException(effectError);
        }

        if (float.IsNaN(food.DigestRate) || float.IsInfinity(food.DigestRate) || food.DigestRate <= 0f)
        {
            throw new AddonFormatException(Strings.Addons_DigestRateMustBeANumber);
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
                throw new AddonFormatException(Strings.Addons_GradeMultiplierMustBeANumber0);
            }

            if (use.ApplyLevel < 0)
            {
                throw new AddonFormatException(Strings.Addons_ApplyLevelCanTBeNegative);
            }
        }

        var cooking = item.Cooking;
        if (!cooking.IsEmpty)
        {
            var types = AddonItemEffects.Names(AddonItemEffects.CookingTypes);
            if (!types.Contains(cooking.Type))
            {
                throw new AddonFormatException(Strings.Addons_IngredientType2 + cooking.Type + Strings.Addons_IsnTOneOf + string.Join(Strings.Addons_Symbol3, types) + Strings.Addons_Symbol5);
            }

            if (cooking.Fullness < 0)
            {
                throw new AddonFormatException(Strings.Addons_FullnessCanTBeNegative);
            }

            if (!string.IsNullOrWhiteSpace(cooking.Effects) && !AddonItemEffects.TryParseCookingEffects(cooking.Effects, out _))
            {
                throw new AddonFormatException(
                    Strings.Addons_CookingEffects + cooking.Effects + Strings.Addons_ShouldLookLikeMAXHP45ATK
                    + string.Join(Strings.Addons_Symbol3, AddonItemEffects.Names(AddonItemEffects.CookingEffects)) + Strings.Addons_Symbol7);
            }
        }
    }

    private static void ValidateStatuses(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !AddonItemEffects.TryParseList(value, AddonItemEffects.Names(AddonItemEffects.Statuses), out _))
        {
            throw new AddonFormatException(
                Strings.Addons_Status + value + Strings.Addons_IsnTOneOf + string.Join(Strings.Addons_Symbol3, AddonItemEffects.Names(AddonItemEffects.Statuses)) + Strings.Addons_Symbol5);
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
                yield return Strings.Addons_CategoryFlag + flag + Strings.Addons_IsnTUsedAnyMore + reason + Strings.Addons_ItSIgnored;
            }
        }
    }

    private static string? MissingOwner(AddonDefinitionDocument document) => document switch
    {
        PluginDefinitionDocument plugin when string.IsNullOrWhiteSpace(plugin.ItemId) =>
            Strings.Addons_PickTheItemThisPluginBelongs,
        SkillDefinitionDocument skill when string.IsNullOrWhiteSpace(skill.ItemId) =>
            Strings.Addons_PickTheItemThisSkillBelongs,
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
                "'" + document.Id + Strings.Addons_IsNotAValidIdUse);
        }

        switch (document)
        {
            case ItemDefinitionDocument item:
                if (item.Price < 0 || item.StackLimit < 1)
                {
                    throw new AddonFormatException(Strings.Addons_PriceCanTBeNegativeAnd);
                }

                if (!AddonColor.IsValidOptional(item.Color))
                {
                    throw new AddonFormatException(Strings.Addons_Color2 + item.Color + Strings.Addons_MustLookLikeRRGGBBOrAARRGGBB);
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
                    throw new AddonFormatException("'" + plugin.ItemId + Strings.Addons_IsNotAValidItemId);
                }

                if (plugin.Cost < 0)
                {
                    throw new AddonFormatException(Strings.Addons_TheSlotCostCanTBe);
                }

                break;
            case SkillDefinitionDocument skill:
                if (!string.IsNullOrWhiteSpace(skill.ItemId) && !AddonIdentifier.IsValidId(skill.ItemId))
                {
                    throw new AddonFormatException("'" + skill.ItemId + Strings.Addons_IsNotAValidItemId);
                }

                if (!AddonSkillKeys.IsValidOptional(skill.TriggerKey))
                {
                    throw new AddonFormatException(Strings.Addons_TriggerKey + skill.TriggerKey + Strings.Addons_IsnTValidRecordItAgain);
                }

                break;
        }
    }
}
