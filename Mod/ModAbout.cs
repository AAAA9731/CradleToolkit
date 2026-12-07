using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CradleToolkit.Localization;

namespace CradleToolkit.Mod;

/// <summary>
/// Contents of the mod info file <c>Main.cminfo</c> (project root): root element &lt;Mod&gt;, in the same format as <c>About\About.xml</c> in the package;
/// it is written into the package as is when packing, so the game and loader need not know this file exists. Format and rules follow ModManifest in the CradleLoader preloader;
/// reading and writing here keeps unrecognized elements, attributes and comments in the file and changes only the fields the editor page manages.
/// </summary>
internal sealed class ModAbout
{
    /// <summary>Order of elements in the manifest; new elements are inserted among existing ones in this order.</summary>
    static readonly string[] ElementOrder = { "Name", "Author", "Description", "Url", "GameVersion", "Dependencies" };

    XDocument? document;

    public string Id { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Url { get; set; } = "";
    public string GameVersion { get; set; } = "";
    public List<ModAboutDependency> Dependencies { get; } = new();

    /// <summary>Reads the manifest; returns null when the file does not exist. Throws when the root element is not &lt;Mod&gt; or the XML is malformed.</summary>
    public static ModAbout? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        XDocument document = XDocument.Load(path);
        XElement root = document.Root;
        if (root == null || root.Name.LocalName != "Mod" || root.Name.NamespaceName.Length != 0)
        {
            throw new FormatException(Strings.Mod_TheRootElementMustBeMod);
        }

        var about = new ModAbout
        {
            document = document,
            Id = (string?)root.Attribute("Id") ?? "",
            Version = (string?)root.Attribute("Version") ?? "",
            Name = Text(root, "Name"),
            Author = Text(root, "Author"),
            Description = Text(root, "Description"),
            Url = Text(root, "Url"),
            GameVersion = Text(root, "GameVersion"),
        };

        foreach (XElement mod in root.Element("Dependencies")?.Elements("Mod") ?? Enumerable.Empty<XElement>())
        {
            about.Dependencies.Add(new ModAboutDependency((string?)mod.Attribute("Id") ?? "", (string?)mod.Attribute("MinVersion") ?? ""));
        }

        return about;
    }

    public void Save(string path)
    {
        XDocument doc = document ?? new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("Mod"));
        XElement root = doc.Root!;

        root.SetAttributeValue("Id", Id.Trim());
        root.SetAttributeValue("Version", Version.Trim());
        SetText(root, "Name", Name);
        SetText(root, "Author", Author);
        SetText(root, "Description", Description.Replace("\r\n", "\n"));
        SetText(root, "Url", Url);
        SetText(root, "GameVersion", GameVersion);
        SetDependencies(root);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\r\n",
        };

        // Write into memory first, then swap into the file in one go: XmlWriter.Create(path) truncates the original first, and a failure midway would leave half a file,
        // making both the editor page and the build report errors.
        byte[] bytes;
        using (var memory = new MemoryStream())
        {
            using (XmlWriter writer = XmlWriter.Create(memory, settings))
            {
                doc.Save(writer);
            }

            bytes = memory.ToArray();
        }

        SafeFile.WriteAllBytes(path, bytes);
        document = doc;
    }

    static string Text(XElement root, string name) => root.Element(name)?.Value.Trim() ?? "";

    static void SetText(XElement root, string name, string value)
    {
        value = value.Trim();
        XElement? element = root.Element(name);
        if (value.Length == 0)
        {
            root.Elements(name).Remove();
            return;
        }

        if (element != null)
        {
            element.Value = value;
            return;
        }

        Insert(root, new XElement(name, value));
    }

    void SetDependencies(XElement root)
    {
        List<ModAboutDependency> rows = Dependencies.Where(d => d.Id.Trim().Length != 0).ToList();
        XElement? block = root.Element("Dependencies");
        if (rows.Count == 0)
        {
            if (block != null)
            {
                block.Elements("Mod").Remove();
                if (!block.Elements().Any())
                {
                    block.Remove();
                }
            }
            return;
        }

        if (block == null)
        {
            block = new XElement("Dependencies");
            Insert(root, block);
        }

        block.Elements("Mod").Remove();
        foreach (ModAboutDependency row in rows)
        {
            var mod = new XElement("Mod", new XAttribute("Id", row.Id.Trim()));
            if (row.MinVersion.Trim().Length != 0)
            {
                mod.Add(new XAttribute("MinVersion", row.MinVersion.Trim()));
            }
            block.Add(mod);
        }
    }

    /// <summary>Inserts by <see cref="ElementOrder"/>: after the last known element that precedes it, or first when there is none.</summary>
    static void Insert(XElement root, XElement element)
    {
        int index = Array.IndexOf(ElementOrder, element.Name.LocalName);
        for (int i = index - 1; i >= 0; i--)
        {
            XElement? previous = root.Elements(ElementOrder[i]).LastOrDefault();
            if (previous != null)
            {
                previous.AddAfterSelf(element);
                return;
            }
        }

        XElement? firstKnown = root.Elements().FirstOrDefault(e => Array.IndexOf(ElementOrder, e.Name.LocalName) > index);
        if (firstKnown != null)
        {
            firstKnown.AddBeforeSelf(element);
        }
        else
        {
            root.Add(element);
        }
    }
}

