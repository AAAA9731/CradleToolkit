using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CradleToolkit.Mod;

/// <summary>
/// 模组信息文件 <c>Main.cminfo</c>（项目根目录）的内容：根元素 &lt;Mod&gt;，格式就是包里 <c>About\About.xml</c> 的格式，
/// 打包时原样写进包里，所以游戏和加载器不用知道有这个文件。格式与规则以 CradleLoader 预加载器的 ModManifest 为准；
/// 这里读写时保留文件里认不出的元素、属性和注释，只改编辑页管的那几项。
/// </summary>
internal sealed class ModAbout
{
    /// <summary>清单里各元素的顺序；新加的元素按这个顺序插到已有元素中间。</summary>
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

    /// <summary>读清单；文件不存在时返回 null。根元素不是 &lt;Mod&gt; 或 XML 写坏了会抛异常。</summary>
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
            throw new FormatException("The root element must be <Mod>.");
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

        // 先在内存里写好再一次性换进文件：XmlWriter.Create(path) 会先截断原文件，中途失败就只剩半份，
        // 编辑页和构建都会因此报错。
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

    /// <summary>按 <see cref="ElementOrder"/> 插入：放在它前面那些已知元素里最后一个的后面，一个都没有就放最前。</summary>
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

/// <summary>模组信息各项的校验，规则照抄 CradleLoader 预加载器（ModManifest），在编辑页里提前报出来。</summary>
internal static class ModRules
{
    static readonly Regex IdPattern = new(@"^[A-Za-z0-9._\-]+$");

    // SemanticVersioning（预加载器用的库）的严格格式：主.次.修订，数字不带前导零，可带 -预发布 和 +构建号。
    static readonly Regex VersionPattern = new(@"^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z.\-]+)?(\+[0-9A-Za-z.\-]+)?$");

    static readonly Regex GameVersionPattern = new(@"^[0-9]+\.[0-9]+[a-z]$");

    /// <summary>有问题时返回一句说明，没问题返回 null。</summary>
    public static string? CheckId(string id, string what = "Id")
    {
        id = id.Trim();
        if (id.Length == 0)
        {
            return $"{what} is required.";
        }
        if (!IdPattern.IsMatch(id))
        {
            return $"{what} '{id}' may only use letters, digits, '.', '_' and '-'.";
        }
        if (id.EndsWith(".", StringComparison.Ordinal))
        {
            return $"{what} '{id}' must not end with '.'.";
        }
        return null;
    }

    public static bool IsReservedId(string id)
        => string.Equals(id.Trim(), "CradleLoader", StringComparison.OrdinalIgnoreCase)
           || string.Equals(id.Trim(), "aic", StringComparison.OrdinalIgnoreCase);

    public static bool IsVersion(string version) => VersionPattern.IsMatch(version.Trim());

    public static bool IsGameVersion(string version) => GameVersionPattern.IsMatch(version.Trim());

    /// <summary>项目名改成一个合法的默认 Id：非法字符换成 '_'，去掉末尾的点。新建的 Main.cminfo 和编辑页的默认值都用它。</summary>
    public static string SuggestId(string projectName)
    {
        string id = Regex.Replace(projectName.Trim(), @"[^A-Za-z0-9._\-]", "_").TrimEnd('.');
        // 项目名全是中文等非 ASCII 字符时净化后只剩下划线，没有一个字母或数字可用，
        // 直接用 "____" 当 Id 没有意义，改用默认值。
        if (!Regex.IsMatch(id, "[A-Za-z0-9]"))
        {
            return "my.mod";
        }

        return IsReservedId(id) ? "my.mod" : id;
    }
}
