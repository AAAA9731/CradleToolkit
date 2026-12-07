using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell.Interop;

namespace CradleToolkit;

/// <summary>
/// 单文件生成器共用的输出部分：报错和警告（带行列号）、生成物第一行的源文件哈希、生成失败时的输出、交给 VS 的编码。
/// 所有生成器都从这里出去，格式在这里统一。生成物第一行 <c>// CradleSourceHash: …</c> 由 CradleMod.targets 的
/// CradleCheckGeneratedFiles 在编译前核对：源文件改了、生成物没跟上（生成失败，或在 VS 外改过）就报错。
/// </summary>
internal static class GeneratorOutput
{
    /// <summary>生成物第一行的前缀。CradleMod.targets 的 CradleCheckGeneratedFiles 认的是同一个串，两边要一起改。</summary>
    internal const string HashPrefix = "// CradleSourceHash: ";

    // 消息里写的行号。几种写法都是我们自己的生成器和 CradleLoader 解析器写出来的，见各自的注释。
    private static readonly Regex[] LineInMessage =
    {
        // "源 (line N): ..."（CmapDocument）、"... (line N)."（CUI 元素、CUI 解析的 XML 错误）。
        new Regex(@"\(line (\d+)\)", RegexOptions.CultureInvariant),
        // "... on line N."（CresDocument 的未知条目）。
        new Regex(@"\bon line (\d+)\b", RegexOptions.CultureInvariant),
        // 中文消息里的 "（第 N 行）"、"第 N 行有…"（CmapDocument、CUI 元素、CresDocument）。
        new Regex(@"第 (\d+) 行", RegexOptions.CultureInvariant),
        // "源(N): ..."（CctDocument）。
        new Regex(@"^[^(\r\n]*\((\d+)\): ", RegexOptions.CultureInvariant),
        // "源:N: ..."（CEffectSyntax）。
        new Regex(@"^[^:\r\n]*:(\d+): ", RegexOptions.CultureInvariant),
    };

    /// <summary>
    /// 异常对应的位置，行和列都从 1 开始，找不到的分量是 0。先看异常本身和它的内层异常（包装过的 XmlException 之类）上的行列信息，
    /// 再从各层消息里认行号。
    /// </summary>
    internal static (int Line, int Column) Locate(Exception ex)
    {
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            if (e is XmlException xml && xml.LineNumber > 0)
                return (xml.LineNumber, xml.LinePosition);
            if (e is IXmlLineInfo info && info.HasLineInfo())
                return (info.LineNumber, info.LinePosition);

            foreach (Regex pattern in LineInMessage)
            {
                Match match = pattern.Match(e.Message);
                if (match.Success && int.TryParse(match.Groups[1].Value, out int line) && line > 0)
                    return (line, 0);
            }
        }

