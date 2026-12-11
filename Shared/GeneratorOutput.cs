using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
#if !CRADLE_VSCODE
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell.Interop;
#endif

namespace CradleToolkit;

/// <summary>
/// Output parts shared by the single-file generators: errors and warnings (with line and column), the source hash on the first line of the output, the output on failure, and the encoding handed to VS.
/// Every generator goes through here so the format is uniform. The first output line <c>// CradleSourceHash: …</c> is checked before build by
/// CradleCheckGeneratedFiles in CradleMod.targets: it reports an error when the source changed and the output did not follow (generation failed, or edited outside VS).
/// </summary>
internal static class GeneratorOutput
{
    /// <summary>Prefix of the first output line. CradleCheckGeneratedFiles in CradleMod.targets matches the same string; change both together.</summary>
    internal const string HashPrefix = "// CradleSourceHash: ";

    // Line numbers written in messages. All these forms are written by our own generators and CradleLoader parsers; see their comments.
    private static readonly Regex[] LineInMessage =
    {
        // "source (line N): ..." (CmapDocument), "... (line N)." (CUI elements, XML errors from CUI parsing).
        new Regex(@"\(line (\d+)\)", RegexOptions.CultureInvariant),
        // "... on line N." (unknown entries in CresDocument).
        new Regex(@"\bon line (\d+)\b", RegexOptions.CultureInvariant),
        // The Chinese UI's form of "line N" (Strings.zh-Hans.resx); written with \u escapes so this file stays ASCII.
        new Regex(@"\u7B2C (\d+) \u884C", RegexOptions.CultureInvariant),
        // "source(N): ..." (CctDocument).
        new Regex(@"^[^(\r\n]*\((\d+)\): ", RegexOptions.CultureInvariant),
        // "source:N: ..." (CEffectSyntax).
        new Regex(@"^[^:\r\n]*:(\d+): ", RegexOptions.CultureInvariant),
    };

    /// <summary>
    /// Location for an exception, line and column 1-based, 0 for parts not found. Looks first at line/column info on the exception and its inner exceptions (wrapped XmlException and the like),
    /// then at line numbers in each level's message.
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

#if !CRADLE_VSCODE
    /// <summary>
    /// Reports an error (goes to the Error List; build failures also point to it). <paramref name="line"/> and <paramref name="column"/> are 1-based, 0 when unknown;
    /// does nothing when <paramref name="progress"/> is null (direct calls such as from genharness).
    /// </summary>
    internal static void Error(IVsGeneratorProgress? progress, string message, int line, int column) =>
        Report(progress, 0, message, line, column);

    /// <summary>Reports a warning (does not block generation). Line and column as in <see cref="Error"/>.</summary>
    internal static void Warning(IVsGeneratorProgress? progress, string message, int line, int column) =>
        Report(progress, 1, message, line, column);

    private static void Report(IVsGeneratorProgress? progress, int fWarning, string message, int line, int column)
    {
        // VS lines and columns are 0-based; here they are 1-based with 0 meaning no location, and both map to 0 for VS.
        progress?.GeneratorError(fWarning, 0, message, line > 0 ? (uint)(line - 1) : 0, column > 0 ? (uint)(column - 1) : 0);
    }

#endif
    /// <summary>
    /// Hash of the source content: leading BOM removed, line endings normalized to \n, SHA256 of UTF-8, returned as 64 lowercase hex digits.
    /// Line endings must be normalized: the same file can have different line endings on different machines (git autocrlf etc.), which would cause false errors.
    /// CradleCheckGeneratedFilesTask in CradleMod.targets computes the same value; change both together.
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

    /// <summary>First output line: <c>// CradleSourceHash: &lt;source hash&gt;</c> (without line break).</summary>
    internal static string HashLine(string sourceText) => HashPrefix + SourceHash(sourceText);

    /// <summary>Output on success: the hash line, a line break, then the generated code.</summary>
    internal static string WithHashLine(string sourceText, string generated) => HashLine(sourceText) + "\n" + generated;

    /// <summary>
    /// Output on failure. The first line is still the hash (it matches the source, so CradleMod.targets does not report a second error); the second line is #error,
    /// which fails the build and points to the Error List. The reason is not written into the file: it follows the UI language, and generated files stay English.
    /// Line breaks in the file name (any line terminator C# recognizes) become spaces so #error is not cut at the first line.
    /// </summary>
    internal static string Failed(string sourceFileName, string sourceText, string reason) =>
        HashLine(sourceText) + "\n" +
        "#error " + OneLine(sourceFileName) + ": code generation failed. Fix the errors in the Error List and save the file again.\n";

    private static string OneLine(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
            sb.Append(c is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029' ? ' ' : c);
        return sb.ToString();
    }

#if !CRADLE_VSCODE
    /// <summary>
    /// Encodes the output text as UTF-8 (no BOM), hands it to VS and returns S_OK. VS replaces the old .g.cs only on S_OK.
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
    /// For generator catch blocks: reports the exception as an error (with location when found) and writes the failure output. Returns S_OK: on failure VS would keep the old .g.cs
    /// and the build would keep using the old content, which is exactly what must be avoided.
    /// </summary>
    internal static int Fail(IVsGeneratorProgress? progress, string sourcePath, string sourceText, Exception ex, IntPtr[] outputContents, out uint outputSize)
    {
        (int line, int column) = Locate(ex);
        Error(progress, ex.Message, line, column);
        return Write(Failed(Path.GetFileName(sourcePath), sourceText, ex.Message), outputContents, out outputSize);
    }

    /// <summary>
    /// Finishes a generator that ran to completion with diagnostics reported along the way (<paramref name="reports"/>: message, whether it is an error, 1-based line): reports them all;
    /// with errors writes the failure output (first error as the reason); with only warnings writes the hash line plus code.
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
#endif
}
