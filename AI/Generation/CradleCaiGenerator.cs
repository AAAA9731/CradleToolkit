using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
#if !CRADLE_VSCODE
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
#endif
using CradleLoader.AI.Authoring;
using CradleToolkit.AI.BehaviorEditor;
using CradleToolkit.Cui;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CradleToolkit.Localization;

namespace CradleToolkit.AI.Generation;

/// <summary>
/// Single-file generator .cai → C#. Does two things:
/// <list type="number">
/// <item>Validation, with CradleLoader's <see cref="CaiJson"/> and <see cref="CaiValidator"/>, the same rules the editor uses before saving;
/// errors and warnings go to the Error List with line numbers. Behaviors referenced by SubTree and other .cai files with the same id are also checked in the project (the behavior table is the same one the editor's combo box uses, see <see cref="CaiProjectBehaviors"/>).</item>
/// <item>Generates <c>internal static class XAI { public const string Id = "…"; }</c>, so author code writes <c>XAI.Id</c> instead of typing the behavior id.</item>
/// </list>
/// The .cai itself still goes into the assembly as an EmbeddedResource and is loaded by CradleLoader at startup; the generator does not change it.
/// This runs only when this .cai is saved: after another .cai is renamed, files referencing it are rechecked only when saved again.
/// </summary>
[ComVisible(true)]
[Guid("C6056C60-D44A-43F8-9B9B-07B26574322C")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleCaiGenerator
#if !CRADLE_VSCODE
    : IVsSingleFileGenerator
#endif
{
    public const string GeneratorName = "CradleCaiGenerator";

#if !CRADLE_VSCODE
    public int DefaultExtension(out string extension)
    {
        // Includes the source extension (VS strips .cai and appends this value): Foo.cai outputs Foo.cai.g.cs.
        extension = ".cai.g.cs";
        return VSConstants.S_OK;
    }

    public int Generate(string inputPath, string inputContents, string defaultNamespace,
        IntPtr[] outputContents, out uint outputSize, IVsGeneratorProgress progress)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        outputSize = 0;
        try
        {
            var reports = new List<(string Message, bool IsError, int Line)>();
            string generated = Build(inputPath, inputContents, defaultNamespace,
                (message, isError, line) => reports.Add((message, isError, line)));
            return GeneratorOutput.Finish(progress, inputPath, inputContents, generated, reports, outputContents, out outputSize);
        }
        catch (Exception ex)
        {
            return GeneratorOutput.Fail(progress, inputPath, inputContents, ex, outputContents, out outputSize);
        }
    }
#endif

    /// <summary>
    /// Validates and generates code. Diagnostics are reported through <paramref name="report"/> (message, is error, 1-based line, 0 for none).
    /// With errors the returned code is unused: <see cref="GeneratorOutput.Finish"/> replaces it with the failure output.
    /// </summary>
    internal static string Build(string inputPath, string inputContents, string defaultNamespace,
        Action<string, bool, int> report)
    {
        // Class name clashes depend only on file names, not content: report them before parsing.
        GeneratedNameClash.ThrowIfClashing(inputPath);

        // Strip the BOM before parsing (CaiJson reads BOM-less text); stripping the BOM does not change line numbers.
        string json = inputContents.Length > 0 && inputContents[0] == '﻿' ? inputContents.Substring(1) : inputContents;

        CaiDocument document;
        try
        {
            document = CaiJson.Parse(json);
        }
        catch (JsonException ex)
        {
            report(ex.Message, true, JsonLineOf(ex));
            return string.Empty;
        }

        // Diagnostics carry only tree and node ids, not positions: read the text again and record which line each id is on.
        var treeLines = new Dictionary<string, int>(StringComparer.Ordinal);
        var nodeLines = new Dictionary<string, int>(StringComparer.Ordinal);
        if (LoadWithLines(json)["trees"] is JArray trees)
        {
            foreach (JToken tree in trees)
            {
                AddIdLine(tree, treeLines);
                if (tree["nodes"] is JArray nodes)
                    foreach (JToken node in nodes)
                        AddIdLine(node, nodeLines);
            }
        }

        CaiProjectBehaviors project = ProjectBehaviorsOf(inputPath);
        foreach (CaiDiagnostic diagnostic in CaiValidator.Validate(document, CaiNodeCatalog.CreateBuiltIn(), project.Resolve))
            report(diagnostic.ToString(), diagnostic.Severity == CaiDiagnosticSeverity.Error, LineOf(diagnostic, treeLines, nodeLines));

        // Other .cai files with the same id: SubTree references could not tell which one is meant. The editor shows the same warning.
        foreach (string file in project.FilesWithId(document.Id))
            report(string.Format(Strings.AI_CED001BehaviorIdIsAlsoUsed, document.Id, file), false, 0);

        string ns = string.IsNullOrWhiteSpace(defaultNamespace) ? "Cradle.Generated" : defaultNamespace;
        return "// <auto-generated />\r\n" +
               "namespace " + ns + "\r\n{\r\n" +
               "    /// <summary>The behavior id (the \"id\" field) of " + SecurityElement.Escape(Path.GetFileName(inputPath)) + ".</summary>\r\n" +
               "    internal static class " + ComputeClassName(inputPath) + "\r\n    {\r\n" +
               "        public const string Id = \"" + CSharpLiteral.Escape(document.Id) + "\";\r\n" +
               "    }\r\n}\r\n";
    }

    /// <summary>
    /// Name of the generated class: the file name cleaned into an identifier with an AI suffix (Guard.cai generates GuardAI). With the suffix it cannot be a keyword, so SanitizeIdentifierPart is used.
    /// <see cref="GeneratedNameClash"/> uses it to check for clashes.
    /// </summary>
    internal static string ComputeClassName(string inputFilePath)
        => CSharpLiteral.SanitizeIdentifierPart(Path.GetFileNameWithoutExtension(inputFilePath)) + "AI";

    /// <summary>
    /// Returns a message when behavior <paramref name="behaviorId"/> is found neither in the project nor among built-in behaviors; null when found.
    /// For DefaultBehavior in .cnpc (<paramref name="sourcePath"/> is the .cnpc path): only a reminder, since the behavior may come from another mod.
    /// </summary>
    internal static string? MissingBehaviorMessage(string sourcePath, string behaviorId)
        => ProjectBehaviorsOf(sourcePath).Resolve(behaviorId) == null
            ? string.Format(Strings.AI_BehaviorIsNotInThisProject, behaviorId)
            : null;

    // Same behavior table the editor uses (the project's .cai files plus built-in behaviors); the project is rescanned on every generation.
    private static CaiProjectBehaviors ProjectBehaviorsOf(string sourcePath)
    {
        var project = new CaiProjectBehaviors();
        project.Locate(sourcePath);
        project.Refresh();
        return project;
    }

    // Read JSON with line info (LineInfoHandling.Load) so each JToken knows its line.
    private static JObject LoadWithLines(string json)
    {
        using (var reader = new JsonTextReader(new StringReader(json)))
            return JObject.Load(reader, new JsonLoadSettings { LineInfoHandling = LineInfoHandling.Load });
    }

    // Line of the owner's "id", recorded in lines; when an id appears more than once, the last one (the duplicate) is recorded.
    private static void AddIdLine(JToken owner, Dictionary<string, int> lines)
    {
        if (owner["id"] is JValue { Type: JTokenType.String } id && id.Value<string>() is string key)
        {
            IJsonLineInfo info = id;
            if (info.HasLineInfo())
                lines[key] = info.LineNumber;
        }
    }

    private static int LineOf(CaiDiagnostic diagnostic, Dictionary<string, int> treeLines, Dictionary<string, int> nodeLines)
    {
        if (diagnostic.NodeId != null && nodeLines.TryGetValue(diagnostic.NodeId, out int nodeLine)) return nodeLine;
        if (diagnostic.TreeId != null && treeLines.TryGetValue(diagnostic.TreeId, out int treeLine)) return treeLine;
        return 0;
    }

    private static int JsonLineOf(JsonException ex) => ex switch
    {
        JsonReaderException reader => reader.LineNumber,
        JsonSerializationException serialization => serialization.LineNumber,
        _ => 0,
    };
}
