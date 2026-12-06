using System;
using System.IO;
using System.Text;

namespace CradleToolkit;

/// <summary>
/// 存盘时先写到目标旁边的临时文件，写完再换掉原文件：写到一半出错（磁盘满、进程被结束、文件被占用）时，原文件还是完整的上一份。
/// 编辑器保存和改写项目文件都走这里（findings.md L3 #1）。
/// </summary>
internal static class SafeFile
{
    /// <summary>编码和 <see cref="File.WriteAllText(string, string)"/> 一样：UTF-8，不带 BOM。</summary>
    public static void WriteAllText(string path, string contents)
        => WriteAllText(path, contents, new UTF8Encoding(false));

    public static void WriteAllText(string path, string contents, Encoding encoding)
        => WriteThenCommit(path, temp => File.WriteAllText(temp, contents, encoding));

    public static void WriteAllBytes(string path, byte[] bytes)
        => WriteThenCommit(path, temp => File.WriteAllBytes(temp, bytes));

    /// <summary>流式写出的格式（XmlWriter 等）：<paramref name="write"/> 往临时文件的流里写，写完关掉后再换掉原文件。</summary>
    public static void Write(string path, Action<Stream> write)
        => WriteThenCommit(path, temp =>
        {
            using FileStream stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
            write(stream);
        });

    // 和目标在同一个文件夹里，替换是同一个卷上的改名。
    private static string TempPathFor(string path) => path + ".tmp";

    /// <summary>写临时文件；途中出错就删掉它再抛出，原文件不动。写完才换掉原文件。</summary>
    private static void WriteThenCommit(string path, Action<string> writeTemp)
    {
        string temp = TempPathFor(path);
        try
        {
            writeTemp(temp);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }

        Commit(temp, path);
    }

    /// <summary>目标已存在时用 File.Replace（保留原文件的属性和权限），不存在时直接改名；失败时删掉临时文件再抛出，原文件不动。</summary>
    private static void Commit(string temp, string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Replace(temp, path, null);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // 删不掉的临时文件留着，下次保存会覆盖它。
        }
    }
}
