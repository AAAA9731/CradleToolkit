using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using CradleToolkit.Cui;

namespace CradleToolkit.Res.Cres;

/// <summary>素材种类，决定生成字段的类型，和运行时 <c>ModResources.BindStaticFields</c> 认的字段类型一一对应。</summary>
public enum CresKind
{
    Image,
    Texture,
    Audio,
    Pxls,
    Video,
    Bytes,
}

/// <summary>.cres 里的一条：生成一个字段。</summary>
internal sealed class CresEntry
{
    public string Name = "";

    /// <summary>相对 .cres 所在文件夹，用 / 分隔，带扩展名。</summary>
    public string File = "";

    public CresKind Kind;

    /// <summary>在文件里的行号（从 1 开始），新建的条目为 0。</summary>
    public int Line;
}

/// <summary>
/// .cres 资源清单：放在模组项目 Res\ 下的某个文件夹里，列出这个文件夹里要绑定的文件，保存时生成一个
/// <c>[CLResourceFolder]</c> 类，每条一个 <c>[CLResource]</c> 字段。元素名就是种类：
/// <code>
/// &lt;CRes Version="1"&gt;
///   &lt;Image Name="Potion" File="potion.png" /&gt;
/// &lt;/CRes&gt;
/// </code>
/// </summary>
internal sealed class CresDocument
{
    public const int CurrentVersion = 1;
    public const string RootName = "CRes";

    public List<CresEntry> Entries { get; } = new();

    /// <summary>读不懂的内容（非法 XML、根元素不对、版本太新、未知元素）抛 <see cref="InvalidDataException"/>，免得存盘时把它们丢掉。</summary>
    public static CresDocument Parse(string text)
    {
        var doc = new CresDocument();
        if (string.IsNullOrWhiteSpace(text))
        {
            return doc;
        }

        XDocument xml;
        try
        {
            xml = XDocument.Parse(text, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("Not valid XML: " + ex.Message, ex);
        }

        XElement? root = xml.Root;
        if (root == null || root.Name.LocalName != RootName)
        {
            throw new InvalidDataException($"The root element must be <{RootName}>.");
        }

        string? versionText = (string?)root.Attribute("Version");
        if (versionText != null && (!int.TryParse(versionText, out int version) || version > CurrentVersion))
        {
            throw new InvalidDataException($"Version {versionText} was written by a newer CradleToolkit.");
        }

        foreach (XElement element in root.Elements())
        {
            int line = ((IXmlLineInfo)element).LineNumber;
            if (!Enum.TryParse(element.Name.LocalName, false, out CresKind kind) || !Enum.IsDefined(typeof(CresKind), kind))
            {
                throw new InvalidDataException($"Unknown entry <{element.Name.LocalName}> on line {line}.");
            }

            doc.Entries.Add(new CresEntry
            {
                Name = ((string?)element.Attribute("Name") ?? "").Trim(),
                File = CresPaths.Normalize((string?)element.Attribute("File")),
                Kind = kind,
                Line = line,
            });
        }

        return doc;
    }

    public string ToXmlString()
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        sb.Append('<').Append(RootName).Append(" Version=\"").Append(CurrentVersion).Append("\">\n");
        foreach (CresEntry entry in Entries)
        {
            sb.Append("  <").Append(entry.Kind)
                .Append(" Name=\"").Append(SecurityElement.Escape(entry.Name ?? ""))
                .Append("\" File=\"").Append(SecurityElement.Escape(entry.File ?? ""))
                .Append("\" />\n");
        }
        sb.Append("</").Append(RootName).Append(">\n");
        return sb.ToString();
    }
}

