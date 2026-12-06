using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Connections;

/// <summary>
/// 项目目录和里面的地图、连接图文件。项目目录是最近的含 *.csproj 的祖先目录；扫描时跳过 bin、obj、以点开头的目录，以及带 *.csproj 的子目录（那是别的项目）。
/// 生成器和连接图编辑器共用，保证两边对"同一个项目"的理解一致。
/// </summary>
internal static class CmapcProject
{
    /// <summary>文件所在的项目目录，没有 *.csproj 的祖先时返回 null。</summary>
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

    /// <summary>目录下（递归）扩展名为 <paramref name="extension"/> 的文件，不进入 bin、obj、点开头的目录，也不进入带 *.csproj 的子目录。</summary>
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
                // 子目录自己有 *.csproj 时是另一个项目，它的文件归它自己，不算进这个项目。根目录不在这里判断。
                if (!IsSkipped(Path.GetFileName(sub)) && !HasProjectFile(sub))
                    pending.Push(sub);
            }
        }
    }

    /// <summary>项目里的其它 .cmapc（不含 <paramref name="self"/>），按文件名排序。</summary>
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
