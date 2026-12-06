using System;
using System.Collections.Generic;
using System.IO;
using CradleToolkit.AI.Generation;
using CradleToolkit.Cui;
using CradleToolkit.Cui.CuiVisualEditor;
using CradleToolkit.Lang;
using CradleToolkit.Magic;
using CradleToolkit.Map.Editor;

namespace CradleToolkit;

/// <summary>
/// 同一个文件夹里有两个源文件生成同名的类型时，在生成前报错，让作者改名。
/// 类型撞名：Fire.cmagic 和 Fire.ceffect 都生成 Fire，编译直接失败。不查的话，作者看到的只是一堆和文件名对不上的编译错误。
/// 输出文件名是"源文件全名 + .g.cs"，同一个文件夹里文件名不重复，输出也就不会互相覆盖，所以不查输出文件撞名。
/// 这里的扩展名和输出规则必须和 CradleToolkitPackage.GeneratorBindings 一致，两边要一起改。
/// </summary>
internal static class GeneratedNameClash
{
    // 我们的格式。输出一律是"源文件全名 + .g.cs"（Foo.cui 写 Foo.cui.g.cs），所以这里只用来认出是不是我们的格式。
    private static readonly string[] Extensions = { ".cui", ".clang", ".ceffect", ".cmap", ".cnpc", ".cai", ".cres", ".cmagic", ".citem", ".cplugin", ".cskill", ".cmapc", ".cct" };

    /// <summary>单文件生成器写出的文件名（不带目录）；不是我们的格式时为 null。</summary>
    internal static string? OutputNameOf(string sourcePath)
        => CanonicalExtension(sourcePath) is null ? null : Path.GetFileName(sourcePath) + ".g.cs";

    /// <summary>
    /// 生成代码里顶层类型的名字；不是我们的格式、或类型放在子命名空间里（.cmapc）时为 null。
    /// 直接调各生成器自己的命名函数，不在这里另抄一份规则，免得改了生成器却忘了这里。
    /// </summary>
    internal static string? TypeNameOf(string sourcePath)
    {
        string baseName = Path.GetFileNameWithoutExtension(sourcePath);
        switch (CanonicalExtension(sourcePath))
        {
            case ".cui":
                return CradleCuiGenerator.ComputeClassName(sourcePath);
            case ".clang":
            case ".cres":
                return CradleLangGenerator.ComputeClassName(sourcePath);
            case ".ceffect":
                return CSharpLiteral.SanitizeIdentifier(baseName);
            case ".cmap":
                return MapCodeBehind.ClassNameOf(sourcePath);
            case ".cct":
                // 类放在子命名空间 X.CctGenerated 里（和 .cmapc 一样），同名的别的文件不会撞，所以返回 null。
                return null;
            case ".cmagic":
                return MagicFileGroup.ClassNameOf(sourcePath);
            case ".citem":
            case ".cplugin":
            case ".cskill":
                return baseName;
            case ".cai":
                return CradleCaiGenerator.ComputeClassName(sourcePath);
            case ".cnpc":
                // 这个生成器只写一个注册类，类名是 X_CnpcRegistrar。
                return CSharpLiteral.SanitizeIdentifier(baseName) + "_CnpcRegistrar";
            default:
                return null;
        }
    }

    /// <summary>
    /// 同一个文件夹里有类型名相同的别的源文件时抛 <see cref="InvalidOperationException"/>。
    /// 生成器会把它转成 Error List 里的一行，并输出失败文本（<see cref="GeneratorOutput.Failed"/>），编译会报错，不再留着旧的生成文件。
    /// 文件夹不存在或读不了时不查：genharness 会拿 C:\x\Forest.cmap 这种不存在的路径直接调生成器。
    /// </summary>
    internal static void ThrowIfClashing(string sourcePath)
    {
        if (OutputNameOf(sourcePath) is null)
            return;

        string fullPath;
        var siblings = new List<string>();
        try
        {
            fullPath = Path.GetFullPath(sourcePath);
            // 整个读进列表再往下走：枚举是惰性的，读不了的错要在这个 try 里被捕获，不能漏到循环里。
            siblings.AddRange(Directory.EnumerateFiles(Path.GetDirectoryName(fullPath) ?? "", "*"));
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException || ex is IOException
            || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            return;
        }

        string self = Path.GetFileName(fullPath);
        string? ownType = TypeNameOf(fullPath);
        foreach (string sibling in siblings)
        {
            if (string.Equals(sibling, fullPath, StringComparison.OrdinalIgnoreCase))
                continue;

            // "*" 会把所有文件列出来，这里按扩展名精确筛：.cuix、.cs 这类不生成任何东西，跳过。
            if (OutputNameOf(sibling) is null)
                continue;

            string siblingName = Path.GetFileName(sibling);

            // 类型名区分大小写（C# 也是），所以这里用 Ordinal。
            string? siblingType = TypeNameOf(sibling);
            if (ownType is not null && siblingType is not null && string.Equals(ownType, siblingType, StringComparison.Ordinal))
                throw new InvalidOperationException($"{self} and {siblingName} are in the same folder and would both generate class {ownType}; rename one of them.");
        }
    }

    /// <summary>源文件的扩展名（统一成上面表里的写法）；不是我们的格式时为 null。大小写不敏感。</summary>
    private static string? CanonicalExtension(string sourcePath)
    {
        string extension = Path.GetExtension(sourcePath);
        return Array.Find(Extensions, known => string.Equals(known, extension, StringComparison.OrdinalIgnoreCase));
    }
}