/// <summary>种类和扩展名的对应，扩展名表同运行时 <c>ResourceKindExtensions</c>。</summary>
internal static class CresKinds
{
    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };
    private static readonly string[] AudioExtensions = { ".ogg", ".wav" };
    private static readonly string[] PxlsExtensions = { ".pxls", ".pxl" };
    private static readonly string[] VideoExtensions = { ".mp4" };

    public static bool IsImageFile(string? file) => Has(ImageExtensions, file);

    /// <summary>新加文件时的默认种类。</summary>
    public static CresKind DefaultFor(string file)
    {
        if (Has(ImageExtensions, file)) return CresKind.Image;
        if (Has(AudioExtensions, file)) return CresKind.Audio;
        if (Has(PxlsExtensions, file)) return CresKind.Pxls;
        if (Has(VideoExtensions, file)) return CresKind.Video;
        return CresKind.Bytes;
    }

    /// <summary>这个文件能按哪些种类读。任何文件都能按字节读。</summary>
    public static IReadOnlyList<CresKind> AllowedFor(string file)
    {
        if (Has(ImageExtensions, file)) return new[] { CresKind.Image, CresKind.Texture, CresKind.Bytes };
        if (Has(AudioExtensions, file)) return new[] { CresKind.Audio, CresKind.Bytes };
        if (Has(PxlsExtensions, file)) return new[] { CresKind.Pxls, CresKind.Bytes };
        if (Has(VideoExtensions, file)) return new[] { CresKind.Video, CresKind.Bytes };
        return new[] { CresKind.Bytes };
    }

    public static string FieldType(CresKind kind) => kind switch
    {
        CresKind.Image => "global::XX.MImage",
        CresKind.Texture => "global::UnityEngine.Texture2D",
        CresKind.Audio => "global::UnityEngine.AudioClip",
        CresKind.Pxls => "global::CradleLoader.Res.Pxls.PxlsCharacterHandle",
        CresKind.Video => "global::CradleLoader.Res.VideoHandle",
        _ => "byte[]",
    };

    /// <summary>界面上显示的字段类型短名。</summary>
    public static string TypeLabel(CresKind kind) => kind switch
    {
        CresKind.Image => "MImage",
        CresKind.Texture => "Texture2D",
        CresKind.Audio => "AudioClip",
        CresKind.Pxls => "PxlsCharacterHandle",
        CresKind.Video => "VideoHandle",
        _ => "byte[]",
    };

    public static string Description(CresKind kind) => kind switch
    {
        CresKind.Image => "A game mesh image. Use it for CUI Image and the game's own drawing.",
        CresKind.Texture => "A plain Unity texture.",
        CresKind.Audio => "A Unity audio clip.",
        CresKind.Pxls => "A PixelLiner character with its poses. Loaded once the game is ready.",
        CresKind.Video => "A video handle.",
        _ => "The raw bytes of the file.",
    };

    private static bool Has(string[] extensions, string? file)
    {
        string ext = Path.GetExtension(file ?? "");
        return extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>.cres 里的文件路径：相对 .cres 所在文件夹、用 / 分隔。</summary>
internal static class CresPaths
{
    public static string Normalize(string? file)
        => (file ?? "").Trim().Replace('\\', '/').TrimStart('/');

    /// <summary>路径是否留在文件夹里面（不是绝对路径、没有 ..）。</summary>
    public static bool StaysInside(string? file)
    {
        if (file == null || file.Length == 0 || Path.IsPathRooted(file) || file.IndexOf(':') >= 0)
        {
            return false;
        }

        return file.Split('/').All(part => part.Length > 0 && part != "." && part != "..");
    }

    public static string ToFullPath(string folderDir, string file)
        => Path.Combine(folderDir, file.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>full 在 dir 里面时返回相对路径（/ 分隔），否则返回 null。</summary>
    public static string? RelativeTo(string dir, string full)
    {
        string root = dir.TrimEnd('\\', '/') + "\\";
        string path = full.Replace('/', '\\');
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && path.Length > root.Length
            ? path.Substring(root.Length).Replace('\\', '/')
            : null;
    }
}

/// <summary>字段名：默认取自文件名，转成 PascalCase。</summary>
internal static class CresNames
{
    public static string FromFileName(string? file)
    {
        string stem = Path.GetFileNameWithoutExtension(file ?? "");
        var sb = new StringBuilder(stem.Length + 1);
        bool upper = true;
        foreach (char c in stem)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(upper ? char.ToUpperInvariant(c) : c);
                upper = false;
            }
            else
            {
                upper = true;
            }
        }

        if (sb.Length == 0)
        {
            return "Resource";
        }

        if (char.IsDigit(sb[0]))
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }

    /// <summary>baseName 被占用（或和类名相同）时依次加 2、3……</summary>
    public static string MakeUnique(string baseName, ISet<string> taken, string className)
    {
        string name = baseName;
        for (int i = 2; taken.Contains(name) || name == className; i++)
        {
            name = baseName + i;
        }

        return name;
    }
}

