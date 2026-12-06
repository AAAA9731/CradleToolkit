using EnvDTE;
using Microsoft.VisualStudio.Shell;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>建 .cui.cs、补方法桩。保存 .cui 时（CradleToolkitPackage）和编辑器回调页的"创建"按钮都用这里。</summary>
internal static class CuiCodeBehindSync
{
    /// <summary>
    /// 放在 .cui 旁边的新 C# 文件该用的命名空间，和 VS 交给单文件生成器的一致：项设了 Custom Tool Namespace 就用它，
    /// 否则是项目的默认命名空间加上所在的子文件夹（文件夹名里不能当标识符的字符换成下划线）。拿不到项目信息时为空串。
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
            // 没有这个属性的项目类型。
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
    /// 保证 .cui.cs 存在（没有就写骨架），返回完整路径。<paramref name="cuiProjectItem"/> 不为 null 时还把它加进项目、挂到 .cui 下面；
    /// 为 null 时只写磁盘。
    /// </summary>
    public static string EnsureCodeBehindFile(string cuiPath, string defaultNamespace, ProjectItem cuiProjectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string codeBehindPath = cuiPath + ".cs";

        // 没有就写骨架；已经有了不覆盖。
        if (!ProjectFileText.Exists(codeBehindPath))
        {
            string skeleton = CradleCuiGenerator.GenerateCodeBehindSkeleton(cuiPath, defaultNamespace);
            ProjectFileText.Write(codeBehindPath, skeleton, Encoding.UTF8);
            ToolkitOutput.Info($"Created {Path.GetFileName(codeBehindPath)}.");
        }

        // 还没挂在 .cui 下面就挂上（AddFromFile 对已经在项目里的文件会重复加，先用 HasChildNamed 挡掉）。
        if (cuiProjectItem != null && !HasChildNamed(cuiProjectItem, Path.GetFileName(codeBehindPath)))
            NestCodeBehind(cuiProjectItem.ProjectItems.AddFromFile(codeBehindPath), cuiPath);

        return codeBehindPath;
    }

    /// <summary>
    /// 保证 .cui.cs 里有 <paramref name="handler"/> 这个方法：没有就按签名在 <paramref name="className"/> 类的末尾补一个桩，有就不动。
    /// 返回方法声明所在的行号（从 1 数）。
    /// </summary>
    /// <exception cref="InvalidOperationException">文件里没有 class <paramref name="className"/>。</exception>
    public static int EnsureHandlerStub(string codeBehindPath, string className, CradleCuiGenerator.HandlerRequirement handler)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string text = ProjectFileText.Read(codeBehindPath);
        int line = FindClassMethodLine(text, className, handler.MethodName);
        if (line > 0)
            return line;

        if (CuiViewModelSync.ClassBodyOf(text, className, out int lastBrace) == null)
            throw new InvalidOperationException($"{Path.GetFileName(codeBehindPath)} has no \"partial class {className}\" to add {handler.MethodName} to.");

        // 按文件原来的换行写，免得 CRLF 文件里混进 LF。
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
        ToolkitOutput.Info($"Added {handler.MethodName} to {Path.GetFileName(codeBehindPath)}.");

        return FindClassMethodLine(updated, className, handler.MethodName);
    }

    /// <summary>
    /// .cui 里填了的回调方法，.cui.cs 里没有的按签名补在类的末尾；已有的不动，几个控件用同一个方法名时只补一份。
    /// </summary>
    public static void EnsureAllHandlerStubs(string cuiPath, string codeBehindPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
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

    /// <summary>方法声明（"类型 名字("，行首可以有修饰符）所在的行号；调用（"x.名字("、"return 名字("）不算。没有时为 -1。</summary>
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
    /// <paramref name="className"/> 类体里方法声明的行号（从 1 数），没有时为 -1。只看这个类，同文件里别的类的同名方法不算。
    /// <see cref="FindMethodLine"/> 数的是类体内的行，要加上类体开头之前的行数才是文件里的行号。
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
            ToolkitOutput.Warning($"couldn't nest {codeBehindItem.Name} under {Path.GetFileName(cuiPath)}: {ex.Message}. Set its DependentUpon by hand.");
        }
    }
}
