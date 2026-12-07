using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Connections;

/// <summary>
/// The project folder and the map and connection graph files in it. The project folder is the nearest ancestor containing *.csproj; scanning skips bin, obj, folders starting with a dot, and subfolders with a *.csproj (those are other projects).
/// Shared by the generator and the connection graph editor so both agree on what "the same project" is.
/// </summary>
internal static class CmapcProject
{
    /// <summary>The project folder of the file; null when no ancestor has a *.csproj.</summary>
    public static string? FindDirectory(string filePath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (!string.IsNullOrEmpty(dir))
        {
            if (!IsSkipped(Path.GetFileName(dir)) && HasProjectFile(dir))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    /// <summary>Files (recursive) with extension <paramref name="extension"/> in the folder, not entering bin, obj, folders starting with a dot, or subfolders with a *.csproj.</summary>
    public static IEnumerable<string> Files(string root, string extension)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            string[] entries;
            string[] subdirectories;
            try
            {
                entries = Directory.GetFiles(dir);
                subdirectories = Directory.GetDirectories(dir);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string file in entries)
            {
                if (string.Equals(Path.GetExtension(file), extension, StringComparison.OrdinalIgnoreCase))
                    yield return file;
            }

            foreach (string sub in subdirectories)
            {
                // A subfolder with its own *.csproj is another project; its files belong to it, not this project. The root folder is not checked here.
                if (!IsSkipped(Path.GetFileName(sub)) && !HasProjectFile(sub))
                    pending.Push(sub);
            }
        }
    }

    /// <summary>Other .cmapc files in the project (excluding <paramref name="self"/>), sorted by file name.</summary>
    public static List<string> OtherConnectionFiles(string projectDirectory, string self)
        => Files(projectDirectory, CmapcDocument.Extension)
            .Where(f => !SamePath(f, self))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool SamePath(string a, string b)
        => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsSkipped(string name)
        => name.Length == 0 || name.StartsWith(".", StringComparison.Ordinal)
           || string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase)
           || string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase);

    private static bool HasProjectFile(string dir)
    {
        try
        {
            return Directory.GetFiles(dir, "*.csproj").Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
