using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CradleToolkit.Mod;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.ProjectSystem;

/// <summary>
/// Post-processing of .cmap in the project: on creation, replaces the key with "mod Id prefix_file name" (the template key is the file name),
/// so maps with the same name created by two mods (both NewMap by default) don't clash keys in the game.
/// </summary>
internal static class CmapFileCoordinator
{
    static readonly Regex NamePattern = new(@"^[A-Za-z0-9_\-.]+$");

    /// <summary>
    /// Just added from the template: when the root element's key equals the file name (what $safeitemname$ fills in the template),
    /// replaces it with "mod Id prefix_file name". The prefix is the Id in Main.cminfo at the project root; does nothing when it can't be read.
    /// Keys that differ from the file name (changed by the author, copied from elsewhere) are left alone.
    /// Called before VS opens the new file, normally writing to disk directly; if it is already open, <see cref="ProjectFileText"/> edits the editor buffer.
    /// </summary>
    internal static void OnItemAdded(ProjectItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? path = TryGetPath(item);
        if (path == null || !string.Equals(Path.GetExtension(path), ".cmap", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (!NamePattern.IsMatch(name))
            {
                return;
            }

            string? id = ModIdReader.ReadFor(item);
            if (id == null)
            {
                return;
            }

            string text = ProjectFileText.Read(path);
            XElement? root = XDocument.Parse(text).Root;
            if (root == null || root.Name.LocalName != "cmap" || (string?)root.Attribute("key") != name)
            {
                return;
            }

            string newKey = ModIdReader.ToPrefix(id) + "_" + name;

            // Changes only the key attribute on the root cmap element; all other text (XML declaration, indentation, line breaks) stays as is.
            var pattern = new Regex(@"(<cmap\b[^>]*?\skey\s*=\s*"")" + Regex.Escape(name) + "(\")");
            string updated = pattern.Replace(text, m => m.Groups[1].Value + newKey + m.Groups[2].Value, 1);
            if (updated == text)
            {
                return;
            }

            ProjectFileText.Write(path, updated, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            // The new file is already in the project; this is only post-processing, and errors must not affect it.
            ToolkitOutput.Warning(Strings.Map_CouldNotAddTheModId + path + Strings.Map_Symbol8 + ex.Message);
        }
    }

    private static string? TryGetPath(ProjectItem item)
    {
        try
        {
            // DTE's FileNames index starts at 1.
            return item.FileNames[1];
        }
        catch
        {
            return null;
        }
    }
}
