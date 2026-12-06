using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Cui.CuiVisualEditor;
using CradleToolkit.Res.Cres;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>
/// 定义里的 Icon 可以写模组 Res 里一张图的 id：项目里 <c>[CLResource]</c> 的 MImage 字段，写成 <c>Icons.Potion</c>
/// （类名.字段名，和 CUI Image 下拉里显示的一样）或带命名空间的全名。.cres 里按 Image 读的条目就是这种字段。
/// 编辑器和生成器都按这里认。
/// </summary>
internal static class AddonIcons
{
    /// <summary>定义文件所在项目的图片清单。项目根是往上第一个含 .csproj 的目录，不走 VS 项目模型。</summary>
    public static CradleResourceCatalog CatalogFor(string definitionPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string probe = definitionPath ?? string.Empty;
        try
        {
            for (string? dir = Path.GetDirectoryName(probe); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                if (Directory.EnumerateFiles(dir, "*.csproj").Any())
                {
                    probe = Path.Combine(dir, Path.GetFileName(probe));
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
        {
            // 找不到项目根时用定义文件自己的路径。
        }

        return CradleResourceCatalog.ForCuiFile(probe);
    }

    /// <summary>按 id 找图：只有一张对得上时返回它；找不到或有几张同名（不同命名空间）时返回 null，见 <see cref="Matches"/>。</summary>
    public static CradleImageResource? Find(CradleResourceCatalog catalog, string? text)
    {
        IReadOnlyList<CradleImageResource> matches = Matches(catalog, text);
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>按 id 找所有对得上的图：全名优先（只有这一张），其次 <c>类名.字段名</c>（可能有几张同名，按全名去重）。</summary>
    public static IReadOnlyList<CradleImageResource> Matches(CradleResourceCatalog catalog, string? text)
    {
        string id = (text ?? string.Empty).Trim();
        if (id.Length == 0)
        {
            return Array.Empty<CradleImageResource>();
        }

        if (catalog.TryGet(id, out CradleImageResource exact))
        {
            return new[] { exact };
        }

        return catalog.Images
            .Where(image => string.Equals(image.DisplayName, id, StringComparison.Ordinal))
            .GroupBy(image => image.Reference, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
    }

    /// <summary>物品和技能书的 Icon 可以直接写原版物品图标编号；插件写原版插件图标的帧名。</summary>
    public static bool IsGameIconNumber(string? text) =>
        int.TryParse((text ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);

    /// <summary>定义文件对应的 Res 图：项目根\Res\Icons\&lt;类名&gt;.png。</summary>
    public static string PictureFor(string definitionPath)
    {
        return Path.Combine(AddonStaffLooks.ProjectRootOf(definitionPath), "Res", "Icons", Path.GetFileNameWithoutExtension(definitionPath) + ".png");
    }

    /// <summary>
    /// 把 png 放进定义所在项目的 Res\Icons，登记到 Icons.cres 并加进项目，返回 Res 图的 id（类名.字段名，如 Icons.Potion）。
    /// </summary>
    public static string Import(string definitionPath, string pngPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string picture = PictureFor(definitionPath);
        string folder = Path.GetDirectoryName(picture)!;
        Directory.CreateDirectory(folder);

        // 选的已经是 Res 里的那张图时不再拷贝，免得自己覆盖自己。
        if (!string.Equals(Path.GetFullPath(pngPath), Path.GetFullPath(picture), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(pngPath, picture, true);
        }

        string cresPath = Path.Combine(folder, "Icons.cres");
        CresDocument doc = ProjectFileText.Exists(cresPath) ? CresDocument.Parse(ProjectFileText.Read(cresPath)) : new CresDocument();
        string fileName = Path.GetFileName(picture);
        CresEntry? entry = doc.Entries.FirstOrDefault(e => string.Equals(e.File, fileName, StringComparison.OrdinalIgnoreCase));
        if (entry != null)
        {
            // 这张图已经登记过：沿用字段名，种类按图片。
            entry.Kind = CresKind.Image;
        }
        else
        {
            var taken = new HashSet<string>(doc.Entries.Select(e => e.Name), StringComparer.Ordinal);
            entry = new CresEntry { Name = CresNames.MakeUnique(CresNames.FromFileName(fileName), taken, "Icons"), File = fileName, Kind = CresKind.Image };
            doc.Entries.Add(entry);
        }

        ProjectFileText.Write(cresPath, doc.ToXmlString());
        AddonStaffLooks.AddToProject(definitionPath, picture, cresPath);
        return "Icons." + entry.Name;
    }

    public static string? IconOf(AddonDefinitionDocument document) => document switch
    {
        ItemDefinitionDocument item => item.Icon,
        PluginDefinitionDocument plugin => plugin.Icon,
        SkillDefinitionDocument skill => skill.Icon,
        _ => null,
    };
}
