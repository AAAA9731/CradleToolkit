using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using CradleLoader.Magic.Authoring;

namespace CradleToolkit.Magic.Generation;

/// <summary>
/// <c>.cmagic</c> → <c>.cmagic.g.cs</c> 单文件生成器。
///
/// 三文件一组：<c>ExampleMagic.cmagic</c>（静态参数，编辑器写）、
/// <c>ExampleMagic.cmagic.g.cs</c>（本生成器写）、<c>ExampleMagic.cmagic.cs</c>（作者写 RunAsync）。
///
/// 失败方式与仓库里其它几个生成器一致：抛异常 → 把那句话交给
/// <see cref="IVsGeneratorProgress.GeneratorError"/> → 返回 <c>E_FAIL</c>。没有错误码体系，
/// 因为 <c>.cmagic</c> 只有十来个字段；真正需要逐行诊断的是作者写的 C#，那是编译器的活。
///
/// 生成全部在内存完成，只有 <c>S_OK</c> 时才把缓冲区交出去——半份生成文件带来的一串 CS 错误
/// 远比一句"读不了这个文件"难查。失败时 Visual Studio 保留上一次成功的 <c>.g.cs</c>。
/// </summary>
[ComVisible(true)]
[Guid("f68048c2-8be0-4a86-90e3-ff6cd81ed8be")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleMagicGenerator : IVsSingleFileGenerator
{
    public const string GeneratorName = "CradleMagicGenerator";

    /// <summary>
    /// Visual Studio 的输出命名规则是"去掉源文件自己的扩展名再拼上 DefaultExtension"，
    /// 所以这里必须返回 <c>.cmagic.g.cs</c>，<c>ExampleMagic.cmagic</c> 才会输出
    /// <c>ExampleMagic.cmagic.g.cs</c>（而不是 <c>ExampleMagic.g.cs</c>）。
    /// </summary>
    public int DefaultExtension(out string pbstrDefaultExtension)
    {
        pbstrDefaultExtension = ".cmagic.g.cs";
        return VSConstants.S_OK;
    }

    public int Generate(
        string wszInputFilePath,
        string bstrInputFileContents,
        string wszDefaultNamespace,
        IntPtr[] rgbOutputFileContents,
        out uint pcbOutput,
        IVsGeneratorProgress pGenerateProgress)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        pcbOutput = 0;

        try
        {
            string generated = Build(wszInputFilePath, bstrInputFileContents, wszDefaultNamespace);

            byte[] bytes = Encoding.UTF8.GetBytes(generated);
            IntPtr buffer = Marshal.AllocCoTaskMem(bytes.Length);
            Marshal.Copy(bytes, 0, buffer, bytes.Length);

            rgbOutputFileContents[0] = buffer;
            pcbOutput = (uint)bytes.Length;
            return VSConstants.S_OK;
        }
        catch (Exception ex)
        {
            pGenerateProgress?.GeneratorError(0, 0, ex.Message, 0, 0);
            return VSConstants.E_FAIL;
        }
    }

    /// <summary>生成流程。读不下去或名字用不了时抛异常，由调用方转成 Error List 里的一行。</summary>
    internal static string Build(string inputFilePath, string inputFileContents, string defaultNamespace)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        // 同目录撞名要在解析之前报错：Fire.cmagic 和 Fire.ceffect 生成的类型同名，编译会失败。
        GeneratedNameClash.ThrowIfClashing(inputFilePath);

        string className = MagicFileGroup.ClassNameOf(inputFilePath);
        if (!MagicIdentifier.IsValidName(className))
        {
            throw new MagicFormatException(
                "'" + className + "' cannot be used as a C# class name; rename the .cmagic file.");
        }

        string namespaceName = ResolveNamespace(defaultNamespace);
        if (!MagicIdentifier.IsValidNamespace(namespaceName))
        {
            throw new MagicFormatException("'" + namespaceName + "' is not a valid C# namespace.");
        }

        MagicDefinitionDocument document = MagicDefinitionDocument.Parse(inputFileContents);

        // Id 是唯一一个不能靠默认值兜过去的字段：它要进注册表，还决定分配给玩家存档的数字 Id。
        // 其余字段填错只是数值不对，Id 填错的魔法根本注册不上，所以这里拦住而不是生成一份废定义。
        if (!MagicIdentifier.IsValidMagicId(document.Id))
        {
            throw new MagicFormatException(
                "'" + document.Id + "' is not a usable magic id; use at least two dot-separated segments, " +
                "for example 'mymod.fireball'.");
        }

        // 基本浮点字段写进生成代码时必须是有限数：NaN、无穷写出来是 NaNf、Infinityf，编译不过。
        RequireFinite(document.CastTime, "CastTime");
        RequireFinite(document.MpCrystalizeRatio, "MpCrystalizeRatio");
        RequireFinite(document.NeutralCrystalizeRatio, "NeutralCrystalizeRatio");
        RequireFinite(document.PrepareTime, "PrepareTime");
        RequireFinite(document.ManaDrainLock, "ManaDrainLock");
        RequireFinite(document.ShotgunRatio, "ShotgunRatio");
        RequireFinite(document.SuperArmorTiredTime, "SuperArmorTiredTime");

        // 自定义属性会成为生成类的静态成员：名字不合法、重复、与已有成员同名，或值和类型对不上，都会让生成代码编译不过或悄悄变成 0。
        // 和编辑器用同一份规则；有问题就报第一条，不生成。
        string? propertyProblem = MagicCustomPropertyRules.FirstProblem(document.Properties, className);
        if (propertyProblem != null)
        {
            throw new MagicFormatException(propertyProblem);
        }

        string? iconImage = ResolveIconImage(inputFilePath, document);

        string codeBehindPath = MagicFileGroup.CodeBehindPathOf(inputFilePath);
        if (!File.Exists(codeBehindPath))
        {
            // 正常路径上 MagicFileCoordinator 会先把骨架建好；走到这里说明作者把它删了。
            // 缺了它，生成的那一半 partial 引用不到 RunAsync。
            throw new MagicFormatException(
                "Missing " + Path.GetFileName(codeBehindPath) + "; it must declare 'partial class " +
                className + "' with " + MagicCodeBehindContract.SignatureText + ".");
        }

        return MagicCSharpEmitter.Emit(document, className, namespaceName, iconImage);
    }

    private static void RequireFinite(float value, string fieldName)
    {
        if (!MagicCustomPropertyRules.IsFinite(value))
        {
            throw new MagicFormatException("'" + fieldName + "' must be a finite number, not NaN or Infinity.");
        }
    }

    internal static string ResolveNamespace(string defaultNamespace) =>
        string.IsNullOrWhiteSpace(defaultNamespace)
            ? MagicCodeBehindContract.FallbackNamespace
            : defaultNamespace;

    /// <summary>
    /// Icon 写的是 Res 里一张图的 id 时返回它的全名，生成代码在运行时把图交给 CradleLoader。
    /// Icon 为空时返回 null；找不到或有几张同名时抛异常。
    /// </summary>
    private static string? ResolveIconImage(string inputFilePath, MagicDefinitionDocument document)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string icon = (document.Icon ?? "").Trim();
        if (icon.Length == 0)
        {
            return null;
        }

        var images = CradleToolkit.Addons.ProjectSystem.AddonIcons.Matches(
            CradleToolkit.Addons.ProjectSystem.AddonIcons.CatalogFor(inputFilePath), icon);
        if (images.Count == 1)
        {
            return images[0].Reference;
        }

        if (images.Count > 1)
        {
            throw new MagicFormatException(
                "Several Res images are called " + icon + " (" + string.Join(", ", images.Select(x => x.Reference)) + "). Write the full name.");
        }

        throw new MagicFormatException(
            "Icon '" + icon + "': no Res image has this id (like Icons.Fireball: an Image entry in a .cres file).");
    }
}
