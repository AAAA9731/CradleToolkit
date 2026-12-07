using System;
using System.IO;
using System.Text;

namespace CradleToolkit;

/// <summary>
/// Saves by writing a temporary file next to the target and then replacing the original: if writing fails midway (disk full, process killed, file locked), the original is still the complete previous version.
/// Editor saves and project file rewrites all go through here (findings.md L3 #1).
/// </summary>
internal static class SafeFile
{
    /// <summary>Same encoding as <see cref="File.WriteAllText(string, string)"/>: UTF-8 without BOM.</summary>
    public static void WriteAllText(string path, string contents)
        => WriteAllText(path, contents, new UTF8Encoding(false));

    public static void WriteAllText(string path, string contents, Encoding encoding)
        => WriteThenCommit(path, temp => File.WriteAllText(temp, contents, encoding));

    public static void WriteAllBytes(string path, byte[] bytes)
        => WriteThenCommit(path, temp => File.WriteAllBytes(temp, bytes));

    /// <summary>For streamed formats (XmlWriter etc.): <paramref name="write"/> writes to the temporary file's stream, which is closed before replacing the original.</summary>
    public static void Write(string path, Action<Stream> write)
        => WriteThenCommit(path, temp =>
        {
            using FileStream stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
            write(stream);
        });

    // In the same folder as the target, so the replace is a rename on the same volume.
    private static string TempPathFor(string path) => path + ".tmp";

    /// <summary>Writes the temporary file; on error deletes it and rethrows, leaving the original untouched. Replaces the original only after writing completes.</summary>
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

    /// <summary>Uses File.Replace when the target exists (keeps the original's attributes and permissions), otherwise renames; on failure deletes the temporary file and rethrows, leaving the original untouched.</summary>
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
            // A temporary file that cannot be deleted is left; the next save overwrites it.
        }
    }
}