        return (0, 0);
    }

    /// <summary>
    /// 报一条错误（进错误列表，编译失败时也会指向它）。<paramref name="line"/>、<paramref name="column"/> 从 1 开始，0 表示不知道；
    /// <paramref name="progress"/> 为 null 时什么也不做（genharness 之类直接调用时）。
    /// </summary>
    internal static void Error(IVsGeneratorProgress? progress, string message, int line, int column) =>
        Report(progress, 0, message, line, column);

    /// <summary>报一条警告（不挡生成）。行列的写法同 <see cref="Error"/>。</summary>
    internal static void Warning(IVsGeneratorProgress? progress, string message, int line, int column) =>
        Report(progress, 1, message, line, column);

    private static void Report(IVsGeneratorProgress? progress, int fWarning, string message, int line, int column)
    {
        // VS 的行列从 0 开始；这里从 1 开始，0 表示没有位置，两者都换成 0 给 VS。
        progress?.GeneratorError(fWarning, 0, message, line > 0 ? (uint)(line - 1) : 0, column > 0 ? (uint)(column - 1) : 0);
    }

    /// <summary>
    /// 源文件内容的哈希：去掉开头的 BOM，换行统一成 \n，按 UTF-8 算 SHA256，返回 64 位小写十六进制。
    /// 换行要统一：同一个文件在不同机器上（git autocrlf 等）换行可能不同，不统一的话会误报。
    /// CradleMod.targets 里的 CradleCheckGeneratedFilesTask 算的是同一个值，两边要一起改。
    /// </summary>
    internal static string SourceHash(string sourceText)
    {
        string text = sourceText.Length > 0 && sourceText[0] == '\uFEFF' ? sourceText.Substring(1) : sourceText;
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }
    }

    /// <summary>生成物第一行：<c>// CradleSourceHash: &lt;源文件哈希&gt;</c>（不带换行）。</summary>
    internal static string HashLine(string sourceText) => HashPrefix + SourceHash(sourceText);

    /// <summary>生成成功时的输出：哈希行，换行，然后是生成的代码。</summary>
    internal static string WithHashLine(string sourceText, string generated) => HashLine(sourceText) + "\n" + generated;

    /// <summary>
    /// 生成失败时的输出。第一行仍是哈希（和源文件对得上，所以 CradleMod.targets 不会再报另一个错），第二行是 #error，
    /// 让编译失败并指向原因。原因和文件名里的换行（C# 认的几种行结束都算）换成空格，免得 #error 只截到第一行。
    /// </summary>
    internal static string Failed(string sourceFileName, string sourceText, string reason) =>
        HashLine(sourceText) + "\n" +
        "#error " + OneLine(sourceFileName) + "：代码生成失败（" + OneLine(reason) +
        "）。请在错误列表里修正错误，然后重新保存文件。\n";

    private static string OneLine(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
            sb.Append(c is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029' ? ' ' : c);
        return sb.ToString();
    }

    /// <summary>
    /// 把输出文本按 UTF-8（不带 BOM）编码交给 VS，返回 S_OK。VS 只有在 S_OK 时才换掉原来的 .g.cs。
    /// </summary>
    internal static int Write(string text, IntPtr[] outputContents, out uint outputSize)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        IntPtr buffer = Marshal.AllocCoTaskMem(bytes.Length);
        Marshal.Copy(bytes, 0, buffer, bytes.Length);
        outputContents[0] = buffer;
        outputSize = (uint)bytes.Length;
        return VSConstants.S_OK;
    }

    /// <summary>
    /// 生成器的 catch 用：异常报成一条错误（能找到位置就带上），输出失败文本。返回 S_OK：返回失败的话 VS 保留旧的 .g.cs，
    /// 编译照常用旧内容，正是要避免的情况。
    /// </summary>
    internal static int Fail(IVsGeneratorProgress? progress, string sourcePath, string sourceText, Exception ex, IntPtr[] outputContents, out uint outputSize)
    {
        (int line, int column) = Locate(ex);
        Error(progress, ex.Message, line, column);
        return Write(Failed(Path.GetFileName(sourcePath), sourceText, ex.Message), outputContents, out outputSize);
    }

    /// <summary>
    /// 生成器正常走完、中间报过的诊断（<paramref name="reports"/>：消息、是否错误、行号从 1 开始）用这个收尾：全部报出去；
    /// 有错误就输出失败文本（第一条错误做原因），只有警告就输出哈希行加代码。
    /// </summary>
    internal static int Finish(IVsGeneratorProgress? progress, string sourcePath, string sourceText, string generated,
        IReadOnlyList<(string Message, bool IsError, int Line)> reports, IntPtr[] outputContents, out uint outputSize)
    {
        string? firstError = null;
        foreach ((string message, bool isError, int line) in reports)
        {
            if (isError)
            {
                Error(progress, message, line, 0);
                firstError ??= message;
            }
            else
            {
                Warning(progress, message, line, 0);
            }
        }

        string text = firstError == null
            ? WithHashLine(sourceText, generated)
            : Failed(Path.GetFileName(sourcePath), sourceText, firstError);
        return Write(text, outputContents, out outputSize);
    }
}
