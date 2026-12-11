using System;
using System.IO;
using System.Text;
#if !CRADLE_VSCODE
using EnvDTE;
using Microsoft.VisualStudio.Shell;
#endif
using CradleToolkit.Localization;

namespace CradleToolkit;

/// <summary>
/// Reads and writes the author's text files (companion .cs, .cres, .cui, etc.). When the file is open in VS it goes through the editor buffer: reads include unsaved changes, writes replace the buffer contents,
/// the author saves later and can undo. When not open it reads and writes the disk, writing atomically with <see cref="SafeFile"/>.
/// Writing the disk directly conflicts with an open editor: VS shows "modified outside", reloading loses hand edits, and not reloading overwrites what the Toolkit wrote on the next save.
/// UI thread only.
/// </summary>
internal static class ProjectFileText
{
    /// <summary>The file exists on disk or is open in VS.</summary>
    public static bool Exists(string path)
    {
#if CRADLE_VSCODE
        return File.Exists(path);
#else
        ThreadHelper.ThrowIfNotOnUIThread();
        return OpenBuffer(path) != null || File.Exists(path);
#endif
    }

    /// <summary>Current text of the file: the editor's (with unsaved changes) when open, otherwise the disk's. Throws <see cref="FileNotFoundException"/> when neither exists.</summary>
    public static string Read(string path)
    {
#if CRADLE_VSCODE
        return File.ReadAllText(path);
#else
        ThreadHelper.ThrowIfNotOnUIThread();
        TextDocument? buffer = OpenBuffer(path);
        return buffer != null ? ReadBuffer(buffer) : File.ReadAllText(path);
#endif
    }

    /// <summary>
    /// Writes the new full text: when open, replaces the whole editor buffer with <paramref name="text"/> (unsaved, undoable); otherwise writes the disk atomically.
    /// A file on disk keeps whether it had a UTF-8 BOM; new files default to no BOM, pass <paramref name="encoding"/> to add one.
    /// </summary>
    public static void Write(string path, string text, Encoding? encoding = null)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
        TextDocument? buffer = OpenBuffer(path);
        if (buffer != null)
        {
            string current = ReadBuffer(buffer);
            if (current.Contains("\n"))
            {
                // Use whatever line ending the buffer uses, so the \n written does not mix line endings in a CRLF file.
                string newline = current.Contains("\r\n") ? "\r\n" : "\n";
                text = text.Replace("\r\n", "\n").Replace("\n", newline);
            }

            if (text == current)
            {
                // Leave it alone when the content is unchanged, so a clean editor is not marked dirty.
                return;
            }

            EditPoint start = buffer.StartPoint.CreateEditPoint();
            start.ReplaceText(buffer.EndPoint, text, (int)vsEPReplaceTextOptions.vsEPReplaceTextKeepMarkers);
            return;
        }

#endif
        SafeFile.WriteAllText(path, text, encoding ?? (HasUtf8Bom(path) ? new UTF8Encoding(true) : new UTF8Encoding(false)));
    }

#if !CRADLE_VSCODE
    /// <summary>The text buffer of this file open in VS; null when not open.</summary>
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
            ToolkitOutput.Warning(Strings.Shared_CouldnTLookUpTheOpen + Path.GetFileName(path) + Strings.Shared_SoTheFileOnDiskIs + ex.Message);
        }

        return null;
    }

    private static string ReadBuffer(TextDocument buffer)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return buffer.StartPoint.CreateEditPoint().GetText(buffer.EndPoint);
    }

#endif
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
