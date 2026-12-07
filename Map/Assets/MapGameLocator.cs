using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using CradleToolkit.Mod;

namespace CradleToolkit.Map.Assets;

/// <summary>
/// Finds the game folder for a .cmap document, in the same order as the Main.cminfo page (see ModProject.ResolveGameDir):
/// the document's project .csproj.user (AicGameDir) → aic_path.txt searched upward from the project folder → local default.
/// </summary>
internal static class MapGameLocator
{
    /// <summary>Returns null when nothing is configured. The returned folder may not be a game folder; the caller verifies it with GameFolder.Inspect.</summary>
    public static string? FindGameDirectory(string documentPath)
    {
        string documentDirectory = Path.GetDirectoryName(Path.GetFullPath(documentPath))!;
        string searchFrom = documentDirectory;

        string? projectFile = FindProjectFile(documentDirectory);
        if (projectFile != null)
        {
            searchFrom = Path.GetDirectoryName(projectFile)!;
            string? configured = ReadUserGameDirectory(projectFile + ".user");
            if (configured != null)
            {
                string dir = GameFolder.Normalize(configured);
                return dir.Length == 0 ? null : dir;
            }
        }

        return GameFolder.FromPathFileAbove(searchFrom, out _) ?? GameFolder.ReadMachineDefault();
    }

    /// <summary>Searches upward from directory for the first *proj project file (.csproj and so on).</summary>
    static string? FindProjectFile(string directory)
    {
        try
        {
            for (DirectoryInfo? dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
            {
                FileInfo? project = dir.EnumerateFiles("*proj").FirstOrDefault();
                if (project != null)
                {
                    return project.FullName;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return null;
    }

    /// <summary>
    /// Reads AicGameDir from .csproj.user: takes the last element with that name, trims whitespace, and returns null when empty or missing.
    /// Same rules as ModProject.GetUserProperty, which is an instance method depending on the project object and cannot be called here.
    /// </summary>
    static string? ReadUserGameDirectory(string userFile)
    {
        try
        {
            if (!File.Exists(userFile))
            {
                return null;
            }

            XElement? element = XDocument.Load(userFile).Root?
                .Elements().Where(e => e.Name.LocalName == "PropertyGroup")
                .SelectMany(group => group.Elements())
                .LastOrDefault(e => e.Name.LocalName == ModProject.GameDirProperty);
            string? value = element?.Value.Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }
}
