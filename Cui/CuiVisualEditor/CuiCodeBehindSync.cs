#if !CRADLE_VSCODE
using EnvDTE;
using Microsoft.VisualStudio.Shell;
#endif
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>Creates .cui.cs and adds method stubs. Used both when saving a .cui (CradleToolkitPackage) and by the "Create" button on the editor's callback page.</summary>
internal static class CuiCodeBehindSync
{
#if !CRADLE_VSCODE
    /// <summary>
    /// Namespace for a new C# file next to the .cui, matching what VS gives the single-file generator: the item's Custom Tool Namespace if set,
    /// otherwise the project's default namespace plus the subfolder (characters in folder names that cannot be identifiers become underscores). An empty string when project info is unavailable.
    /// </summary>
    public static string NamespaceFor(ProjectItem cuiItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (cuiItem?.Properties?.Item("CustomToolNamespace")?.Value is string custom && custom.Trim().Length > 0)
                return custom.Trim();
        }
        catch (Exception)
        {
            // Project types without this property.
        }

        try
        {
            Project project = cuiItem?.ContainingProject;
            string root = project?.Properties.Item("DefaultNamespace")?.Value as string ?? "";
            string projectDir = Path.GetDirectoryName(project?.FullName ?? "");
            string itemDir = Path.GetDirectoryName(cuiItem.FileNames[1]);
            if (string.IsNullOrEmpty(projectDir) || string.IsNullOrEmpty(itemDir)
                || !itemDir.StartsWith(projectDir, StringComparison.OrdinalIgnoreCase))
                return root;

            var parts = new List<string>();
            if (root.Length != 0) parts.Add(root);
            foreach (string folder in itemDir.Substring(projectDir.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
                parts.Add(CSharpLiteral.SanitizeIdentifier(folder));
            return string.Join(".", parts);
        }
        catch (Exception)
        {
            return cuiItem?.ContainingProject?.Properties.Item("DefaultNamespace")?.Value as string ?? "";
        }
    }

    /// <summary>
    /// Ensures .cui.cs exists (writes the skeleton if not) and returns its full path. When <paramref name="cuiProjectItem"/> is not null, also adds it to the project and nests it under the .cui;
    /// when null, only writes to disk.
    /// </summary>
    public static string EnsureCodeBehindFile(string cuiPath, string defaultNamespace, ProjectItem cuiProjectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string codeBehindPath = cuiPath + ".cs";

        // Write the skeleton if missing; do not overwrite an existing file.
        if (!ProjectFileText.Exists(codeBehindPath))
        {
            string skeleton = CradleCuiGenerator.GenerateCodeBehindSkeleton(cuiPath, defaultNamespace);
            ProjectFileText.Write(codeBehindPath, skeleton, Encoding.UTF8);
            ToolkitOutput.Info(string.Format(Strings.Cui_Created, Path.GetFileName(codeBehindPath)));
        }

        // Nest under the .cui if not already (AddFromFile adds files already in the project again, so HasChildNamed guards first).
        if (cuiProjectItem != null && !HasChildNamed(cuiProjectItem, Path.GetFileName(codeBehindPath)))
            NestCodeBehind(cuiProjectItem.ProjectItems.AddFromFile(codeBehindPath), cuiPath);

        return codeBehindPath;
    }

#endif
    /// <summary>
    /// Ensures .cui.cs has the method <paramref name="handler"/>: if missing, adds a stub by signature at the end of class <paramref name="className"/>; otherwise leaves it.
    /// Returns the line number of the method declaration (counting from 1).
    /// </summary>
    /// <exception cref="InvalidOperationException">The file has no class <paramref name="className"/>.</exception>
    public static int EnsureHandlerStub(string codeBehindPath, string className, CradleCuiGenerator.HandlerRequirement handler)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        string text = ProjectFileText.Read(codeBehindPath);
        int line = FindClassMethodLine(text, className, handler.MethodName);
        if (line > 0)
            return line;

        if (CuiViewModelSync.ClassBodyOf(text, className, out int lastBrace) == null)
            throw new InvalidOperationException(string.Format(Strings.Cui_HasNoPartialClassToAdd, Path.GetFileName(codeBehindPath), className, handler.MethodName));

        // Write with the file's existing line endings so a CRLF file does not get LF mixed in.
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var stub = new StringBuilder();
        stub.Append("    // Auto-appended method stub; replace this with the real logic.\n");
        stub.Append("    public ").Append(handler.ReturnType).Append(' ').Append(handler.MethodName)
            .Append('(').Append(handler.Parameters).Append(")\n");
        stub.Append("    {\n");
        if (!string.IsNullOrEmpty(handler.DefaultBody))
            stub.Append("        ").Append(handler.DefaultBody).Append('\n');
        stub.Append("    }\n\n");

        string stubText = stub.ToString().Replace("\n", newline);
        string updated = text.Substring(0, lastBrace) + stubText + text.Substring(lastBrace);
        ProjectFileText.Write(codeBehindPath, updated, Encoding.UTF8);
        ToolkitOutput.Info(string.Format(Strings.Cui_AddedTo, handler.MethodName, Path.GetFileName(codeBehindPath)));

        return FindClassMethodLine(updated, className, handler.MethodName);
    }

