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
        if (className is "Id" or "OnUse" or "OnEquip" or "OnEnable" or "OnTrigger")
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

        return AddonCSharpEmitter.Emit(document, className, namespaceName, SourceExtension, register: missingOwner == null,
            iconImage: ResolveIconImage(path, document));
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

        IReadOnlyList<CradleToolkit.Cui.CuiVisualEditor.CradleImageResource> images =
            CradleToolkit.Addons.ProjectSystem.AddonIcons.Matches(CradleToolkit.Addons.ProjectSystem.AddonIcons.CatalogFor(path), icon);
        if (images.Count == 1)
        {
            return images[0].Reference;
        }

        if (images.Count > 1)
        {
            throw new AddonFormatException("Several Res images are called " + icon + " (" + string.Join(", ", images.Select(x => x.Reference)) + "). Write the full name.");
        }

        if (document.Kind == AddonDocumentKind.Plugin)
        {
            return null;
        }

        throw new AddonFormatException("Icon '" + icon + "' isn't a game icon number, and no Res image has this id (like Icons.Potion: an Image entry in a .cres file).");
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
