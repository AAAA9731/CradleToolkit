using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Assets;

/// <summary>Catalog of extracted map chips, read from catalog.json (format 1) under the cache root.</summary>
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

    /// <summary>Cache root folder.</summary>
    public string Root { get; }

    public int ChipTableVersion { get; }

    public IReadOnlyList<MapChipInfo> Chips => _chips;

    /// <summary>Chip folder names (with trailing "/", "" for chips at the root), in ordinal order.</summary>
    public IReadOnlyList<string> Directories => _directories;

    /// <summary>Reads catalog.json under root. Throws <see cref="InvalidDataException"/> when the file is missing or format is not 1.</summary>
    public static MapChipCatalog Load(string root)
    {
        if (string.IsNullOrEmpty(root)) throw new ArgumentException(Strings.Map_CatalogRootIsRequired, nameof(root));

        string file = Path.Combine(root, "catalog.json");
        JObject json = JObject.Parse(File.ReadAllText(file, Encoding.UTF8));
        int format = ReadInt(json, "format", 0);
        if (format != 1)
            throw new InvalidDataException(Strings.Map_UnsupportedCatalogJsonFormat + format + Strings.Map_Symbol2 + file);

        var catalog = new MapChipCatalog(root, ReadInt(json, "chipTableVersion", 0));
        if (json["chips"] is JArray chips)
        {
            foreach (JToken token in chips)
                catalog.Add(ParseChip((JObject)token, root));
        }
        catalog._directories.Sort(StringComparer.Ordinal);
        return catalog;
    }

    /// <summary>Looks up by chip id; null when not found.</summary>
    public MapChipInfo? FindById(uint id)
        => _byId.TryGetValue(id, out MapChipInfo chip) ? chip : null;

    /// <summary>Looks up by path (such as "obj/lift_wood_end_r.png", case-sensitive); null when not found.</summary>
    public MapChipInfo? FindByPath(string path)
        => path != null && _byPath.TryGetValue(path, out MapChipInfo chip) ? chip : null;

    /// <summary>Mod images of the project the current map is in; images starting with <c>res:</c> are resolved by it. The editor sets it by file path; when null, <c>res:</c> never resolves.</summary>
    public MapModImages? ModImages { get; set; }

    /// <summary>
    /// Resolves a .cmap image string ("folder/name.png#id" or "folder/name.png") with the same rules as the runtime MapImageResolver.Resolve:
    /// splits at the last '#'; when '#' is not at the start and is followed by a valid uint, looks up by id only and returns null when not found. It must not fall back to the path,
    /// otherwise the editor would show tiles the game cannot load. Otherwise looks up the whole string as a path.
    /// Mod images starting with <c>res:</c> are resolved by <see cref="ModImages"/>.
    /// </summary>
    public MapChipInfo? Resolve(string image)
    {
        if (string.IsNullOrEmpty(image)) return null;
        if (CradleLoader.Map.Authoring.CmapImageSource.IsModImage(image)) return ModImages?.Resolve(image);
        int hash = image.LastIndexOf('#');
        if (hash > 0 && uint.TryParse(image.Substring(hash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
            return FindById(id);
        return FindByPath(image);
    }

    /// <summary>Lists the chips in a folder; an empty list when the folder doesn't exist.</summary>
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
        throw new InvalidDataException(Strings.Map_CatalogJsonEntryIsMissing + name + Strings.Map_Symbol3);
    }
}

/// <summary>One chip image (one entry of chips in catalog.json). Coordinates and sizes are in pixels; the position formula is in MapDrawList.</summary>
public sealed class MapChipInfo
{
    private const uint FlagLit = 1u << 12;
    private const uint FlagInvisible = 1u << 13;
    private const uint FlagOvertop = 1u << 14;
    private const uint FlagMergeToOne = 1u << 16;

    public uint Id { get; internal set; }

    /// <summary>The part of a .cmap image before #, such as "obj/lift_wood_end_r.png".</summary>
    public string Path { get; internal set; } = "";

    /// <summary>Absolute path of the main image.</summary>
    public string Png { get; internal set; } = "";

    /// <summary>Folder name with trailing "/"; "" at the root.</summary>
    public string Directory { get; internal set; } = "";

    /// <summary>File name without the folder and .png suffix.</summary>
    public string Name { get; internal set; } = "";

    public string Package { get; internal set; } = "";

    /// <summary>Pixel size of the main image.</summary>
    public int Width { get; internal set; }

    public int Height { get; internal set; }

    public int ShiftX { get; internal set; }

    public int ShiftY { get; internal set; }

    public int Columns { get; internal set; }

    public int Rows { get; internal set; }

    /// <summary>Columns * Rows bytes, row-major, row 0 at the top.</summary>
    public byte[] Config { get; internal set; } = Array.Empty<byte>();

    /// <summary>0 and 1 are background (B), 2 is ground (G), 3 is top (T).</summary>
    public int MeshType { get; internal set; }

    public uint BasicFlags { get; internal set; }

    /// <summary>Family name, such as "shadow"; "" when there is no family.</summary>
    public string Family { get; internal set; } = "";

    /// <summary>The chip's META flag bits (see IsLit and the other properties for bits).</summary>
    public uint MetaFlags { get; internal set; }

    /// <summary>Parent chip id of a nested sub-image (a slice of a large terrain piece); null for ordinary chips.</summary>
    public uint? NestedParent { get; internal set; }

    public IReadOnlyList<MapChipExtra> Extras { get; internal set; } = Array.Empty<MapChipExtra>();

    /// <summary>draw_lit_layer (bit 12): the whole chip is drawn into the light layer.</summary>
    public bool IsLit => (MetaFlags & FlagLit) != 0;

    /// <summary>invisible (bit 13): not drawn in the game, only used for collision.</summary>
    public bool IsInvisible => (MetaFlags & FlagInvisible) != 0;

    /// <summary>draw_overtop_layer (bit 14): the whole chip is drawn into the overlay layer.</summary>
    public bool IsOvertop => (MetaFlags & FlagOvertop) != 0;

    /// <summary>merge_to_one_layer (bit 16): extra layers merge into the main image's mesh.</summary>
    public bool IsMergeToOne => (MetaFlags & FlagMergeToOne) != 0;

    /// <summary>Mod image (Path is a string starting with <c>res:</c>, Id is 0): can only be placed as a picture; the image string is Path, without #id.</summary>
    public bool IsModImage => CradleLoader.Map.Authoring.CmapImageSource.IsModImage(Path);

    public override string ToString() => Path;
}

/// <summary>Extra layer (one of background, ground, top, light, overlay).</summary>
public sealed class MapChipExtra
{
    /// <summary>One of background, ground, top, light, overtop.</summary>
    public string Kind { get; internal set; } = "";

    public string Png { get; internal set; } = "";

    public int Width { get; internal set; }

    public int Height { get; internal set; }

    /// <summary>Offset of the extra layer's center from the main image's center (pixels, x right, y down, before the placement's rotation and flip).</summary>
    public double Dx { get; internal set; }

    public double Dy { get; internal set; }
}
