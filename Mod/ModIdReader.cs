using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using EnvDTE;

namespace CradleToolkit.Mod;

/// <summary>
/// 读项目根目录 <c>Main.cminfo</c> 里的模组 Id，给新建的内容加前缀用（.cmap 的 key、.ceffect 的分节名）。
/// 前缀统一取模组 Id，不取项目名，也不取根命名空间；新建时写进文件，不在运行时拼。
/// </summary>
internal static class ModIdReader
{
    /// <summary>
    /// 读 <paramref name="projectDirectory"/> 下 Main.cminfo 的 Id。文件不在、读不了、Id 为空或不合法时返回 null。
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

    /// <summary>读刚新建的项所在项目的模组 Id（项目根目录的 Main.cminfo）。项目不是文件系统上的项目或读不到时返回 null。</summary>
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

    /// <summary>模组 Id 变成前缀：字母和数字保留，其余字符（点、横线等）换成 '_'，例如 <c>my.mod</c> 变成 <c>my_mod</c>。结果只含 [A-Za-z0-9_]。</summary>
    public static string ToPrefix(string id) => Regex.Replace(id.Trim(), "[^A-Za-z0-9]", "_");
}
