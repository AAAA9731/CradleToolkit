using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CradleToolkit.Mod;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Particles.ProjectSystem;

/// <summary>
/// .ceffect 在项目里的善后：新建时把模板里的分节名换成"模组 Id 前缀_文件名"。粒子和时间线的 KEY 在所有模组之间共用一个空间，
/// 不加前缀两个模组新建的 Sparks 会撞（重名的整份跳过）。
/// </summary>
internal static class CEffectFileCoordinator
{
    static readonly Regex NamePattern = new(@"^[A-Za-z0-9_]+$");

    /// <summary>
    /// 刚从模板加进项目：粒子分节 <c>/* ___ 文件名_spark ___ */</c> 还在时，把它、时间线分节 <c>SETTER.文件名_preview</c>
    /// 和时间线正文里引用粒子的那一行一起换成"模组 Id 前缀_文件名_..."。前缀取项目根目录 Main.cminfo 的 Id；读不到就什么都不做。
    /// 分节名已经被作者改过的不动。
    /// 在 VS 打开新文件之前调，一般直接写磁盘；万一已经开着，<see cref="ProjectFileText"/> 改的是编辑器缓冲区。
    /// </summary>
    internal static void OnItemAdded(ProjectItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? path = TryGetPath(item);
        if (path == null || !string.Equals(Path.GetExtension(path), ".ceffect", StringComparison.OrdinalIgnoreCase))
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

            string particle = name + "_spark";
            string particleHeader = "/* ___ " + particle + " ___ */";
            string timelineHeader = "/* ___ SETTER." + name + "_preview ___ */";

            string[] lines = ProjectFileText.Read(path).Split('\n');
            if (!Array.Exists(lines, line => line.TrimEnd('\r') == particleHeader))
            {
                return;
            }

            string keyPrefix = ModIdReader.ToPrefix(id) + "_";
            string newParticle = keyPrefix + particle;
            string newTimelineHeader = "/* ___ SETTER." + keyPrefix + name + "_preview ___ */";
            string newParticleHeader = "/* ___ " + newParticle + " ___ */";

            // 换行符（行尾的 \r）原样保留，只替换整行内容。
            for (int i = 0; i < lines.Length; i++)
            {
                string bare = lines[i].TrimEnd('\r');
                string tail = lines[i].Substring(bare.Length);
                if (bare == particleHeader)
                {
                    lines[i] = newParticleHeader + tail;
                }
                else if (bare == timelineHeader)
                {
                    lines[i] = newTimelineHeader + tail;
                }
                else if (bare == particle)
                {
                    // 时间线正文引用粒子的那一行。
                    lines[i] = newParticle + tail;
                }
            }

            ProjectFileText.Write(path, string.Join("\n", lines), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            // 新建的文件已经加进项目了，这里只是善后，出错不能影响它。
            ToolkitOutput.Warning("Could not add the mod Id prefix to the section names of " + path + ": " + ex.Message);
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
