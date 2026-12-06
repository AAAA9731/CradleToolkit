using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CradleToolkit.Mod;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Map.ProjectSystem;

/// <summary>
/// .cmap 在项目里的善后：新建时把 key 换成"模组 Id 前缀_文件名"（模板里 key 就是文件名），
/// 免得两个模组新建的同名地图（默认都叫 NewMap）在游戏里撞 key。
/// </summary>
internal static class CmapFileCoordinator
{
    static readonly Regex NamePattern = new(@"^[A-Za-z0-9_\-.]+$");

    /// <summary>
    /// 刚从模板加进项目：根元素的 key 正好等于文件名（模板里的 $safeitemname$ 填进去的结果）时，
    /// 换成"模组 Id 前缀_文件名"。前缀取项目根目录 Main.cminfo 的 Id；读不到就什么都不做。
    /// key 不等于文件名的（作者改过的、从别处拷进来的）不动。
    /// 在 VS 打开新文件之前调，一般直接写磁盘；万一已经开着，<see cref="ProjectFileText"/> 改的是编辑器缓冲区。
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

            // 只改根元素 cmap 上的 key 属性，其余文字（XML 声明、缩进、换行）原样保留。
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
            // 新建的文件已经加进项目了，这里只是善后，出错不能影响它。
            ToolkitOutput.Warning("Could not add the mod Id prefix to the map key of " + path + ": " + ex.Message);
        }
    }

    private static string? TryGetPath(ProjectItem item)
    {
        try
        {
            // DTE 的 FileNames 下标从 1 开始。
            return item.FileNames[1];
        }
        catch
        {
            return null;
        }
    }
}
