using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using CradleToolkit.Cui;
using CradleToolkit.Localization;

namespace CradleToolkit.Res.Cres;

/// <summary>Resource kind; decides the generated field type, matching one-to-one the field types accepted by the runtime <c>ModResources.BindStaticFields</c>.</summary>
public enum CresKind
{
    Image,
    Texture,
    Audio,
    Pxls,
    Video,
    Bytes,
}

/// <summary>One entry in a .cres file; generates one field.</summary>
internal sealed class CresEntry
{
    public string Name = "";

    /// <summary>Relative to the folder containing the .cres file, separated by /, with extension.</summary>
    public string File = "";

    public CresKind Kind;

    /// <summary>Line number in the file (starting at 1); 0 for new entries.</summary>
    public int Line;
}

/// <summary>
/// .cres resource list: placed in a folder under the mod project's Res\, it lists the files in that folder to bind; saving generates one
/// <c>[CLResourceFolder]</c> class with one <c>[CLResource]</c> field per entry. The element name is the kind:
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

    /// <summary>Content that cannot be understood (invalid XML, wrong root element, version too new, unknown element) throws <see cref="InvalidDataException"/>, so it is not dropped on save.</summary>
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
            throw new InvalidDataException(Strings.Res_NotValidXML + ex.Message, ex);
        }

        XElement? root = xml.Root;
        if (root == null || root.Name.LocalName != RootName)
        {
            throw new InvalidDataException(string.Format(Strings.Res_TheRootElementMustBe, RootName));
        }

        string? versionText = (string?)root.Attribute("Version");
        if (versionText != null && (!int.TryParse(versionText, out int version) || version > CurrentVersion))
        {
            throw new InvalidDataException(string.Format(Strings.Res_VersionWasWrittenByANewer, versionText));
        }

        foreach (XElement element in root.Elements())
        {
            int line = ((IXmlLineInfo)element).LineNumber;
            if (!Enum.TryParse(element.Name.LocalName, false, out CresKind kind) || !Enum.IsDefined(typeof(CresKind), kind))
            {
                throw new InvalidDataException(string.Format(Strings.Res_UnknownEntryOnLine, element.Name.LocalName, line));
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

/// <summary>Kinds and their extensions; the extension table matches the runtime <c>ResourceKindExtensions</c>.</summary>
internal static class CresKinds
{
    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };
    private static readonly string[] AudioExtensions = { ".ogg", ".wav" };
    private static readonly string[] PxlsExtensions = { ".pxls", ".pxl" };
    private static readonly string[] VideoExtensions = { ".mp4" };

    public static bool IsImageFile(string? file) => Has(ImageExtensions, file);

    /// <summary>Default kind for a newly added file.</summary>
    public static CresKind DefaultFor(string file)
    {
        if (Has(ImageExtensions, file)) return CresKind.Image;
        if (Has(AudioExtensions, file)) return CresKind.Audio;
        if (Has(PxlsExtensions, file)) return CresKind.Pxls;
        if (Has(VideoExtensions, file)) return CresKind.Video;
        return CresKind.Bytes;
    }

    /// <summary>Kinds this file can be read as. Any file can be read as bytes.</summary>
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

    /// <summary>Short field type name shown in the UI.</summary>
    public static string TypeLabel(CresKind kind) => kind switch
    {
        CresKind.Image => "MImage",
        CresKind.Texture => "Texture2D",
        CresKind.Audio => "AudioClip",
        CresKind.Pxls => "PxlsCharacterHandle",
        CresKind.Video => "VideoHandle",
        _ => "byte[]",
    };

    /// <summary>Kind name shown in the UI.</summary>
    public static string Label(CresKind kind) => kind switch
    {
        CresKind.Image => Strings.Cui_Image,
        CresKind.Texture => Strings.Res_KindTexture,
        CresKind.Audio => Strings.Res_KindAudio,
        CresKind.Pxls => Strings.Res_KindPxls,
        CresKind.Video => Strings.Res_KindVideo,
        CresKind.Bytes => Strings.Res_KindBytes,
        _ => kind.ToString(),
    };

    /// <summary>Kind name in messages: the enum name in English (Pxls, not PXLS), the same Chinese label as <see cref="Label"/>.</summary>
    public static string Name(CresKind kind) => kind == CresKind.Pxls ? Strings.Res_KindPxlsName : Label(kind);

    public static string Description(CresKind kind) => kind switch
    {
        CresKind.Image => Strings.Res_AGameMeshImageUseIt,
        CresKind.Texture => Strings.Res_APlainUnityTexture,
        CresKind.Audio => Strings.Res_AUnityAudioClip,
        CresKind.Pxls => Strings.Res_APixelLinerCharacterWithItsPoses,
        CresKind.Video => Strings.Res_AVideoHandle,
        _ => Strings.Res_TheRawBytesOfTheFile,
    };

    private static bool Has(string[] extensions, string? file)
    {
        string ext = Path.GetExtension(file ?? "");
        return extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>File path in a .cres file: relative to the folder containing the .cres file, separated by /.</summary>
internal static class CresPaths
{
    public static string Normalize(string? file)
        => (file ?? "").Trim().Replace('\\', '/').TrimStart('/');

    /// <summary>Whether the path stays inside the folder (not absolute, no ..).</summary>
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

    /// <summary>Returns the relative path (/ separated) when full is inside dir; otherwise null.</summary>
    public static string? RelativeTo(string dir, string full)
    {
        string root = dir.TrimEnd('\\', '/') + "\\";
        string path = full.Replace('/', '\\');
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && path.Length > root.Length
            ? path.Substring(root.Length).Replace('\\', '/')
            : null;
    }
}

/// <summary>Field name: taken from the file name by default and converted to PascalCase.</summary>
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

    /// <summary>When baseName is taken (or equals the class name), appends 2, 3... in turn.</summary>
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
/// The path of the folder containing the .cres file, relative to Res\, is the <c>[CLResourceFolder]</c>.
/// The project folder is the nearest parent folder with a .csproj.
/// </summary>
internal sealed class CresLocation
{
    public string FolderDir { get; private set; } = "";

    public string? ResDir { get; private set; }

    /// <summary>Relative to Res\, separated by /; an empty string when directly in Res\.</summary>
    public string Folder { get; private set; } = "";

    /// <summary>Explanation when not inside Res\; null means the location is fine.</summary>
    public string? Error { get; private set; }

    /// <summary>For display, such as <c>Res\Icons</c>.</summary>
    public string Display => Folder.Length == 0 ? "Res" : "Res\\" + Folder.Replace('/', '\\');

    public static CresLocation Resolve(string cresPath)
    {
        var location = new CresLocation { FolderDir = Path.GetDirectoryName(Path.GetFullPath(cresPath)) };

        string? projectDir = FindProjectDir(location.FolderDir);
        if (projectDir == null)
        {
            location.Error = Strings.Res_ThisFileIsnTInsideA;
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
            location.Error = Strings.Res_MoveThisFileIntoTheProject;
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

/// <summary>A problem with one entry. Error entries generate no field; Warning entries (file not found) still generate one and log at runtime.</summary>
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
    /// Checks each entry and returns problems matching entries one-to-one (null when fine). The editor and generator share these rules.
    /// With duplicate names the first entry generates normally and the later ones are errors.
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
            return new CresProblem(Strings.Res_GiveItAName, true);
        }

        if (!CSharpLiteral.IsIdentifier(entry.Name))
        {
            return new CresProblem(Strings.Res_TheNameMustBeAValid, true);
        }

        if (entry.Name == className)
        {
            return new CresProblem(string.Format(Strings.Res_TheNameCanTBeThe, className), true);
        }

        if (!seen.Add(entry.Name))
        {
            return new CresProblem(Strings.Res_AnEntryAboveAlreadyUsesThis, true);
        }

        if (string.IsNullOrEmpty(entry.File))
        {
            return new CresProblem(Strings.Res_NoFile, true);
        }

        if (!CresPaths.StaysInside(entry.File))
        {
            return new CresProblem(Strings.Res_TheFileMustBeInsideThis, true);
        }

        if (!CresKinds.AllowedFor(entry.File).Contains(entry.Kind))
        {
            string ext = Path.GetExtension(entry.File);
            string fileText = ext.Length == 0 ? Strings.Res_FileWithoutAnExtension : string.Format(Strings.Res_ExtensionFile, ext);
            return new CresProblem(string.Format(Strings.Res_FileCannotBeLoadedAs, fileText, CresKinds.Name(entry.Kind)), true);
        }

        if (location.Error == null && !File.Exists(CresPaths.ToFullPath(location.FolderDir, entry.File)))
        {
            return new CresProblem(Strings.Res_FileNotFound, false);
        }

        return null;
    }
}
