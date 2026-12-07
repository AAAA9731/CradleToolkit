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
                "'" + className + "' cannot be used as a generated C# type name (not an identifier, or a C# keyword); rename the file.");
        }

        // The generated class has an Id constant and forwarding methods; a class with the same name as them does not compile (CS0542).
        if (className is "Id" or "OnUse" or "OnExplode" or "OnEat" or "OnEquip" or "OnEnable" or "OnTrigger")
        {
            throw new AddonFormatException("'" + className + "' is a member name of the generated class; rename the file.");
        }

        // Name clashes in the same folder (same output file or class name, such as Potion.citem and Potion.cplugin) are reported here; this replaces the old check that only covered three definition kinds.
        GeneratedNameClash.ThrowIfClashing(path);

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

        throw new AddonFormatException("Icon '" + icon + "' isn't a game icon number, and no Res image has this id (like Icons.Potion: an Image entry in a .cres file).");
    }

    /// <summary>Returns the image (with disk path) when the id matches one Res image; null when none matches; reports an error when several match (different namespaces).</summary>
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
            throw new AddonFormatException(fileName + " doesn't exist. Open " + Path.GetFileName(path) + " and click Go to " + callbacks[0] + " to create it.");
        }

        foreach (string callback in callbacks)
        {
            if (CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.FindMethodLine(text, className, callback) <= 0)
            {
                throw new AddonFormatException(fileName + " has no " + callback + " method in class " + className + ". Click Go to " + callback + " in the editor to add it.");
            }
        }

        // Namespace: the first namespace declaration in the file (including file-scoped); without one the class is in the global namespace.
        Match declared = Regex.Match(CradleToolkit.Addons.ProjectSystem.AddonCodeBehind.BlankCommentsAndStrings(text), @"\bnamespace\s+([\w.]+)");
        string actual = declared.Success ? declared.Groups[1].Value : "(global)";
        if (!string.Equals(actual, namespaceName, StringComparison.Ordinal))
        {
            throw new AddonFormatException(
                fileName + " declares namespace " + actual + " but " + Path.GetFileName(path) + " generates into " + namespaceName
                + ", so the two halves of class " + className + " don't meet. Change the namespace in " + fileName + " (or move the files back).");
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

    /// <summary>Checks grenade type, damage, MP damage, radius and color by the runtime's parsing rules.</summary>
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

    /// <summary>One number, or two numbers for Grade 0 and Grade 4; neither can be negative. Radius also cannot be 0.</summary>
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

    /// <summary>Checks chest prizes and color by the runtime's parsing rules.</summary>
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

    /// <summary>Checks food fullness, effects and digestion speed by the runtime's parsing rules.</summary>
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

    /// <summary>The editor shows the same hint under the field; these messages go to the Error List.</summary>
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
