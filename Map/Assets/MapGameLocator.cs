using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using CradleToolkit.Mod;

namespace CradleToolkit.Map.Assets;

/// <summary>
/// 为 .cmap 文档找游戏目录，顺序同 Main.cminfo 编辑页（见 ModProject.ResolveGameDir）：
/// 文档所在项目的 .csproj.user（AicGameDir）→ 从项目目录往上找 aic_path.txt → 本机默认。
/// </summary>
internal static class MapGameLocator
{
    /// <summary>找不到任何配置时返回 null。返回的目录不一定是游戏目录，由调用方用 GameFolder.Inspect 核实。</summary>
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

    /// <summary>从 directory 往上找第一个 *proj 项目文件（.csproj 等）。</summary>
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
    /// 读 .csproj.user 里的 AicGameDir：取最后一个同名元素，去首尾空白，空或没有返回 null。
    /// 与 ModProject.GetUserProperty 规则相同；那个方法是实例方法、依赖项目对象，这里不能直接调用。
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
