using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
#if !CRADLE_VSCODE
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
#endif
using CradleToolkit.Cui;
using CradleToolkit.Localization;

namespace CradleToolkit.Lang;

/// <summary>
/// Single-file generator .clang → C#. Each Key in the file generates two things:
/// <list type="bullet">
/// <item>A read-only static property that calls <c>CradleLoader.Localization.ClangRuntime.Get(key)</c> on every read,
/// returning the text for the game's current language, or the neutral value when that language is missing; nothing is cached, so after a language switch the next read is in the new language.</item>
/// <item>A registrar class marked <c>[ClangAutoRegistration]</c> and implementing <c>IClangRegistrar</c>,
/// which hands the Keys, neutral values and text of each enabled language to <c>ClangRuntime.Register</c>. CradleLoader finds and calls it in
/// <c>Plugin.Start</c>, so release packages need not include the <c>.clang</c> file.</item>
/// </list>
/// The class holding the properties is <c>internal</c>: a .clang is only for its own assembly. No code-behind skeleton is generated.
/// </summary>
// Separate GUID: must not be shared with CradleCuiGenerator; see the note in its code.
[ComVisible(true)]
[Guid("e2e58522-8937-4437-aa19-f820657bdc9b")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleLangGenerator
#if !CRADLE_VSCODE
    : IVsSingleFileGenerator
#endif
{
    public const string GeneratorName = "CradleLangGenerator";

#if !CRADLE_VSCODE
    public int DefaultExtension(out string pbstrDefaultExtension)
    {
        // Includes the source extension (VS strips .clang and appends this value): Foo.clang outputs Foo.clang.g.cs, so it does not write to the same file as same-named files of other formats in the folder.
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
        // VS guarantees single-file generators are called on the main thread; assert it explicitly instead of relying on it implicitly.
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
#endif

    internal static string ComputeClassName(string inputFilePath)
        => CSharpLiteral.SanitizeIdentifier(Path.GetFileNameWithoutExtension(inputFilePath));

    internal static string ResolveNamespace(string defaultNamespace)
        => string.IsNullOrWhiteSpace(defaultNamespace) ? "Cradle.Generated" : defaultNamespace;

    /// <summary>
    /// <see cref="CSharpLiteral.Escape"/> only handles backslashes and double quotes, which is enough for the identifier-like
    /// literals on the .cui side. Text here is free user text and Long entries often contain real line breaks; unescaped, they would produce invalid single-line
    /// string literals and fail the build, so <c>\r</c>/<c>\n</c> are escaped again locally without changing the shared
    /// <see cref="CSharpLiteral"/> (other callers do not need it, and their behavior need not change).
    /// </summary>
    static string EscapeLiteral(string value) =>
        CSharpLiteral.Escape(value).Replace("\r", "\\r").Replace("\n", "\\n");

    /// <summary>
    /// Collapses line breaks in the description to spaces before writing it into a <c>///</c> comment: a second line without the <c>///</c> prefix would fall out of the comment and break the generated code.
    /// Besides \r and \n, C# also treats U+0085, U+2028 and U+2029 as line terminators; they are replaced too.
    /// </summary>
    static string FlattenComment(string comment) =>
        new string(comment.Replace("\r\n", " ").Select(c => c is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029' ? ' ' : c).ToArray());

    /// <summary>report(message, is error, 1-based line, 0 for none). Throws on parse failure (writing the failure output) instead of generating an empty class.</summary>
    internal static string GenerateCSharp(string inputFilePath, string inputFileContents, string defaultNamespace, Action<string, bool, int> report)
    {
        // Class name clashes depend only on file names, not content: report them before parsing, so the author does not see some other error first when the content is broken.
        GeneratedNameClash.ThrowIfClashing(inputFilePath);

        string fileName = Path.GetFileName(inputFilePath);
        string className = ComputeClassName(inputFilePath);
        string ns = ResolveNamespace(defaultNamespace);

        ClangDocument doc;
        try
        {
            // Empty content (just created) parses to an empty document and generates an empty class as usual; only real parse failures are handled here.
            doc = ClangDocument.Parse(inputFileContents);
        }
        catch (Exception ex)
        {
            // A parse failure (e.g. merge conflict markers) must not silently generate an empty class: all text would fall back to the raw Keys with no warning. Throw so Generate reports it;
            // the line number comes from the inner XmlException (GeneratorOutput.Locate).
            throw new InvalidDataException(fileName + ": " + ex.Message, ex);
        }

        var enabledCodes = new HashSet<string>(
            doc.Languages.Where(l => l.Enabled && !string.IsNullOrEmpty(l.Code)).Select(l => l.Code),
            StringComparer.OrdinalIgnoreCase);

        var members = new StringBuilder();
        var registrations = new StringBuilder();
        var keyByMember = new Dictionary<string, string>(StringComparer.Ordinal); // property name → the Key that took it

        foreach (ClangEntry entry in doc.Entries)
        {
            if (string.IsNullOrEmpty(entry.Key))
                continue;

            string identifier = CSharpLiteral.SanitizeIdentifier(entry.Key);
            if (identifier == className)
                identifier += "_"; // A property with the same name as its enclosing class fails to compile (CS0542).

            // Keys that clash after cleaning (e.g. "shop.title" and "shop_title"): the later one gets a number, is still registered, and a warning is reported.
            string member = identifier;
            if (keyByMember.TryGetValue(identifier, out string firstKey))
            {
                int n = 2;
                while (keyByMember.ContainsKey(identifier + "_" + n))
                    n++;
                member = identifier + "_" + n;
                report(string.Format(Strings.Lang_KeysAndBothMapToThe, fileName, firstKey, entry.Key, identifier, member), false, 0);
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
                    continue; // Disabled language columns take no part in generation/registration; the data stays in the .clang file.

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
