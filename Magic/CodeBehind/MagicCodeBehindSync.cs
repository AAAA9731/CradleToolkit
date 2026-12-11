using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
#if !CRADLE_VSCODE
using Microsoft.VisualStudio.Shell;
#endif
using CradleLoader.Magic.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.Magic.CodeBehind;

/// <summary>
/// Creates and stubs <c>.cmagic.cs</c> (the hand-written half of the partial class).
///
/// No signature validation here. If the author's <c>RunAsync</c> signature is wrong, the generated half cannot reference it,
/// and the C# compiler reports the error on the offending line, more precisely than custom error codes and with go-to support.
/// The only job here is "create the file if missing, add an empty stub if the method is missing"; the compiler handles the rest.
///
/// Uses the Roslyn syntax tree instead of regex to find the insertion point: nested classes, local functions with the same name,
/// and fake signatures in comments would make a regex insert in the wrong place and corrupt the author's file.
///
/// Two rules: an existing file is never overwritten as a whole; stubs are inserted only before the start of the line holding the
/// target class's closing brace, without calling <c>NormalizeWhitespace</c>, reordering usings, formatting user code, or changing existing characters.
/// </summary>
internal static class MagicCodeBehindSync
{
    /// <summary>
    /// Ensures <c>.cmagic.cs</c> exists; creates it once from the skeleton if missing.
    /// New files are UTF-8 without BOM, CRLF.
    /// </summary>
    internal static void EnsureFile(string codeBehindPath, string namespaceName, string className)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        if (!ProjectFileText.Exists(codeBehindPath))
        {
            ProjectFileText.Write(
                codeBehindPath,
                MagicCodeBehindContract.BuildSkeleton(namespaceName, className),
                new UTF8Encoding(false));
            ToolkitOutput.Info(Strings.Magic_Created + Path.GetFileName(codeBehindPath) + Strings.Magic_Symbol);
        }
    }

    /// <summary>
    /// Adds an empty stub when the target partial class has no <c>RunAsync</c>.
    ///
    /// Does nothing when the target class is not found or a method with that name already exists (whatever its signature): the former means
    /// the author changed the namespace or class name, which the compiler reports; the latter means the author is writing their own implementation.
    /// </summary>
    internal static void EnsureRunMethod(string codeBehindPath, string namespaceName, string className)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        string source;
        try
        {
            source = ProjectFileText.Read(codeBehindPath);
        }
        catch (Exception)
        {
            // Leave the file alone if it cannot be read. If the file is really broken, the compiler reports it at build time.
            return;
        }

        SyntaxNode root = CSharpSyntaxTree.ParseText(source).GetRoot();

        List<ClassDeclarationSyntax> candidates = root
            .DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Where(declaration =>
                string.Equals(declaration.Identifier.ValueText, className, StringComparison.Ordinal)
                && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
                && MatchesNamespace(declaration, namespaceName))
            .ToList();

        if (candidates.Count != 1)
        {
            return;
        }

        ClassDeclarationSyntax target = candidates[0];
        bool alreadyThere = target.Members
            .OfType<MethodDeclarationSyntax>()
            .Any(method => string.Equals(
                method.Identifier.ValueText,
                MagicCodeBehindContract.RunMethodName,
                StringComparison.Ordinal));

        if (!alreadyThere)
        {
            AppendRunMethod(codeBehindPath, source, target);
        }
    }

    private static bool MatchesNamespace(SyntaxNode node, string namespaceName)
    {
        for (SyntaxNode? current = node.Parent; current != null; current = current.Parent)
        {
            switch (current)
            {
                case NamespaceDeclarationSyntax block:
                    return string.Equals(block.Name.ToString(), namespaceName, StringComparison.Ordinal);
                case FileScopedNamespaceDeclarationSyntax scoped:
                    return string.Equals(scoped.Name.ToString(), namespaceName, StringComparison.Ordinal);
            }
        }

        // Global namespace: matches only when the generated side also uses the global namespace.
        return string.IsNullOrEmpty(namespaceName);
    }

    /// <summary>
    /// Inserts method text before the target class's closing brace. Located by syntax tree span, without touching surrounding characters;
    /// writes back with the original file's line endings and BOM.
    /// </summary>
    private static void AppendRunMethod(string codeBehindPath, string source, ClassDeclarationSyntax target)
    {
        // Insert before the start of the line holding the closing brace: this leaves that line's indentation untouched
        // and leaves no trailing whitespace on the previous line.
        int braceColumn = target.CloseBraceToken.GetLocation().GetLineSpan().StartLinePosition.Character;
        int lineStart = Math.Max(0, target.CloseBraceToken.SpanStart - braceColumn);
        string newLine = source.Contains("\r\n") ? "\r\n" : "\n";

        string method = MagicCodeBehindContract.BuildRunMethod(new string(' ', braceColumn + 4));
        if (newLine != "\r\n")
        {
            method = method.Replace("\r\n", newLine);
        }

        // Separate with a blank line when the class already has members; not for an empty class, to avoid a lone blank line.
        if (target.Members.Count > 0)
        {
            method = newLine + method;
        }

        string updated = source.Substring(0, lineStart) + method + source.Substring(lineStart);

        // Keep the BOM if the original has one, don't add one otherwise: the file is under source control and encoding churn makes noise diffs. This is ProjectFileText.Write's default behavior.
        ProjectFileText.Write(codeBehindPath, updated);
        ToolkitOutput.Info(Strings.Magic_Added + MagicCodeBehindContract.RunMethodName + Strings.Magic_To + Path.GetFileName(codeBehindPath) + Strings.Magic_Symbol);
    }
}