    /// <summary>
    /// Callback methods filled in the .cui that are missing from .cui.cs are added by signature at the end of the class; existing ones are left alone, and when several controls share a method name only one is added.
    /// </summary>
    public static void EnsureAllHandlerStubs(string cuiPath, string codeBehindPath)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        if (!ProjectFileText.Exists(cuiPath) || !ProjectFileText.Exists(codeBehindPath))
            return;

        string cuiXml = ProjectFileText.Read(cuiPath);
        IReadOnlyList<CradleCuiGenerator.HandlerRequirement> required =
            CradleCuiGenerator.CollectRequiredHandlers(cuiXml);
        if (required.Count == 0)
            return;

        string className = CradleCuiGenerator.ComputeClassName(cuiPath);
        var seen = new HashSet<string>();
        foreach (CradleCuiGenerator.HandlerRequirement handler in required)
        {
            if (seen.Add(handler.MethodName))
                EnsureHandlerStub(codeBehindPath, className, handler);
        }
    }

    /// <summary>Line number of a method declaration ("type name(", optionally with modifiers at the start of the line); calls ("x.name(", "return name(") do not count. -1 when there is none.</summary>
    internal static int FindMethodLine(string text, string methodName)
    {
        foreach (Match match in Regex.Matches(text, $@"(?m)^[ \t]*(?:[\w]+[ \t]+)*?(?<type>[\w.<>\[\],?]+)[ \t]+{Regex.Escape(methodName)}[ \t]*\("))
        {
            if (match.Groups["type"].Value is "return" or "new" or "await" or "throw" or "else" or "yield" or "case" or "goto")
                continue;
            return text.Substring(0, match.Index).Count(c => c == '\n') + 1;
        }

        return -1;
    }

    /// <summary>
    /// Line number (counting from 1) of a method declaration in the body of class <paramref name="className"/>; -1 when there is none. Only this class is checked; same-named methods in other classes in the file do not count.
    /// <see cref="FindMethodLine"/> counts lines inside the class body; add the lines before the class body starts to get the line number in the file.
    /// </summary>
    internal static int FindClassMethodLine(string text, string className, string methodName)
    {
        string body = CuiViewModelSync.ClassBodyOf(text, className, out int closeBrace);
        if (body == null)
            return -1;

        int line = FindMethodLine(body, methodName);
        if (line < 0)
            return -1;

        int bodyStart = closeBrace - body.Length;
        return text.Substring(0, bodyStart).Count(c => c == '\n') + line;
    }

#if !CRADLE_VSCODE
    internal static bool HasChildNamed(ProjectItem parent, string fileName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            foreach (ProjectItem child in parent.ProjectItems)
            {
                if (string.Equals(child.Name, fileName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    internal static void NestCodeBehind(ProjectItem codeBehindItem, string cuiPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            codeBehindItem.Properties.Item("DependentUpon").Value = Path.GetFileName(cuiPath);
        }
        catch (Exception ex)
        {
            ToolkitOutput.Warning(string.Format(Strings.Cui_CouldnTNestUnderSetIts, codeBehindItem.Name, Path.GetFileName(cuiPath), ex.Message));
        }
    }
#endif
}
