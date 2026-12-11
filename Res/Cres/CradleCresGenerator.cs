using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using CradleToolkit.Cui;
using CradleToolkit.Lang;
#if !CRADLE_VSCODE
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
#endif

namespace CradleToolkit.Res.Cres;

/// <summary>
/// .cres → C# single-file generator: generates one <c>[CLResourceFolder]</c> static class with one <c>[CLResource]</c> static field per entry;
/// CradleLoader's AutoBindScanner fills in the resources when the game starts. CUI's Image picker and the .cnpc generator both recognize these fields.
/// Any error makes the whole file output failure text (a compile error, with the reason in the Error List); entries with only warnings still generate fields.
/// </summary>
[ComVisible(true)]
[Guid("9d3e6a41-2c7b-4f08-b5e1-7a4c2d9f6b83")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleCresGenerator
#if !CRADLE_VSCODE
    : IVsSingleFileGenerator
#endif
{
    public const string GeneratorName = "CradleCresGenerator";

#if !CRADLE_VSCODE
    public int DefaultExtension(out string pbstrDefaultExtension)
    {
        // Include the source extension (VS strips .cres and appends this value) so it does not collide with the output of Icons.cui or Icons.clang with the same name.
        pbstrDefaultExtension = ".cres.g.cs";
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
            var reports = new List<(string Message, bool IsError, int Line)>();
            string code = GenerateCSharp(wszInputFilePath, bstrInputFileContents, wszDefaultNamespace,
                (message, isError, line) => reports.Add((message, isError, line)));
            return GeneratorOutput.Finish(pGenerateProgress, wszInputFilePath, bstrInputFileContents, code,
                reports, rgbOutputFileContents, out pcbOutput);
        }
        catch (Exception ex)
        {
            return GeneratorOutput.Fail(pGenerateProgress, wszInputFilePath, bstrInputFileContents, ex, rgbOutputFileContents, out pcbOutput);
        }
    }
#endif

    internal static string ComputeClassName(string inputFilePath) => CradleLangGenerator.ComputeClassName(inputFilePath);

    /// <summary>report(message, isError, line). Throws when parsing fails or the location is wrong, and Generate outputs failure text; problems with single entries go through report.</summary>
    internal static string GenerateCSharp(string inputFilePath, string contents, string defaultNamespace, Action<string, bool, int> report)
    {
        // A class name collision depends only on the file name, not the content: report it before parsing so the author does not see some other error first when the content is also wrong.
        GeneratedNameClash.ThrowIfClashing(inputFilePath);

        string fileName = Path.GetFileName(inputFilePath);
        // Throw when the file itself cannot be read (XML error, unknown entry, wrong location): Generate outputs failure text, with the line number taken from the inner XmlException or the message.
        CresDocument doc;
        try
        {
            doc = CresDocument.Parse(contents);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException(fileName + ": " + ex.Message, ex);
        }

        CresLocation location = CresLocation.Resolve(inputFilePath);
        if (location.Error != null)
        {
            throw new InvalidDataException(fileName + ": " + location.Error);
        }

        string className = ComputeClassName(inputFilePath);
        CresProblem?[] problems = CresValidation.Check(doc.Entries, location, className);

        var fields = new StringBuilder();
        for (int i = 0; i < doc.Entries.Count; i++)
        {
            CresEntry entry = doc.Entries[i];
            CresProblem? problem = problems[i];
            if (problem != null)
            {
                string who = string.IsNullOrEmpty(entry.Name) ? entry.File : entry.Name;
                report($"{fileName}: {who}: {problem.Message}", problem.IsError, entry.Line);
                if (problem.IsError)
                {
                    continue;
                }
            }

            if (fields.Length > 0)
            {
                fields.Append('\n');
            }

            string display = location.Display + "\\" + entry.File.Replace('/', '\\');
            fields.Append("        /// <summary>").Append(SecurityElement.Escape(display)).Append("</summary>\n")
                .Append("        [CLResource(\"").Append(CSharpLiteral.Escape(entry.File)).Append("\")]\n")
                .Append("        public static ").Append(CresKinds.FieldType(entry.Kind)).Append(' ').Append(entry.Name).Append(";\n");
        }

        // Fields are assigned by reflection at runtime; the compiler does not see the assignment.
        return new StringBuilder()
            .Append("// <auto-generated />\n")
            .Append("// Generated by CradleCresGenerator from ").Append(fileName).Append("\n\n")
            .Append("#pragma warning disable CS0649\n\n")
            .Append("using CradleLoader.Res;\n\n")
            .Append("namespace ").Append(CradleLangGenerator.ResolveNamespace(defaultNamespace)).Append('\n')
            .Append("{\n")
            .Append("    /// <summary>Files in ").Append(SecurityElement.Escape(location.Display)).Append(", loaded by CradleLoader when the game starts.</summary>\n")
            .Append("    [CLResourceFolder(\"").Append(CSharpLiteral.Escape(location.Folder)).Append("\")]\n")
            .Append("    internal static class ").Append(className).Append('\n')
            .Append("    {\n")
            .Append(fields)
            .Append("    }\n")
            .Append("}\n")
            .ToString();
    }
}
