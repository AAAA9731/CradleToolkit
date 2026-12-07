using System;
using System.Collections.Generic;
using System.IO;
using CradleToolkit.AI.Generation;
using CradleToolkit.Cui;
using CradleToolkit.Cui.CuiVisualEditor;
using CradleToolkit.Lang;
using CradleToolkit.Magic;
using CradleToolkit.Map.Editor;
using CradleToolkit.Localization;

namespace CradleToolkit;

/// <summary>
/// Reports an error before generation when two source files in the same folder generate a type with the same name, so the author renames one.
/// Type clash: Fire.cmagic and Fire.ceffect both generate Fire and compilation fails. Without this check the author only sees compile errors that do not match the file names.
/// Output file names are "full source file name + .g.cs"; file names in one folder are unique, so outputs never overwrite each other and output names are not checked.
/// The extensions and output rules here must match CradleToolkitPackage.GeneratorBindings; change both together.
/// </summary>
internal static class GeneratedNameClash
{
    // Our formats. Output is always "full source file name + .g.cs" (Foo.cui writes Foo.cui.g.cs), so this is only used to recognize our formats.
    private static readonly string[] Extensions = { ".cui", ".clang", ".ceffect", ".cmap", ".cnpc", ".cai", ".cres", ".cmagic", ".citem", ".cplugin", ".cskill", ".cmapc", ".cct" };

    /// <summary>File name (without folder) written by the single-file generator; null when not one of our formats.</summary>
    internal static string? OutputNameOf(string sourcePath)
        => CanonicalExtension(sourcePath) is null ? null : Path.GetFileName(sourcePath) + ".g.cs";

    /// <summary>
    /// Name of the top-level type in the generated code; null when not one of our formats, or when the type is in a sub-namespace (.cmapc).
    /// Calls each generator's own naming function instead of copying the rules here, so a generator change cannot be missed here.
    /// </summary>
    internal static string? TypeNameOf(string sourcePath)
    {
        string baseName = Path.GetFileNameWithoutExtension(sourcePath);
        switch (CanonicalExtension(sourcePath))
        {
            case ".cui":
                return CradleCuiGenerator.ComputeClassName(sourcePath);
            case ".clang":
            case ".cres":
                return CradleLangGenerator.ComputeClassName(sourcePath);
            case ".ceffect":
                return CSharpLiteral.SanitizeIdentifier(baseName);
            case ".cmap":
                return MapCodeBehind.ClassNameOf(sourcePath);
            case ".cct":
                // The class goes in the sub-namespace X.CctGenerated (like .cmapc), so other files with the same name do not clash; returns null.
                return null;
            case ".cmagic":
                return MagicFileGroup.ClassNameOf(sourcePath);
            case ".citem":
            case ".cplugin":
            case ".cskill":
                return baseName;
            case ".cai":
                return CradleCaiGenerator.ComputeClassName(sourcePath);
            case ".cnpc":
                // This generator writes only one registrar class, named X_CnpcRegistrar.
                return CSharpLiteral.SanitizeIdentifier(baseName) + "_CnpcRegistrar";
            default:
                return null;
        }
    }

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> when another source file in the same folder has the same type name.
    /// The generator turns it into a line in the Error List and writes the failure output (<see cref="GeneratorOutput.Failed"/>), so the build fails instead of keeping the old generated file.
    /// Not checked when the folder is missing or unreadable: genharness calls generators directly with nonexistent paths like C:\x\Forest.cmap.
    /// </summary>
    internal static void ThrowIfClashing(string sourcePath)
    {
        if (OutputNameOf(sourcePath) is null)
            return;

        string fullPath;
        var siblings = new List<string>();
        try
        {
            fullPath = Path.GetFullPath(sourcePath);
            // Read everything into a list first: enumeration is lazy, and read errors must be caught in this try, not leak into the loop.
            siblings.AddRange(Directory.EnumerateFiles(Path.GetDirectoryName(fullPath) ?? "", "*"));
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException || ex is IOException
            || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            return;
        }

        string self = Path.GetFileName(fullPath);
        string? ownType = TypeNameOf(fullPath);
        foreach (string sibling in siblings)
        {
            if (string.Equals(sibling, fullPath, StringComparison.OrdinalIgnoreCase))
                continue;

            // "*" lists every file; filter by exact extension here: .cuix, .cs and the like generate nothing and are skipped.
            if (OutputNameOf(sibling) is null)
                continue;

            string siblingName = Path.GetFileName(sibling);

            // Type names are case-sensitive (as in C#), so Ordinal is used here.
            string? siblingType = TypeNameOf(sibling);
            if (ownType is not null && siblingType is not null && string.Equals(ownType, siblingType, StringComparison.Ordinal))
                throw new InvalidOperationException(string.Format(Strings.Shared_AndAreInTheSameFolder, self, siblingName, ownType));
        }
    }

    /// <summary>The source file's extension (normalized to the spelling in the table above); null when not one of our formats. Case-insensitive.</summary>
    private static string? CanonicalExtension(string sourcePath)
    {
        string extension = Path.GetExtension(sourcePath);
        return Array.Find(Extensions, known => string.Equals(known, extension, StringComparison.OrdinalIgnoreCase));
    }
}
