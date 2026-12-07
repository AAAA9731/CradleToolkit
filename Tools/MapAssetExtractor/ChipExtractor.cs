using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>Counts for one extraction, used for the DONE line and the summary.</summary>
internal sealed class ExtractSummary
{
    public int Chips { get; set; }

    public int Missing { get; set; }

    public int Packages { get; set; }

    public int Extras { get; set; }

    public int ExtrasSkipped { get; set; }

    public int SizeMismatches { get; set; }
}

/// <summary>
/// Extracts chips per package: first parses every PXLS to build the (folder, layer name) index and the extra-layer index, then decodes each package's textures, crops and writes PNGs.
/// Folder-to-package mapping = the package containing the pose title, matching the game's M2ImageAtlas.prepareAtlasProgress.
/// </summary>
internal static class ChipExtractor
{
    private const string MapChipFilePrefix = "mapchip_";
    private const string PxlFileSuffix = ".pxls.dat";
    private const string TextureFileSuffix = ".pxls.bytes.texture_0.dat";

    /// <summary>Extra grid layer prefixes (M2ChipImagePrefixed.checkPrefix). _Rbackground_ / _Rground_ do not match, so they are not exported.</summary>
    private static readonly (string Prefix, string Kind)[] ExtraPrefixes =
    {
        ("_background_", "background"),
        ("_ground_", "ground"),
        ("_top_", "top"),
        ("_light_", "light"),
        ("_overtop_", "overtop"),
    };

    public static ExtractSummary Run(string gameDir, string outputRoot, Action<int, int, string> onPackageDone, TextWriter log)
    {
        string streaming = Path.Combine(gameDir, "AliceInCradle_Data", "StreamingAssets");
        ChipTable table = ChipTable.Load(Path.Combine(streaming, "m2d", "__m2d_chips.dat"));
        List<PackageEntry> packages = LoadPackages(Path.Combine(streaming, "MapChips"));
        var index = ExtractionIndex.Build(packages);
        IReadOnlyList<ChipRecord> records = table.Records;

        var summary = new ExtractSummary { Packages = packages.Count };
        var resolved = new LayerRef?[records.Count];
        var missing = new List<string>();
        var recordIndexByPath = new Dictionary<string, int>(StringComparer.Ordinal);
        var recordsByPackage = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < records.Count; i++)
        {
            ChipRecord r = records[i];
            if (!recordIndexByPath.ContainsKey(r.RelativePath))
            {
                recordIndexByPath.Add(r.RelativePath, i);
            }
            if (index.Layers.TryGetValue(r.Dir + r.LayerName, out LayerRef? hit))
            {
                resolved[i] = hit;
                AddToGroup(recordsByPackage, hit.Package.Name, i);
                continue;
            }
            string title = r.Dir.TrimEnd('/');
            string reason = index.PoseOwners.TryGetValue(title, out List<string>? owners)
                ? "pose '" + title + "' (pkg " + owners[0] + ") has no layer '" + r.LayerName + "'"
                : "no pose '" + title + "' in any package";
            missing.Add(r.RelativePath + "\t" + reason);
        }

