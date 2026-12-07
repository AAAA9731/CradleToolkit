using System;
using System.IO;
using CradleLoader.Magic.Authoring;

namespace CradleToolkit.Magic;

/// <summary>
/// Naming rules for a group of magic files. The generator, file coordinator and editor all get paths here instead of building strings themselves.
///
/// A group is always three files with the same base name (<c>OrdinalIgnoreCase</c>), in the same folder:
/// <list type="bullet">
///   <item><c>ExampleMagic.cmagic</c>: static parameters, the root project item.</item>
///   <item><c>ExampleMagic.cmagic.g.cs</c>: generated, AutoGen and hidden.</item>
///   <item><c>ExampleMagic.cmagic.cs</c>: the author's hand-written RunAsync.</item>
/// </list>
/// No cross-folder association: the relation is "same folder, same base name", which leaves one less thing to fall out of sync than an explicit list.
/// </summary>
internal static class MagicFileGroup
{
    internal const string DefinitionExtension = ".cmagic";
    internal const string GeneratedExtension = ".cmagic.g.cs";
    internal const string CodeBehindExtension = ".cmagic.cs";

    internal static bool IsDefinition(string? path) =>
        path != null
        && path.EndsWith(DefinitionExtension, StringComparison.OrdinalIgnoreCase)
        && !path.EndsWith(CodeBehindExtension, StringComparison.OrdinalIgnoreCase);

    internal static bool IsCodeBehind(string? path) =>
        path != null && path.EndsWith(CodeBehindExtension, StringComparison.OrdinalIgnoreCase);

    internal static bool IsGenerated(string? path) =>
        path != null && path.EndsWith(GeneratedExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Class name = base name of the <c>.cmagic</c> file.</summary>
    internal static string ClassNameOf(string? definitionPath) =>
        Path.GetFileNameWithoutExtension(definitionPath ?? string.Empty);

    internal static string CodeBehindPathOf(string? definitionPath) => definitionPath + ".cs";

    internal static string GeneratedPathOf(string? definitionPath) => definitionPath + ".g.cs";

    /// <summary>
    /// Derives the root <c>.cmagic</c> path from any file in the group. Returns <c>null</c> when not recognized.
    /// </summary>
    internal static string? DefinitionPathOf(string? anyPath)
    {
        if (anyPath == null)
        {
            return null;
        }

        if (IsGenerated(anyPath))
        {
            return anyPath.Substring(0, anyPath.Length - GeneratedExtension.Length) + DefinitionExtension;
        }

        if (IsCodeBehind(anyPath))
        {
            return anyPath.Substring(0, anyPath.Length - CodeBehindExtension.Length) + DefinitionExtension;
        }

        return IsDefinition(anyPath) ? anyPath : null;
    }

    /// <summary>Whether the base name can be used directly as a C# class name.</summary>
    internal static bool HasUsableClassName(string? definitionPath) =>
        MagicIdentifier.IsValidName(ClassNameOf(definitionPath));
}
