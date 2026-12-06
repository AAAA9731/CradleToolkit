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
[Guid("e2e58522-8937-4437-aa19-f820657bdc9b")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleLangGenerator : IVsSingleFileGenerator
{
    public const string GeneratorName = "CradleLangGenerator";

    public int DefaultExtension(out string pbstrDefaultExtension)
    {
        // 带上源扩展名（VS 去掉 .clang 再拼这个值）：Foo.clang 输出 Foo.clang.g.cs，和同目录其它格式的同名文件不写到同一个文件。
        pbstrDefaultExtension = ".clang.g.cs";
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
            var reports = new List<(string Message, bool IsError, int Line)>();
            string generatedCode = GenerateCSharp(wszInputFilePath, bstrInputFileContents, wszDefaultNamespace,
                (message, isError, line) => reports.Add((message, isError, line)));
            return GeneratorOutput.Finish(pGenerateProgress, wszInputFilePath, bstrInputFileContents, generatedCode,
                reports, rgbOutputFileContents, out pcbOutput);
        }
        catch (Exception ex)
        {
            return GeneratorOutput.Fail(pGenerateProgress, wszInputFilePath, bstrInputFileContents, ex, rgbOutputFileContents, out pcbOutput);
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

    /// <summary>
    /// 说明写进 <c>///</c> 注释之前先把换行压成空格：第二行没有 <c>///</c> 前缀，会掉出注释，生成的代码编译失败。
    /// 除了 \r、\n，C# 还把 U+0085、U+2028、U+2029 当成行结束，一并换掉。
    /// </summary>
    static string FlattenComment(string comment) =>
        new string(comment.Replace("\r\n", " ").Select(c => c is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029' ? ' ' : c).ToArray());

    /// <summary>report(消息, 是否错误, 行号从 1 开始，0 表示没有行号)。解析失败时抛异常（输出失败文本），不生成空类。</summary>
    private static string GenerateCSharp(string inputFilePath, string inputFileContents, string defaultNamespace, Action<string, bool, int> report)
    {
        // 类名撞车只看文件名、和内容无关：放在解析之前报错，免得内容有错时作者先看到的是别的错误。
        GeneratedNameClash.ThrowIfClashing(inputFilePath);

        string fileName = Path.GetFileName(inputFilePath);
        string className = ComputeClassName(inputFilePath);
        string ns = ResolveNamespace(defaultNamespace);

        ClangDocument doc;
        try
        {
            // 空内容（刚新建）Parse 会返回空文档，照常生成空类；这里只处理真的解析失败。
            doc = ClangDocument.Parse(inputFileContents);
        }
        catch (Exception ex)
        {
            // 解析失败（比如合并冲突标记）不能悄悄生成空类：所有文案都会退回原始 Key，而且什么提示都没有。抛出去，由 Generate 报错；
            // 行号从内层的 XmlException 取（GeneratorOutput.Locate）。
            throw new InvalidDataException(fileName + ": " + ex.Message, ex);
        }

        var enabledCodes = new HashSet<string>(
            doc.Languages.Where(l => l.Enabled && !string.IsNullOrEmpty(l.Code)).Select(l => l.Code),
            StringComparer.OrdinalIgnoreCase);

        var members = new StringBuilder();
        var registrations = new StringBuilder();
        var keyByMember = new Dictionary<string, string>(StringComparer.Ordinal); // 属性名 → 占了它的那个 Key

        foreach (ClangEntry entry in doc.Entries)
        {
            if (string.IsNullOrEmpty(entry.Key))
                continue;

            string identifier = CSharpLiteral.SanitizeIdentifier(entry.Key);
            if (identifier == className)
                identifier += "_"; // 属性和外层类同名会编译失败（CS0542）。

            // Key 净化后撞名（比如 "shop.title" 和 "shop_title"）：后来的这个加序号，注册照常做，再报一条 warning。
            string member = identifier;
            if (keyByMember.TryGetValue(identifier, out string firstKey))
            {
                int n = 2;
                while (keyByMember.ContainsKey(identifier + "_" + n))
                    n++;
                member = identifier + "_" + n;
                report($"{fileName}: keys \"{firstKey}\" and \"{entry.Key}\" both map to the property name {identifier}; \"{entry.Key}\" is generated as {member}.", false, 0);
            }
            keyByMember.Add(member, entry.Key);

            string comment = string.IsNullOrEmpty(entry.Comment) ? "" : $"    /// <summary>{System.Security.SecurityElement.Escape(FlattenComment(entry.Comment))}</summary>\n";
            members.Append(comment)
                .Append("    public static string ").Append(member)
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