        var outputs = new ChipOutput?[records.Count];
        var createdDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int done = 0;
        foreach (PackageEntry package in packages)
        {
            recordsByPackage.TryGetValue(package.Name, out List<int>? recs);
            index.ExtrasByPackage.TryGetValue(package.Name, out List<ExtraRef>? extras);
            if ((recs == null || recs.Count == 0) && (extras == null || extras.Count == 0))
            {
                done++;
                onPackageDone(done, packages.Count, package.Title);
                continue;
            }

            BgraImage texture = UnityAssets.ReadTexture2D(package.TexturePath);
            var cache = new LayerCache();
            if (recs != null)
            {
                foreach (int i in recs)
                {
                    ChipRecord r = records[i];
                    LayerRef lr = resolved[i]!;
                    BgraImage layer = cache.Get(lr, texture);
                    BgraImage image = r.IsNested ? ImageOps.Crop(layer, r.CropX, r.CropY, r.Width, r.Height) : layer;
                    if (image.Width != r.Width || image.Height != r.Height)
                    {
                        summary.SizeMismatches++;
                        log.WriteLine("warning: size mismatch " + r.RelativePath + " table " + r.Width + "x" + r.Height
                            + " image " + image.Width + "x" + image.Height);
                    }
                    SavePng(outputRoot, "chips/" + r.RelativePath, image, createdDirs);
                    outputs[i] = new ChipOutput(package.Title, r);
                }
            }

            if (extras != null)
            {
                foreach (ExtraRef e in extras)
                {
                    string targetPath = e.Dir + e.Target + ".png";
                    if (!recordIndexByPath.TryGetValue(targetPath, out int t) || resolved[t] == null || outputs[t] == null
                        || resolved[t]!.Package != package)
                    {
                        summary.ExtrasSkipped++;
                        continue;
                    }
                    ImageRect rect = e.Layer.Image!.Value;
                    BgraImage image = RenderLayer(texture, package.Pxl.Atlases[rect.Atlas], e.Layer);
                    string rel = e.Dir + e.Target + "." + e.Kind + ".png";
                    SavePng(outputRoot, "chips/" + rel, image, createdDirs);
                    PxlLayer mainLayer = resolved[t]!.Layer;
                    outputs[t]!.Extras.Add(new ChipExtra(
                        e.Kind,
                        "chips/" + rel,
                        image.Width,
                        image.Height,
                        e.Layer.CenterX - mainLayer.CenterX,
                        e.Layer.CenterY - mainLayer.CenterY));
                    summary.Extras++;
                }
            }

            done++;
            onPackageDone(done, packages.Count, package.Title);
        }

        var written = new List<ChipOutput>();
        for (int i = 0; i < outputs.Length; i++)
        {
            if (outputs[i] != null)
            {
                written.Add(outputs[i]!);
            }
        }
        summary.Chips = written.Count;
        summary.Missing = missing.Count;

