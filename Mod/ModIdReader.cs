using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using EnvDTE;

namespace CradleToolkit.Mod;

/// <summary>
/// Reads the mod Id from <c>Main.cminfo</c> at the project root, used to prefix new content (.cmap keys, .ceffect section names).
/// The prefix is always the mod Id, not the project name or root namespace; it is written into the file on creation, not built at runtime.
/// </summary>
internal static class ModIdReader
{
    /// <summary>
    /// Reads the Id from Main.cminfo under <paramref name="projectDirectory"/>. Returns null when the file is missing or unreadable, or the Id is empty or invalid.
    /// </summary>
    public static string? Read(string? projectDirectory)
    {
        if (string.IsNullOrEmpty(projectDirectory))
        {
            return null;
        }

        try
        {
            string id = ModAbout.Load(ModProject.InfoPathIn(projectDirectory))?.Id.Trim() ?? "";
            return id.Length > 0 && ModRules.CheckId(id) == null ? id : null;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException || ex is XmlException || ex is ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Reads the mod Id of the project holding a newly created item (Main.cminfo at the project root). Returns null when the project is not on the file system or cannot be read.</summary>
    public static string? ReadFor(ProjectItem item)
    {
        string? projectFile;
        try
        {
            projectFile = item.ContainingProject?.FullName;
        }
        catch
        {
            return null;
        }

        return string.IsNullOrEmpty(projectFile) ? null : Read(Path.GetDirectoryName(projectFile));
    }

    /// <summary>Turns a mod Id into a prefix: letters and digits are kept, other characters (dots, hyphens, etc.) become '_', e.g. <c>my.mod</c> becomes <c>my_mod</c>. The result contains only [A-Za-z0-9_].</summary>
    public static string ToPrefix(string id) => Regex.Replace(id.Trim(), "[^A-Za-z0-9]", "_");
}
