using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace CradleToolkit.Map.Assets;

/// <summary>已提取的地图芯片目录，读自缓存根目录下的 catalog.json（format 1）。</summary>
public sealed class MapChipCatalog
{
    private readonly List<MapChipInfo> _chips = new List<MapChipInfo>();
    private readonly Dictionary<uint, MapChipInfo> _byId = new Dictionary<uint, MapChipInfo>();
    private readonly Dictionary<string, MapChipInfo> _byPath = new Dictionary<string, MapChipInfo>(StringComparer.Ordinal);
    private readonly Dictionary<string, List<MapChipInfo>> _byDirectory = new Dictionary<string, List<MapChipInfo>>(StringComparer.Ordinal);
    private readonly List<string> _directories = new List<string>();

    private MapChipCatalog(string root, int chipTableVersion)
    {
        Root = root;
        ChipTableVersion = chipTableVersion;
    }

    /// <summary>缓存根目录。</summary>
    public string Root { get; }

    public int ChipTableVersion { get; }

    public IReadOnlyList<MapChipInfo> Chips => _chips;

    /// <summary>芯片目录名（含尾 "/"，根目录下的芯片为 ""），按序数排序。</summary>
    public IReadOnlyList<string> Directories => _directories;

    /// <summary>读取 root 下的 catalog.json。文件缺失或 format 不是 1 时抛出 <see cref="InvalidDataException"/>。</summary>
    public static MapChipCatalog Load(string root)
    {
        if (string.IsNullOrEmpty(root)) throw new ArgumentException("Catalog root is required.", nameof(root));

        string file = Path.Combine(root, "catalog.json");
        JObject json = JObject.Parse(File.ReadAllText(file, Encoding.UTF8));
        int format = ReadInt(json, "format", 0);
        if (format != 1)
            throw new InvalidDataException("Unsupported catalog.json format " + format + ": " + file);

        var catalog = new MapChipCatalog(root, ReadInt(json, "chipTableVersion", 0));
        if (json["chips"] is JArray chips)
        {
            foreach (JToken token in chips)
                catalog.Add(ParseChip((JObject)token, root));
        }
        catalog._directories.Sort(StringComparer.Ordinal);
        return catalog;
    }

    /// <summary>按芯片 id 查找，不存在返回 null。</summary>
    public MapChipInfo? FindById(uint id)
        => _byId.TryGetValue(id, out MapChipInfo chip) ? chip : null;

    /// <summary>按路径（如 "obj/lift_wood_end_r.png"，区分大小写）查找，不存在返回 null。</summary>
    public MapChipInfo? FindByPath(string path)
        => path != null && _byPath.TryGetValue(path, out MapChipInfo chip) ? chip : null;

    /// <summary>当前地图所在项目的模组图片；<c>res:</c> 开头的 image 交给它解析。编辑器按文件路径设置，null 时 <c>res:</c> 一律解析不到。</summary>
    public MapModImages? ModImages { get; set; }