/// <summary>
/// .cres 所在文件夹相对 Res\ 的路径就是 <c>[CLResourceFolder]</c>。
/// 项目目录取最近一个带 .csproj 的上级目录。
/// </summary>
internal sealed class CresLocation
{
    public string FolderDir { get; private set; } = "";

    public string? ResDir { get; private set; }

    /// <summary>相对 Res\，/ 分隔；就在 Res\ 下时为空串。</summary>
    public string Folder { get; private set; } = "";

    /// <summary>不在 Res\ 里时的说明；为 null 表示位置没问题。</summary>
    public string? Error { get; private set; }

    /// <summary>显示用，形如 <c>Res\Icons</c>。</summary>
    public string Display => Folder.Length == 0 ? "Res" : "Res\\" + Folder.Replace('/', '\\');

    public static CresLocation Resolve(string cresPath)
    {
        var location = new CresLocation { FolderDir = Path.GetDirectoryName(Path.GetFullPath(cresPath)) };

        string? projectDir = FindProjectDir(location.FolderDir);
        if (projectDir == null)
        {
            location.Error = "This file isn't inside a project folder, so there's no Res folder to load it from.";
            return location;
        }

        location.ResDir = Path.Combine(projectDir, "Res");
        if (string.Equals(location.FolderDir.TrimEnd('\\'), location.ResDir, StringComparison.OrdinalIgnoreCase))
        {
            return location;
        }

        string? folder = CresPaths.RelativeTo(location.ResDir, location.FolderDir);
        if (folder == null)
        {
            location.Error = "Move this file into the project's Res folder or a folder inside it. Only files under Res go into the mod package.";
            return location;
        }

        location.Folder = folder;
        return location;
    }

    private static string? FindProjectDir(string dir)
    {
        for (string? current = dir; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            try
            {
                if (Directory.EnumerateFiles(current, "*.csproj").Any())
                {
                    return current;
                }
            }
            catch
            {
                return null;
            }
        }

        return null;
    }
}

/// <summary>一条的问题。Error 的条目不生成字段；Warning（文件找不到）照样生成，运行时会记日志。</summary>
internal sealed class CresProblem
{
    public CresProblem(string message, bool isError)
    {
        Message = message;
        IsError = isError;
    }

    public string Message { get; }

    public bool IsError { get; }
}

internal static class CresValidation
{
    /// <summary>
    /// 逐条检查，返回和 entries 一一对应的问题（没问题为 null）。编辑器和生成器共用这套规则。
    /// 重名时第一条照常生成，后面的报错。
    /// </summary>
    public static CresProblem?[] Check(IReadOnlyList<CresEntry> entries, CresLocation location, string className)
    {
        var problems = new CresProblem?[entries.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < entries.Count; i++)
        {
            problems[i] = CheckOne(entries[i], location, className, seen);
        }

        return problems;
    }

    private static CresProblem? CheckOne(CresEntry entry, CresLocation location, string className, HashSet<string> seen)
    {
        if (string.IsNullOrEmpty(entry.Name))
        {
            return new CresProblem("Give it a name.", true);
        }

        if (!CSharpLiteral.IsIdentifier(entry.Name))
        {
            return new CresProblem("The name must be a valid C# name: letters, digits and _, not starting with a digit.", true);
        }

        if (entry.Name == className)
        {
            return new CresProblem($"The name can't be the same as the class name ({className}).", true);
        }

        if (!seen.Add(entry.Name))
        {
            return new CresProblem("An entry above already uses this name.", true);
        }

        if (string.IsNullOrEmpty(entry.File))
        {
            return new CresProblem("No file.", true);
        }

        if (!CresPaths.StaysInside(entry.File))
        {
            return new CresProblem("The file must be inside this folder.", true);
        }

        if (!CresKinds.AllowedFor(entry.File).Contains(entry.Kind))
        {
            string ext = Path.GetExtension(entry.File);
            return new CresProblem($"A {(ext.Length == 0 ? "file without an extension" : ext + " file")} can't be loaded as {entry.Kind}.", true);
        }

        if (location.Error == null && !File.Exists(CresPaths.ToFullPath(location.FolderDir, entry.File)))
        {
            return new CresProblem("File not found.", false);
        }

        return null;
    }
}
