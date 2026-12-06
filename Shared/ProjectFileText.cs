using System;
using System.IO;
using System.Text;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit;

/// <summary>
/// 读写作者的文本文件（配套 .cs、.cres、.cui 等）。文件在 VS 里开着时走编辑器缓冲区：读到的是没存的改动，写的是替换缓冲区的内容，
/// 作者之后自己存盘，撤销也能撤回。没开着时读写磁盘，写盘用 <see cref="SafeFile"/> 原子写。
/// 直接写磁盘会和开着的编辑器冲突：VS 弹"已在外部修改"，选重新加载会丢掉手写的改动，选不加载则下次保存时冲掉 Toolkit 写的内容。
/// 只能在 UI 线程用。
/// </summary>
internal static class ProjectFileText
{
    /// <summary>文件在磁盘上有，或者在 VS 里开着。</summary>
    public static bool Exists(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return OpenBuffer(path) != null || File.Exists(path);
    }

    /// <summary>文件的当前文本：开着就是编辑器里的（含没存的改动），否则是磁盘上的。两处都没有时抛 <see cref="FileNotFoundException"/>。</summary>
    public static string Read(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        TextDocument? buffer = OpenBuffer(path);
        return buffer != null ? ReadBuffer(buffer) : File.ReadAllText(path);
    }

    /// <summary>
    /// 写入新的全文：开着就把编辑器缓冲区的内容整个换成 <paramref name="text"/>（没存，撤销可以撤回）；没开着就原子写磁盘。
    /// 磁盘上的文件沿用它原来有没有 UTF-8 BOM 的写法；新文件默认不带 BOM，要带的传 <paramref name="encoding"/>。
    /// </summary>
    public static void Write(string path, string text, Encoding? encoding = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        TextDocument? buffer = OpenBuffer(path);
        if (buffer != null)
        {
            string current = ReadBuffer(buffer);
            if (current.Contains("\n"))
            {
                // 缓冲区用哪种换行就用哪种，免得写进去的 \n 把 CRLF 文件弄成混用。
                string newline = current.Contains("\r\n") ? "\r\n" : "\n";
                text = text.Replace("\r\n", "\n").Replace("\n", newline);
            }

            if (text == current)
            {
                // 内容没变就不碰，免得把干净的编辑器标成有改动。
                return;
            }

            EditPoint start = buffer.StartPoint.CreateEditPoint();
            start.ReplaceText(buffer.EndPoint, text, (int)vsEPReplaceTextOptions.vsEPReplaceTextKeepMarkers);
            return;
        }

        SafeFile.WriteAllText(path, text, encoding ?? (HasUtf8Bom(path) ? new UTF8Encoding(true) : new UTF8Encoding(false)));
    }

    /// <summary>VS 里开着的这个文件的文本缓冲；没开着时为 null。</summary>
    private static TextDocument? OpenBuffer(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (Package.GetGlobalService(typeof(DTE)) is not DTE dte)
            {
                return null;
            }

            foreach (Document document in dte.Documents)
            {
                if (string.Equals(document.FullName, path, StringComparison.OrdinalIgnoreCase))
                {
                    return document.Object("TextDocument") as TextDocument;
                }
            }
        }
        catch (Exception ex)
        {
            ToolkitOutput.Warning("couldn't look up the open editor buffer of " + Path.GetFileName(path) + ", so the file on disk is used: " + ex.Message);
        }

        return null;
    }

    private static string ReadBuffer(TextDocument buffer)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return buffer.StartPoint.CreateEditPoint().GetText(buffer.EndPoint);
    }

    private static bool HasUtf8Bom(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        byte[] head = new byte[3];
        using FileStream stream = File.OpenRead(path);
        return stream.Read(head, 0, 3) == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
    }
}