    /// <summary>
    /// 解析 .cmap 的 image 串（"目录/名.png#id" 或 "目录/名.png"）：先按 #id 查，再按 # 前的路径查。
    /// <c>res:</c> 开头的模组图片由 <see cref="ModImages"/> 解析。
    /// </summary>
    public MapChipInfo? Resolve(string image)
    {
        if (string.IsNullOrEmpty(image)) return null;
        if (CradleLoader.Map.Authoring.CmapImageSource.IsModImage(image)) return ModImages?.Resolve(image);
        int hash = image.IndexOf('#');
        if (hash < 0) return FindByPath(image);

        if (uint.TryParse(image.Substring(hash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
        {
            MapChipInfo? byId = FindById(id);
            if (byId != null) return byId;
        }
        return FindByPath(image.Substring(0, hash));
    }

    /// <summary>列出目录下的芯片；目录不存在时返回空列表。</summary>
    public IReadOnlyList<MapChipInfo> InDirectory(string dir)
    {
        if (dir != null && _byDirectory.TryGetValue(dir, out List<MapChipInfo> list)) return list;
        return Array.Empty<MapChipInfo>();
    }

    private void Add(MapChipInfo chip)
    {
        _chips.Add(chip);
        if (!_byId.ContainsKey(chip.Id)) _byId.Add(chip.Id, chip);
        if (!_byPath.ContainsKey(chip.Path)) _byPath.Add(chip.Path, chip);
        if (!_byDirectory.TryGetValue(chip.Directory, out List<MapChipInfo> list))
        {
            list = new List<MapChipInfo>();
            _byDirectory.Add(chip.Directory, list);
            _directories.Add(chip.Directory);
        }
        list.Add(chip);
    }

    private static MapChipInfo ParseChip(JObject o, string root)
    {
        string path = ReadString(o, "path");
        string png = ReadString(o, "png");
        uint basicFlags = (uint)ReadLong(o, "basicFlags", 0);

        var chip = new MapChipInfo
        {
            Id = (uint)ReadLong(o, "id", 0),
            Path = path,
            Png = AbsolutePath(root, png),
            Directory = DirectoryOf(path),
            Name = NameOf(path),
            Package = ReadString(o, "package", ""),
            Width = ReadInt(o, "width", 0),
            Height = ReadInt(o, "height", 0),
            ShiftX = ReadInt(o, "shiftX", 0),
            ShiftY = ReadInt(o, "shiftY", 0),
            Columns = ReadInt(o, "columns", 1),
            Rows = ReadInt(o, "rows", 1),
            Config = o["config"] is JArray cfg ? cfg.Select(t => (byte)(int)t).ToArray() : Array.Empty<byte>(),
            MeshType = ReadInt(o, "meshType", (int)((basicFlags >> 8) & 3)),
            BasicFlags = basicFlags,
            Family = ReadString(o, "family", ""),
            MetaFlags = (uint)ReadLong(o, "metaFlags", 0),
            NestedParent = Field(o, "nestedParent") is JToken parent ? (uint?)(long)parent : null,
        };

        var extras = new List<MapChipExtra>();
        if (o["extras"] is JArray extraArray)
        {
            foreach (JToken token in extraArray)
            {
                var e = (JObject)token;
                extras.Add(new MapChipExtra
                {
                    Kind = ReadString(e, "kind"),
                    Png = AbsolutePath(root, ReadString(e, "png")),
                    Width = ReadInt(e, "width", 0),
                    Height = ReadInt(e, "height", 0),
                    Dx = ReadDouble(e, "dx", 0),
                    Dy = ReadDouble(e, "dy", 0),
                });
            }
        }
        chip.Extras = extras;
        return chip;
    }

    private static string AbsolutePath(string root, string relative)
        => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static string DirectoryOf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path.Substring(0, slash + 1);
    }

    private static string NameOf(string path)
    {
        int slash = path.LastIndexOf('/');
        string file = slash < 0 ? path : path.Substring(slash + 1);
        return file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? file.Substring(0, file.Length - 4) : file;
    }

    private static JToken? Field(JObject o, string name)
    {
        JToken? token = o[name];
        return token == null || token.Type == JTokenType.Null ? null : token;
    }

    private static int ReadInt(JObject o, string name, int fallback)
        => Field(o, name) is JToken t ? (int)t : fallback;

    private static long ReadLong(JObject o, string name, long fallback)
        => Field(o, name) is JToken t ? (long)t : fallback;

    private static double ReadDouble(JObject o, string name, double fallback)
        => Field(o, name) is JToken t ? (double)t : fallback;

    private static string ReadString(JObject o, string name, string? fallback = null)
    {
        if (Field(o, name) is JToken t) return (string?)t ?? "";
        if (fallback != null) return fallback;
        throw new InvalidDataException("catalog.json entry is missing '" + name + "'.");
    }
}

/// <summary>一个芯片图（catalog.json 里 chips 的一条）。坐标与尺寸单位是像素；位置公式见 MapDrawList。</summary>
public sealed class MapChipInfo
{
    private const uint FlagLit = 1u << 12;
    private const uint FlagInvisible = 1u << 13;
    private const uint FlagOvertop = 1u << 14;
    private const uint FlagMergeToOne = 1u << 16;

    public uint Id { get; internal set; }

    /// <summary>.cmap 里 image 的 # 前半段，如 "obj/lift_wood_end_r.png"。</summary>
    public string Path { get; internal set; } = "";

    /// <summary>主图的绝对路径。</summary>
    public string Png { get; internal set; } = "";

    /// <summary>目录名，含尾 "/"；根目录下为 ""。</summary>
    public string Directory { get; internal set; } = "";

    /// <summary>去掉目录和 .png 后缀的文件名。</summary>
    public string Name { get; internal set; } = "";

    public string Package { get; internal set; } = "";

    /// <summary>主图像素尺寸。</summary>
    public int Width { get; internal set; }

    public int Height { get; internal set; }

    public int ShiftX { get; internal set; }

    public int ShiftY { get; internal set; }

    public int Columns { get; internal set; }

    public int Rows { get; internal set; }

    /// <summary>Columns * Rows 个字节，行优先，第 0 行在最上。</summary>
    public byte[] Config { get; internal set; } = Array.Empty<byte>();

    /// <summary>0、1 为背景（B），2 为地面（G），3 为顶层（T）。</summary>
    public int MeshType { get; internal set; }

    public uint BasicFlags { get; internal set; }

    /// <summary>family 名，如 "shadow"；无 family 为 ""。</summary>
    public string Family { get; internal set; } = "";

    /// <summary>芯片的 META 标志位（bit 位见 IsLit 等属性）。</summary>
    public uint MetaFlags { get; internal set; }

    /// <summary>嵌套子图（大块地形切片）的父芯片 id；普通芯片为 null。</summary>
    public uint? NestedParent { get; internal set; }

    public IReadOnlyList<MapChipExtra> Extras { get; internal set; } = Array.Empty<MapChipExtra>();

    /// <summary>draw_lit_layer（bit 12）：整个芯片画进光照层。</summary>
    public bool IsLit => (MetaFlags & FlagLit) != 0;

    /// <summary>invisible（bit 13）：游戏里不画，只参与碰撞。</summary>
    public bool IsInvisible => (MetaFlags & FlagInvisible) != 0;

    /// <summary>draw_overtop_layer（bit 14）：整个芯片画进覆盖层。</summary>
    public bool IsOvertop => (MetaFlags & FlagOvertop) != 0;

    /// <summary>merge_to_one_layer（bit 16）：附加层并入主图所在的网格。</summary>
    public bool IsMergeToOne => (MetaFlags & FlagMergeToOne) != 0;

    /// <summary>模组图片（Path 是 <c>res:</c> 开头的串，Id 为 0）：只能当 picture 放，image 串就是 Path，不带 #id。</summary>
    public bool IsModImage => CradleLoader.Map.Authoring.CmapImageSource.IsModImage(Path);

    public override string ToString() => Path;
}

/// <summary>附加层（背景、地面、顶层、光照、覆盖层之一）。</summary>
public sealed class MapChipExtra
{
    /// <summary>background、ground、top、light、overtop 之一。</summary>
    public string Kind { get; internal set; } = "";

    public string Png { get; internal set; } = "";

    public int Width { get; internal set; }

    public int Height { get; internal set; }

    /// <summary>附加层中心相对主图中心的偏移（像素，x 向右、y 向下，未施加放置的旋转和翻转）。</summary>
    public double Dx { get; internal set; }

    public double Dy { get; internal set; }
}
