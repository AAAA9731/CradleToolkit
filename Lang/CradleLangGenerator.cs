using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using CradleToolkit.Cui;

namespace CradleToolkit.Lang;

/// <summary>
/// .clang → C# 单文件生成器。文件里的每个 Key 生成两样东西：
/// <list type="bullet">
/// <item>一个只读静态属性，每次读取都调用 <c>CradleLoader.Localization.ClangRuntime.Get(key)</c>，
/// 按游戏当前语言取文案，没有这种语言时退回中性值；不缓存，切换语言后下次读取就是新语言。</item>
/// <item>一个标了 <c>[ClangAutoRegistration]</c>、实现 <c>IClangRegistrar</c> 的注册类，
/// 把 Key、中性值和各启用语言的文案交给 <c>ClangRuntime.Register</c>。CradleLoader 在
/// <c>Plugin.Start</c> 里扫到并调用它，所以发布包里不用带 <c>.clang</c> 文件。</item>
/// </list>
/// 属性所在的类是 <c>internal</c>：一个 .clang 只给它所在的程序集用。不生成 code-behind 骨架。
/// </summary>
// 独立 GUID：不能和 CradleCuiGenerator 共用，见它代码里的同类说明。
[ComVisible(true)]
[Guid("6f1a2b3c-8d4e-4f5a-9b6c-7d8e9f0a1b2c")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleLangGenerator : IVsSingleFileGenerator
{
    public const string GeneratorName = "CradleLangGenerator";

    public int DefaultExtension(out string pbstrDefaultExtension)
    {
        // Foo.clang -> Foo.g.cs（VS 会先去掉 .clang 再拼上这个扩展名）。
        pbstrDefaultExtension = ".g.cs";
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
        // VS 保证单文件生成器在主线程上调用；显式断言而不是隐式依赖这个前提。
        ThreadHelper.ThrowIfNotOnUIThread();
        pcbOutput = 0;

        try
        {
            string generatedCode = GenerateCSharp(wszInputFilePath, bstrInputFileContents, wszDefaultNamespace);

            byte[] bytes = Encoding.UTF8.GetBytes(generatedCode);
            IntPtr outputBuffer = Marshal.AllocCoTaskMem(bytes.Length);
            Marshal.Copy(bytes, 0, outputBuffer, bytes.Length);

            rgbOutputFileContents[0] = outputBuffer;
            pcbOutput = (uint)bytes.Length;
            return VSConstants.S_OK;
        }
        catch (Exception ex)
        {
            pGenerateProgress?.GeneratorError(0, 0, ex.Message, 0, 0);
            return VSConstants.E_FAIL;
        }
    }

    internal static string ComputeClassName(string inputFilePath)
        => CSharpLiteral.SanitizeIdentifier(Path.GetFileNameWithoutExtension(inputFilePath));

    internal static string ResolveNamespace(string defaultNamespace)
        => string.IsNullOrWhiteSpace(defaultNamespace) ? "Cradle.Generated" : defaultNamespace;

    /// <summary>
    /// <see cref="CSharpLiteral.Escape"/> 只处理反斜杠/双引号，够用于 .cui 那边的标识符类
    /// 字面量。这里的文案是用户自由文本，Long 类型经常带真换行——不转义会生成非法的单行
    /// 字符串字面量，编译直接失败，所以本地额外转一遍 <c>\r</c>/<c>\n</c>，不改共用的
    /// <see cref="CSharpLiteral"/>（别的调用方目前用不到，也没必要跟着改行为）。
    /// </summary>
    static string EscapeLiteral(string value) =>
        CSharpLiteral.Escape(value).Replace("\r", "\\r").Replace("\n", "\\n");

    private static string GenerateCSharp(string inputFilePath, string inputFileContents, string defaultNamespace)
    {
        string className = ComputeClassName(inputFilePath);
        string ns = ResolveNamespace(defaultNamespace);

        ClangDocument doc;
        try
        {
            doc = ClangDocument.Parse(inputFileContents);
        }
        catch (Exception ex)
        {
            // 内容为空或暂时不是合法 XML（刚新建、还没保存过一次）时退回一个空类，
            // 不让整个生成过程失败——和 CradleCuiGenerator.ParseRoot 的容错策略一致。
            System.Diagnostics.Debug.WriteLine($"CradleToolkit: failed to parse {inputFilePath}, generating an empty class: {ex.Message}");
            doc = new ClangDocument();
        }

        var enabledCodes = new HashSet<string>(
            doc.Languages.Where(l => l.Enabled && !string.IsNullOrEmpty(l.Code)).Select(l => l.Code),
            StringComparer.OrdinalIgnoreCase);

        var members = new StringBuilder();
        var registrations = new StringBuilder();
        var usedIdentifiers = new HashSet<string>(StringComparer.Ordinal);

        foreach (ClangEntry entry in doc.Entries)
        {
            if (string.IsNullOrEmpty(entry.Key))
                continue;

            string identifier = CSharpLiteral.SanitizeIdentifier(entry.Key);
            if (!usedIdentifiers.Add(identifier))
                continue; // Key 净化后撞名，保留先出现的那个，避免生成的类编译失败。

            string comment = string.IsNullOrEmpty(entry.Comment) ? "" : $"    /// <summary>{System.Security.SecurityElement.Escape(entry.Comment)}</summary>\n";
            members.Append(comment)
                .Append("    public static string ").Append(identifier)
                .Append(" => global::CradleLoader.Localization.ClangRuntime.Get(\"")
                .Append(CSharpLiteral.Escape(entry.Key)).Append("\");\n");

            registrations.Append("        global::CradleLoader.Localization.ClangRuntime.Register(\"")
                .Append(CSharpLiteral.Escape(entry.Key)).Append("\", \"")
                .Append(EscapeLiteral(entry.NeutralValue)).Append("\",\n")
                .Append("            new global::System.Collections.Generic.Dictionary<string, string>\n")
                .Append("            {\n");

            foreach (KeyValuePair<string, string> kv in entry.Values)
            {
                if (!enabledCodes.Contains(kv.Key))
                    continue; // 禁用的语言列不参与生成/注册，数据仍然留在 .clang 文件里。

                registrations.Append("                [\"").Append(CSharpLiteral.Escape(kv.Key)).Append("\"] = \"")
                    .Append(EscapeLiteral(kv.Value)).Append("\",\n");
            }

            registrations.Append("            });\n");
        }

        return $$"""
            // <auto-generated />
            // Generated by CradleLangGenerator from {{Path.GetFileName(inputFilePath)}}

            namespace {{ns}}
            {
                internal static class {{className}}
                {
            {{members}}    }

                [global::CradleLoader.Localization.ClangAutoRegistration]
                public sealed class {{className}}_ClangRegistrar : global::CradleLoader.Localization.IClangRegistrar
                {
                    public void Register()
                    {
            {{registrations}}    }
                }
            }
            """;
    }
}