        CatalogWriter.Write(Path.Combine(outputRoot, "catalog.json"), table, written);
        VerifyCatalogFiles(outputRoot, written);
        if (missing.Count > 0)
        {
            File.WriteAllLines(Path.Combine(outputRoot, "missing.txt"), missing.ToArray(), new UTF8Encoding(false));
        }
        log.WriteLine("packages " + packages.Count + " | chips " + summary.Chips + " | missing " + summary.Missing
            + " | size mismatches " + summary.SizeMismatches);
        log.WriteLine("extras written " + summary.Extras + " | skipped (no target chip) " + summary.ExtrasSkipped);
        return summary;
    }

    /// <summary>Every png in the catalog (main images and extra layers) must exist on disk; otherwise throws (CLI exit code 1).</summary>
    private static void VerifyCatalogFiles(string root, List<ChipOutput> chips)
    {
        var missing = new List<string>();
        foreach (ChipOutput chip in chips)
        {
            CheckFile(root, "chips/" + chip.Record.RelativePath, missing);
            foreach (ChipExtra extra in chip.Extras)
            {
                CheckFile(root, extra.Png, missing);
            }
        }
        if (missing.Count > 0)
        {
            throw new InvalidDataException(missing.Count + " catalog png entries missing on disk, first: " + missing[0]);
        }
    }

    private static void CheckFile(string root, string relativePath, List<string> missing)
    {
        if (!File.Exists(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar))))
        {
            missing.Add(relativePath);
        }
    }

    private static List<PackageEntry> LoadPackages(string mapChipDir)
    {
        string[] files = Directory.GetFiles(mapChipDir, MapChipFilePrefix + "*" + PxlFileSuffix);
        Array.Sort(files, StringComparer.Ordinal);
        var result = new List<PackageEntry>(files.Length);
        foreach (string file in files)
        {
            string fileName = Path.GetFileName(file);
            string name = fileName.Substring(MapChipFilePrefix.Length, fileName.Length - MapChipFilePrefix.Length - PxlFileSuffix.Length);
            string texturePath = Path.Combine(mapChipDir, MapChipFilePrefix + name + TextureFileSuffix);
            PxlPackage pxl = PxlFile.Parse(UnityAssets.ReadTextAsset(file));
            result.Add(new PackageEntry(name, texturePath, pxl));
        }
        return result;
    }

    private static void AddToGroup(Dictionary<string, List<int>> groups, string key, int value)
    {
        if (!groups.TryGetValue(key, out List<int>? list))
        {
            list = new List<int>();
            groups[key] = list;
        }
        list.Add(value);
    }

    private static void SavePng(string root, string relativePath, BgraImage image, HashSet<string> createdDirs)
    {
        string full = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        string dir = Path.GetDirectoryName(full)!;
        if (createdDirs.Add(dir))
        {
            Directory.CreateDirectory(dir);
        }
        image.SavePng(full);
    }

    /// <summary>
    /// Layer crop (pixel version of M2ImageAtlas.makeMesh): takes the texture by atlas rectangle, nearest-neighbor scales it when its size differs from input,
    /// then applies zmx/zmy flip and scale and rotR rotation.
    /// </summary>
    private static BgraImage RenderLayer(BgraImage texture, PxlAtlas atlas, PxlLayer layer)
    {
        ImageRect rect = layer.Image!.Value;
        double scale = atlas.TexWidth > 0 ? texture.Width / (double)atlas.TexWidth : 1.0;
        int w = rect.W;
        int h = rect.H;
        int x0 = (int)Math.Round(rect.X * scale);
        int y0 = (int)Math.Round(rect.Y * scale);
        int x1 = (int)Math.Round((rect.X + w) * scale);
        int y1 = (int)Math.Round((rect.Y + h) * scale);
        BgraImage image = ImageOps.Crop(texture, x0, y0, x1 - x0, y1 - y0);
        if (scale != 1)
        {
            image = ImageOps.ResizeNearest(image, w, h);
        }

        double zx = layer.ZoomX;
        double zy = layer.ZoomY;
        if (zx < 0)
        {
            image = ImageOps.FlipHorizontal(image);
        }
        if (zy < 0)
        {
            image = ImageOps.FlipVertical(image);
        }
        int nw = (int)Math.Abs(w * zx);
        int nh = (int)Math.Abs(h * zy);
        if ((nw != w || nh != h) && nw > 0 && nh > 0)
        {
            image = ImageOps.ResizeNearest(image, nw, nh);
        }

        if (layer.Rotation != 0)
        {
            int angle = (int)Math.Round(-layer.Rotation * 57.29577951308232);
            image = ImageOps.Rotate(image, angle);
        }
        return image;
    }

    private sealed class PackageEntry
    {
        public PackageEntry(string name, string texturePath, PxlPackage pxl)
        {
            Name = name;
            TexturePath = texturePath;
            Pxl = pxl;
        }

        /// <summary>Package name from the file name, e.g. "_general".</summary>
        public string Name { get; }

        /// <summary>In-game PXLS title, e.g. "MapChip__general"; written to the package field of the catalog.</summary>
        public string Title => "MapChip_" + Name;

        public string TexturePath { get; }

        public PxlPackage Pxl { get; }
    }

    private sealed class LayerRef
    {
        public LayerRef(PackageEntry package, PxlLayer layer)
        {
            Package = package;
            Layer = layer;
        }

        public PackageEntry Package { get; }

        public PxlLayer Layer { get; }
    }

    private sealed class ExtraRef
    {
        public ExtraRef(PackageEntry package, PxlLayer layer, string dir, string kind, string target)
        {
            Package = package;
            Layer = layer;
            Dir = dir;
            Kind = kind;
            Target = target;
        }

        public PackageEntry Package { get; }

        public PxlLayer Layer { get; }

        public string Dir { get; }

        public string Kind { get; }

        public string Target { get; }
    }

    /// <summary>Consecutive nested sub-images in one package share the parent layer; only the latest render is cached.</summary>
    private sealed class LayerCache
    {
        private LayerRef? _ref;
        private BgraImage? _image;

        public BgraImage Get(LayerRef layer, BgraImage texture)
        {
            if (!ReferenceEquals(_ref, layer) || _image == null)
            {
                _image = RenderLayer(texture, layer.Package.Pxl.Atlases[layer.Layer.Image!.Value.Atlas], layer.Layer);
                _ref = layer;
            }
            return _image;
        }
    }

    /// <summary>
    /// Index after all packages are parsed. Layers and extra layers take the first occurrence (package names sorted first, then pose order, then file order within a pose).
    /// </summary>
    private sealed class ExtractionIndex
    {
        public Dictionary<string, LayerRef> Layers { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, List<string>> PoseOwners { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, List<ExtraRef>> ExtrasByPackage { get; } = new(StringComparer.Ordinal);

        public static ExtractionIndex Build(List<PackageEntry> packages)
        {
            var index = new ExtractionIndex();
            var extraKeys = new HashSet<(string Dir, string Kind, string Target)>();
            foreach (PackageEntry package in packages)
            {
                foreach (PxlPose pose in package.Pxl.Poses)
                {
                    if (pose.Title.StartsWith("_", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    string dir = pose.Title + "/";
                    if (!index.PoseOwners.TryGetValue(pose.Title, out List<string>? owners))
                    {
                        owners = new List<string>();
                        index.PoseOwners[pose.Title] = owners;
                    }
                    if (!owners.Contains(package.Name))
                    {
                        owners.Add(package.Name);
                    }

                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (PxlLayer layer in pose.Layers)
                    {
                        if (layer.IsGroup || layer.Image == null || layer.InStampGroup)
                        {
                            continue;
                        }
                        if (layer.Name.StartsWith("_", StringComparison.Ordinal))
                        {
                            AddExtra(index, extraKeys, package, layer, dir);
                            continue;
                        }
                        if (!seen.Add(layer.Name))
                        {
                            continue;
                        }
                        string key = dir + layer.Name;
                        if (!index.Layers.ContainsKey(key))
                        {
                            index.Layers.Add(key, new LayerRef(package, layer));
                        }
                    }
                }
            }
            return index;
        }

        private static void AddExtra(ExtractionIndex index, HashSet<(string Dir, string Kind, string Target)> keys,
            PackageEntry package, PxlLayer layer, string dir)
        {
            foreach ((string prefix, string kind) in ExtraPrefixes)
            {
                if (!layer.Name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }
                string target = layer.Name.Substring(prefix.Length);
                if (!keys.Add((dir, kind, target)))
                {
                    return;
                }
                if (!index.ExtrasByPackage.TryGetValue(package.Name, out List<ExtraRef>? list))
                {
                    list = new List<ExtraRef>();
                    index.ExtrasByPackage[package.Name] = list;
                }
                list.Add(new ExtraRef(package, layer, dir, kind, target));
                return;
            }
        }
    }
}

/// <summary>An extra layer in the catalog. Dx/Dy is the offset of the extra layer's center from the main layer's center (y down).</summary>
internal sealed class ChipExtra
{
    public ChipExtra(string kind, string png, int width, int height, double dx, double dy)
    {
        Kind = kind;
        Png = png;
        Width = width;
        Height = height;
        Dx = dx;
        Dy = dy;
    }

    public string Kind { get; }

    public string Png { get; }

    public int Width { get; }

    public int Height { get; }

    public double Dx { get; }

    public double Dy { get; }
}

/// <summary>A written chip and its extra layers.</summary>
internal sealed class ChipOutput
{
    public ChipOutput(string package, ChipRecord record)
    {
        Package = package;
        Record = record;
    }

    public string Package { get; }

    public ChipRecord Record { get; }

    public List<ChipExtra> Extras { get; } = new();
}
