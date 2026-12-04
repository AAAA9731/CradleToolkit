using EnvDTE;
using Microsoft.VisualStudio.Shell;
using System;
using System.IO;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// 找 <c>.cui</c> 所在的项目。<see cref="ClangKeyCatalog"/>、<see cref="CradleResourceCatalog"/>、<see cref="CradleCustomControlCatalog"/>
    /// 都按这里给的根目录扫描和缓存。
    /// </summary>
    internal static class CuiProjectLocator
    {
        /// <summary>
        /// 项目文件所在目录（DTE 的 <c>Solution.FindProjectItem</c> → <c>ContainingProject</c>）。拿不到（不在解决方案里、不在界面线程、
        /// 没有 DTE）时用 <c>.cui</c> 所在的目录；都没有时返回 null。
        /// </summary>
        public static string ResolveProjectDir(string cuiFilePath)
        {
            if (string.IsNullOrEmpty(cuiFilePath))
            {
                return null;
            }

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
                // 找不到项目时用 .cui 所在的目录。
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
        }

        /// <summary>路径在 bin 或 obj 里（生成出来的文件）。</summary>
        public static bool IsBuildOutput(string path)
        {
            string p = path.Replace('/', '\\');
            return p.IndexOf("\\bin\\", StringComparison.OrdinalIgnoreCase) >= 0
                || p.IndexOf("\\obj\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
