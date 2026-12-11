#if !CRADLE_VSCODE
using EnvDTE;
using Microsoft.VisualStudio.Shell;
#endif
using System;
using System.IO;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// Finds the project a <c>.cui</c> belongs to. <see cref="ClangKeyCatalog"/>, <see cref="CradleResourceCatalog"/> and <see cref="CradleCustomControlCatalog"/>
    /// all scan and cache by the root folder given here.
    /// </summary>
    internal static class CuiProjectLocator
    {
        /// <summary>
        /// Folder of the project file (DTE's <c>Solution.FindProjectItem</c> → <c>ContainingProject</c>). When unavailable (not in a solution, not on the UI thread,
        /// no DTE), the folder of the <c>.cui</c> is used; returns null when neither is available.
        /// </summary>
        public static string ResolveProjectDir(string cuiFilePath)
        {
            if (string.IsNullOrEmpty(cuiFilePath))
            {
                return null;
            }

#if CRADLE_VSCODE
            return CradleToolkit.Map.Connections.CmapcProject.FindDirectory(cuiFilePath)
                ?? Path.GetDirectoryName(cuiFilePath);
#else
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();

                if (Package.GetGlobalService(typeof(DTE)) is DTE dte)
                {
                    ProjectItem item = dte.Solution?.FindProjectItem(cuiFilePath);
                    string projectPath = item?.ContainingProject?.FullName;
                    if (!string.IsNullOrEmpty(projectPath))
                    {
                        string dir = Path.GetDirectoryName(projectPath);
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        {
                            return dir;
                        }
                    }
                }
            }
            catch
            {
                // When no project is found, use the folder of the .cui.
            }

            try
            {
                string dir = Path.GetDirectoryName(cuiFilePath);
                return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : null;
            }
            catch
            {
                return null;
            }
#endif
        }

        /// <summary>
        /// Whether a path is project build output: its first segment relative to <paramref name="projectDir"/> is <c>bin</c> or <c>obj</c> (case-insensitive).
        /// Returns false when the project folder is empty, the path is outside the project folder, or the path cannot be resolved.
        /// </summary>
        public static bool IsBuildOutput(string projectDir, string path)
        {
            if (string.IsNullOrEmpty(projectDir) || string.IsNullOrEmpty(path))
            {
                return false;
            }

            try
            {
                string root = Path.GetFullPath(projectDir).TrimEnd('\\', '/') + "\\";
                string full = Path.GetFullPath(path);
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                string rel = full.Substring(root.Length);
                int end = rel.IndexOfAny(new[] { '\\', '/' });
                string first = end < 0 ? rel : rel.Substring(0, end);
                return string.Equals(first, "bin", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(first, "obj", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }
}