internal sealed class ModAboutDependency
{
    public ModAboutDependency(string id, string minVersion)
    {
        Id = id;
        MinVersion = minVersion;
    }

    public string Id { get; }
    public string MinVersion { get; }
}

/// <summary>Validation of the mod info fields, rules copied from the CradleLoader preloader (ModManifest), reported early on the editor page.</summary>
internal static class ModRules
{
    static readonly Regex IdPattern = new(@"^[A-Za-z0-9._\-]+$");

    // Strict format of SemanticVersioning (the library the preloader uses): major.minor.patch, numbers without leading zeros, optional -prerelease and +build.
    static readonly Regex VersionPattern = new(@"^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z.\-]+)?(\+[0-9A-Za-z.\-]+)?$");

    static readonly Regex GameVersionPattern = new(@"^[0-9]+\.[0-9]+[a-z]$");

    /// <summary>Returns one sentence describing the problem, or null when there is none.</summary>
    public static string? CheckId(string id, string what = "Id")
    {
        id = id.Trim();
        if (id.Length == 0)
        {
            return string.Format(Strings.Mod_IsRequired, what);
        }
        if (!IdPattern.IsMatch(id))
        {
            return string.Format(Strings.Mod_MayOnlyUseLettersDigitsAnd, what, id);
        }
        if (id.EndsWith(".", StringComparison.Ordinal))
        {
            return string.Format(Strings.Mod_MustNotEndWith, what, id);
        }
        return null;
    }

    public static bool IsReservedId(string id)
        => string.Equals(id.Trim(), "CradleLoader", StringComparison.OrdinalIgnoreCase)
           || string.Equals(id.Trim(), "aic", StringComparison.OrdinalIgnoreCase);

    public static bool IsVersion(string version) => VersionPattern.IsMatch(version.Trim());

    public static bool IsGameVersion(string version) => GameVersionPattern.IsMatch(version.Trim());

    /// <summary>Turns the project name into a valid default Id: invalid characters become '_' and trailing dots are removed. Used by new Main.cminfo files and the editor page defaults.</summary>
    public static string SuggestId(string projectName)
    {
        string id = Regex.Replace(projectName.Trim(), @"[^A-Za-z0-9._\-]", "_").TrimEnd('.');
        // When the project name is all non-ASCII characters (e.g. Chinese), only underscores remain after cleaning, with no letter or digit;
        // "____" as an Id is meaningless, so use the default instead.
        if (!Regex.IsMatch(id, "[A-Za-z0-9]"))
        {
            return "my.mod";
        }

        return IsReservedId(id) ? "my.mod" : id;
    }
}
