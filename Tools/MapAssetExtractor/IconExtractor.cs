using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>Counts for icons mode: number of PNGs written (icons without layers do not count).</summary>
internal sealed class IconSummary
{
    public int Items { get; set; }

    public int Enhancers { get; set; }
}

/// <summary>
/// Extracts vanilla icons. All icons are in _icons.pxls: frame n of the first sequence of pose itemrow_category is item icon n;
/// the first sequence of pose enhancer_icon names the enhancer icons by frame name. A frame can be stacked from several image layers (the item +, corner frames, etc.),
/// so each frame is drawn onto a canvas by layer position. The item table (TextAsset "item" in resources.assets) gives which items use each icon,
/// with names from each language's _tx_item.txt under localization. Output: item/&lt;index&gt;.png, enhancer/&lt;frame name&gt;.png and icons.json.
/// </summary>
internal static class IconExtractor
{
    private const int FormatVersion = 1;
    private const string ItemPoseTitle = "itemrow_category";
    private const string EnhancerPoseTitle = "enhancer_icon";
    private const string ItemTableAsset = "item";
    private const string ItemNamePrefix = "%ITEM ";
    private const string ItemNameFileSuffix = "_tx_item.txt";

    /// <summary>File info for one icon in the json; Relative is null and width/height are 0 for frames without layers.</summary>
    private readonly record struct IconImage(string? Relative, int Width, int Height);

    /// <summary>An ICON line in the item table: item Key uses icon Icon.</summary>
    private readonly record struct ItemUse(string Key, int Icon);

    /// <summary>An image layer's position on the sequence canvas (top-left, relative to the origin, pixels) and transform: flip first, then rotate counterclockwise by Angle degrees.</summary>
    private readonly record struct Placement(ImageRect Rect, int Left, int Top, int Width, int Height, bool FlipX, bool FlipY, int Angle);

    /// <summary>
    /// All frames of a pose share one canvas with aligned origins, so icons of the same pose line up. An empty Frames[f] means the frame has no image layers.
    /// </summary>
    private sealed record PoseLayout(List<Placement>[] Frames, int Width, int Height, int OriginX, int OriginY);

    /// <summary>
    /// Extracts into outputDir (the .partial folder from the caller). Throws when anything is missing; the caller deletes .partial so no partial output is left.
    /// </summary>
    public static IconSummary Run(string gameDir, string outputDir, TextWriter log)
    {
        string data = Path.Combine(gameDir, "AliceInCradle_Data");
        string streaming = Path.Combine(data, "StreamingAssets");

        PxlPackage package = PxlFile.Parse(UnityAssets.ReadTextAsset(Path.Combine(streaming, "Pxl", "_icons.pxls.dat")));
        PxlPose itemPose = FindPose(package, ItemPoseTitle);
        PxlPose enhancerPose = FindPose(package, EnhancerPoseTitle);
        PxlSequence itemSeq = FirstSequence(itemPose);
        PxlSequence enhancerSeq = FirstSequence(enhancerPose);
        PoseLayout itemLayout = BuildLayout(itemPose, itemSeq);
        PoseLayout enhancerLayout = BuildLayout(enhancerPose, enhancerSeq);
        int itemCount = itemSeq.FrameCount;
        int enhancerCount = enhancerSeq.FrameCount;

        // ICON beyond the pose's frame count means the wrong file or version was read: report an error; dropping it would make icons chosen by authors mismatch.
        var usedBy = new List<ItemUse>[itemCount];
        for (int i = 0; i < itemCount; i++)
        {
            usedBy[i] = new List<ItemUse>();
        }
        foreach (ItemUse use in ParseItemTable(ReadNamedTextAsset(Path.Combine(data, "resources.assets"), ItemTableAsset)))
        {
            if (use.Icon < 0 || use.Icon >= itemCount)
            {
                throw new InvalidDataException("item '" + use.Key + "' uses ICON " + Inv(use.Icon) + ", but " + ItemPoseTitle + " has only " + Inv(itemCount) + " frames");
            }
            usedBy[use.Icon].Add(use);
        }
        SortedDictionary<string, Dictionary<string, string>> names = ReadItemNames(Path.Combine(streaming, "localization"));

        string itemDir = Path.Combine(outputDir, "item");
        string enhancerDir = Path.Combine(outputDir, "enhancer");
        Directory.CreateDirectory(itemDir);
        Directory.CreateDirectory(enhancerDir);

        Dictionary<int, BgraImage> sheets = DecodeAtlases(package);

        var items = new List<IconImage>(itemCount);
        for (int i = 0; i < itemCount; i++)
        {
            IconImage image = WriteFrame(itemLayout, i, sheets, Path.Combine(itemDir, Inv(i) + ".png"), "item/" + Inv(i) + ".png");
            if (image.Relative == null && usedBy[i].Count > 0)
            {
                log.WriteLine("warning: ICON " + Inv(i) + " (used by " + usedBy[i][0].Key + ") has no image in " + ItemPoseTitle);
            }
            items.Add(image);
        }

        var enhancers = new List<(string Name, IconImage Image)>(enhancerCount);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < enhancerCount; i++)
        {
            string name = enhancerPose.FrameNames[i];
            if (!IsFileName(name))
            {
                throw new InvalidDataException("enhancer frame name can't be used as a file name: '" + name + "'");
            }
            if (!seen.Add(name))
            {
                throw new InvalidDataException("enhancer frame name appears twice: '" + name + "'");
            }
            IconImage image = WriteFrame(enhancerLayout, i, sheets, Path.Combine(enhancerDir, name + ".png"), "enhancer/" + name + ".png");
            enhancers.Add((name, image));
        }

        WriteJson(Path.Combine(outputDir, "icons.json"), items, usedBy, names, enhancers);

        int itemPngs = items.Count(image => image.Relative != null);
        int enhancerPngs = enhancers.Count(e => e.Image.Relative != null);
        int itemMulti = itemLayout.Frames.Count(ps => ps.Count > 1);
        int enhancerMulti = enhancerLayout.Frames.Count(ps => ps.Count > 1);
        log.WriteLine("item icons " + Inv(itemPngs) + " of " + Inv(itemCount) + " frames (" + Inv(itemMulti) + " layered), "
            + "enhancer icons " + Inv(enhancerPngs) + " of " + Inv(enhancerCount) + " frames (" + Inv(enhancerMulti) + " layered)");
        return new IconSummary { Items = itemPngs, Enhancers = enhancerPngs };
    }

    /// <summary>When icons.json already exists (another process finished extracting), counts the PNGs in it for the DONE line.</summary>
    public static IconSummary ReadSummary(string iconsJson)
    {
        string text = File.ReadAllText(iconsJson, Encoding.UTF8);
        return new IconSummary
        {
            Items = CountOccurrences(text, "\"file\": \"item/"),
            Enhancers = CountOccurrences(text, "\"file\": \"enhancer/"),
        };
    }

    private static PxlPose FindPose(PxlPackage package, string title)
    {
        PxlPose[] found = package.Poses.Where(p => p.Title == title).ToArray();
        if (found.Length != 1)
        {
            throw new InvalidDataException("expected one pose '" + title + "' in _icons.pxls, found " + Inv(found.Length));
        }
        return found[0];
    }

    /// <summary>The first sequence. The canvas position is only defined when origin and offset are both 0 (origin at the canvas center); otherwise reports an error instead of guessing.</summary>
    private static PxlSequence FirstSequence(PxlPose pose)
    {
        if (pose.Sequences.Count == 0)
        {
            throw new InvalidDataException("pose '" + pose.Title + "' has no sequence");
        }
        PxlSequence seq = pose.Sequences[0];
        if (seq.BodyX != 0 || seq.BodyY != 0 || seq.ShiftX != 0 || seq.ShiftY != 0)
        {
            throw new InvalidDataException("pose '" + pose.Title + "' sequence has an origin or shift, which this extractor does not place");
        }
        return seq;
    }

    /// <summary>
    /// Computes the placement of all frames and the size of the shared canvas. The canvas is at least the sequence size (origin at center); layers sticking out enlarge it to fit.
    /// </summary>
    private static PoseLayout BuildLayout(PxlPose pose, PxlSequence seq)
    {
        var frames = new List<Placement>[seq.FrameCount];
        int minX = -(seq.Width / 2);
        int minY = -(seq.Height / 2);
        int maxX = seq.Width - seq.Width / 2;
        int maxY = seq.Height - seq.Height / 2;
        for (int f = 0; f < seq.FrameCount; f++)
        {
            frames[f] = Placements(pose.Frames[f], pose.Title + " frame " + Inv(f));
            foreach (Placement p in frames[f])
            {
                minX = Math.Min(minX, p.Left);
                minY = Math.Min(minY, p.Top);
                maxX = Math.Max(maxX, p.Left + p.Width);
                maxY = Math.Max(maxY, p.Top + p.Height);
            }
        }
        return new PoseLayout(frames, maxX - minX, maxY - minY, -minX, -minY);
    }

    /// <summary>
    /// Image layers in a frame (layers with a null Image are dropped by the game too and are ignored here). Layer x/y is the image center
    /// and already includes the 0.5 correction for odd widths/heights (PxlFile.ReadLayer), so top-left = center - half the size.
    /// </summary>
    private static List<Placement> Placements(List<PxlLayer> frame, string where)
    {
        var result = new List<Placement>();
        foreach (PxlLayer layer in frame)
        {
            if (layer.Image is not ImageRect rect)
            {
                continue;
            }
            if (Math.Abs(layer.ZoomX) != 1 || Math.Abs(layer.ZoomY) != 1)
            {
                throw new InvalidDataException(where + " has a layer scaled by " + Inv(layer.ZoomX) + "," + Inv(layer.ZoomY) + "; only mirroring is supported");
            }
            int angle = QuarterTurnAngle(layer.Rotation, where);
            bool quarter = angle == 90 || angle == 270;
            int w = quarter ? rect.H : rect.W;
            int h = quarter ? rect.W : rect.H;
            int left = (int)Math.Round(layer.X - w / 2.0);
            int top = (int)Math.Round(layer.Y - h / 2.0);
            result.Add(new Placement(rect, left, top, w, h, layer.ZoomX < 0, layer.ZoomY < 0, angle));
        }
        return result;
    }

    /// <summary>
    /// Rotation radians → counterclockwise degrees (ImageOps.Rotate convention). The game's rotR is measured with y up; negating it matches makeMesh(-rotR) for chips (chip-extraction.md 1.2).
    /// Reports an error when not a multiple of 90; the data only has multiples.
    /// </summary>
    private static int QuarterTurnAngle(double rotation, string where)
    {
        double quarters = rotation / (Math.PI / 2);
        double nearest = Math.Round(quarters);
        if (Math.Abs(quarters - nearest) > 1e-6)
        {
            throw new InvalidDataException(where + " has a layer rotated by " + rotation.ToString("R", CultureInfo.InvariantCulture) + " rad, not a multiple of 90 degrees");
        }
        int k = (int)nearest;
        return ((-k * 90) % 360 + 360) % 360;
    }

    /// <summary>
    /// Draws a frame onto the shared canvas and saves the PNG; returns an empty icon when the frame has no image layers.
    /// </summary>
    private static IconImage WriteFrame(PoseLayout layout, int index, Dictionary<int, BgraImage> sheets, string fullPath, string relative)
    {
        List<Placement> placements = layout.Frames[index];
        if (placements.Count == 0)
        {
            return new IconImage(null, 0, 0);
        }
        var canvas = new BgraImage(layout.Width, layout.Height);
        foreach (Placement p in placements)
        {
            Paint(canvas, sheets, p, layout.OriginX, layout.OriginY, index);
        }
        canvas.SavePng(fullPath);
        return new IconImage(relative, layout.Width, layout.Height);
    }

    private static void Paint(BgraImage canvas, Dictionary<int, BgraImage> sheets, Placement p, int originX, int originY, int frame)
    {
        if (!sheets.TryGetValue(p.Rect.Atlas, out BgraImage? sheet) || sheet == null)
        {
            throw new InvalidDataException("frame " + Inv(frame) + " is on atlas " + Inv(p.Rect.Atlas) + ", which has no embedded image");
        }
        if (p.Rect.W <= 0 || p.Rect.H <= 0 || p.Rect.X < 0 || p.Rect.Y < 0 || p.Rect.X + p.Rect.W > sheet.Width || p.Rect.Y + p.Rect.H > sheet.Height)
        {
            throw new InvalidDataException("frame " + Inv(frame) + " image rect is outside its atlas");
        }
        BgraImage piece = ImageOps.Crop(sheet, p.Rect.X, p.Rect.Y, p.Rect.W, p.Rect.H);
        if (p.FlipX)
        {
            piece = ImageOps.FlipHorizontal(piece);
        }
        if (p.FlipY)
        {
            piece = ImageOps.FlipVertical(piece);
        }
        piece = ImageOps.Rotate(piece, p.Angle);

        int left = p.Left + originX;
        int top = p.Top + originY;
        if (piece.Width != p.Width || piece.Height != p.Height || left < 0 || top < 0
            || left + piece.Width > canvas.Width || top + piece.Height > canvas.Height)
        {
            throw new InvalidDataException("frame " + Inv(frame) + " has a layer outside its canvas");
        }
        AlphaOver(canvas, piece, left, top);
    }

    /// <summary>Straight-alpha over compositing (later layers on top of earlier ones).</summary>
    private static void AlphaOver(BgraImage dst, BgraImage src, int dx, int dy)
    {
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                int si = (y * src.Width + x) * 4;
                int sa = src.Pixels[si + 3];
                if (sa == 0)
                {
                    continue;
                }
                int di = ((dy + y) * dst.Width + dx + x) * 4;
                int da = dst.Pixels[di + 3];
                if (sa == 255 || da == 0)
                {
                    Buffer.BlockCopy(src.Pixels, si, dst.Pixels, di, 4);
                    continue;
                }
                double sf = sa / 255.0;
                double df = da / 255.0 * (1 - sf);
                double outAlpha = sf + df;
                for (int c = 0; c < 3; c++)
                {
                    dst.Pixels[di + c] = (byte)Math.Round((src.Pixels[si + c] * sf + dst.Pixels[di + c] * df) / outAlpha);
                }
                dst.Pixels[di + 3] = (byte)Math.Round(outAlpha * 255);
            }
        }
    }

    /// <summary>Decodes each atlas's embedded PNG to BGRA (straight alpha), same pixel layout as BgraImage.</summary>
    private static Dictionary<int, BgraImage> DecodeAtlases(PxlPackage package)
    {
        var sheets = new Dictionary<int, BgraImage>();
        for (int ai = 0; ai < package.Atlases.Count; ai++)
        {
            if (package.Atlases[ai].EmbeddedImage is byte[] png)
            {
                sheets[ai] = DecodeSheet(png);
            }
        }
        return sheets;
    }

    private static BgraImage DecodeSheet(byte[] png)
    {
        using (var stream = new MemoryStream(png))
        using (var raw = new Bitmap(stream))
        using (var argb = raw.Clone(new Rectangle(0, 0, raw.Width, raw.Height), PixelFormat.Format32bppArgb))
        {
            BitmapData data = argb.LockBits(new Rectangle(0, 0, argb.Width, argb.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var image = new BgraImage(argb.Width, argb.Height);
                int rowBytes = argb.Width * 4;
                for (int y = 0; y < argb.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), image.Pixels, y * rowBytes, rowBytes);
                }
                return image;
            }
            finally
            {
                argb.UnlockBits(data);
            }
        }
    }

    /// <summary>
    /// Item table: an item is a block starting with "key rarity price stack {" and ending with "}"; "ICON n" inside the block is the icon index.
    /// Other lines (%ID, _STOCK0=20 and the like) are not items; text after "//" is a comment. Items without an ICON line are not recorded.
    /// </summary>
    private static List<ItemUse> ParseItemTable(string text)
    {
        var result = new List<ItemUse>();
        string? key = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw;
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
            {
                line = line.Substring(0, comment);
            }
            line = line.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (key == null)
            {
                if (line.EndsWith("{", StringComparison.Ordinal) && line[0] != '%' && line[0] != '_')
                {
                    key = Tokens(line)[0];
                }
                continue;
            }
            if (line == "}")
            {
                key = null;
                continue;
            }
            string[] parts = Tokens(line);
            if (parts.Length == 2 && parts[0] == "ICON")
            {
                if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int icon))
                {
                    throw new InvalidDataException("bad ICON line in item '" + key + "': " + line);
                }
                result.Add(new ItemUse(key, icon));
            }
        }
        return result;
    }

    /// <summary>
    /// Item names per language: &lt;folder name&gt;_tx_item.txt in each folder under localization; the line "%ITEM key name" gives the name (everything after the key).
    /// Folder _ holds the game's built-in Japanese and is recorded as ja. Folders without this file (e.g. __AdditionalFonts) are skipped.
    /// A few items (e.g. workbench_capacity) have their %ITEM line in another &lt;folder name&gt;_tx*.txt in the same folder; after _tx_item.txt those are checked in file name order, only filling keys not yet found.
    /// </summary>
    private static SortedDictionary<string, Dictionary<string, string>> ReadItemNames(string localizationDir)
    {
        var result = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (string dir in Directory.GetDirectories(localizationDir))
        {
            string folder = Path.GetFileName(dir);
            string file = Path.Combine(dir, folder + ItemNameFileSuffix);
            if (!File.Exists(file))
            {
                continue;
            }
            string language = folder == "_" ? "ja" : folder;
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            var files = new List<string> { file };
            files.AddRange(Directory.GetFiles(dir, folder + "_tx*.txt")
                .Where(other => !string.Equals(other, file, StringComparison.OrdinalIgnoreCase))
                .OrderBy(other => other, StringComparer.Ordinal));
            // File.ReadAllLines strips the UTF-8 BOM; when a key appears more than once, the first wins.
            foreach (string line in files.SelectMany(path => File.ReadAllLines(path, Encoding.UTF8)))
            {
                if (!line.StartsWith(ItemNamePrefix, StringComparison.Ordinal))
                {
                    continue;
                }
                string rest = line.Substring(ItemNamePrefix.Length);
                int space = rest.IndexOf(' ');
                if (space <= 0)
                {
                    continue;
                }
                string itemKey = rest.Substring(0, space);
                string name = rest.Substring(space + 1).Trim();
                if (name.Length > 0 && !names.ContainsKey(itemKey))
                {
                    names[itemKey] = name;
                }
            }
            result[language] = names;
        }
        return result;
    }

    /// <summary>
    /// Gets a TextAsset's text (UTF-8) by name. resources.assets has no type tree, so GetBaseField cannot be used;
    /// the raw bytes are read in Unity's layout (little-endian): m_Name is an int32 length + bytes, m_Script has the same layout, both padded to 4 bytes.
    /// </summary>
    private static string ReadNamedTextAsset(string assetsPath, string name)
    {
        var manager = new AssetsManager();
        AssetsFile file = manager.LoadAssetsFile(assetsPath, false).file;
        AssetsFileReader reader = file.Reader;
        foreach (AssetFileInfo info in file.GetAssetsOfType(AssetClassID.TextAsset))
        {
            long start = info.GetAbsoluteByteOffset(file);
            reader.Position = start;
            string objectName = Encoding.UTF8.GetString(ReadAlignedBytes(reader, start));
            if (objectName != name)
            {
                continue;
            }
            string text = Encoding.UTF8.GetString(ReadAlignedBytes(reader, start));
            return text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
        }
        throw new InvalidDataException("TextAsset '" + name + "' not found in " + assetsPath);
    }

    private static byte[] ReadAlignedBytes(AssetsFileReader reader, long objectStart)
    {
        byte[] head = reader.ReadBytes(4);
        int length = head[0] | (head[1] << 8) | (head[2] << 16) | (head[3] << 24);
        byte[] bytes = reader.ReadBytes(length);
        long used = reader.Position - objectStart;
        reader.Position += (4 - used % 4) % 4;
        return bytes;
    }

    /// <summary>
    /// Writes icons.json: UTF-8 without BOM. items sorted by index with one entry per index; enhancers in the pose's frame order.
    /// One line per item object, easy to read and diff.
    /// </summary>
    private static void WriteJson(string path, List<IconImage> items, List<ItemUse>[] usedBy,
        SortedDictionary<string, Dictionary<string, string>> names, List<(string Name, IconImage Image)> enhancers)
    {
        using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
        {
            w.Write("{\n  \"format\": " + Inv(FormatVersion) + ",\n  \"items\": [");
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0)
                {
                    w.Write(',');
                }
                w.Write("\n    ");
                WriteItem(w, i, items[i], usedBy[i], names);
            }
            w.Write("\n  ],\n  \"enhancers\": [");
            for (int i = 0; i < enhancers.Count; i++)
            {
                if (i > 0)
                {
                    w.Write(',');
                }
                w.Write("\n    { \"name\": ");
                WriteString(w, enhancers[i].Name);
                w.Write(", \"file\": ");
                WriteFile(w, enhancers[i].Image.Relative);
                w.Write(", \"width\": " + Inv(enhancers[i].Image.Width) + ", \"height\": " + Inv(enhancers[i].Image.Height) + " }");
            }
            w.Write("\n  ]\n}\n");
        }
    }

    private static void WriteItem(TextWriter w, int index, IconImage image, List<ItemUse> uses, SortedDictionary<string, Dictionary<string, string>> names)
    {
        w.Write("{ \"index\": " + Inv(index) + ", \"file\": ");
        WriteFile(w, image.Relative);
        w.Write(", \"width\": " + Inv(image.Width) + ", \"height\": " + Inv(image.Height) + ", \"usedBy\": [");
        for (int i = 0; i < uses.Count; i++)
        {
            if (i > 0)
            {
                w.Write(", ");
            }
            w.Write("{ \"key\": ");
            WriteString(w, uses[i].Key);
            w.Write(", \"names\": ");
            WriteNames(w, names, uses[i].Key);
            w.Write(" }");
        }
        w.Write("] }");
    }

    /// <summary>{ "en": "...", "zh-cn": "..." } with only the languages whose name was found; {} when none.</summary>
    private static void WriteNames(TextWriter w, SortedDictionary<string, Dictionary<string, string>> names, string key)
    {
        w.Write("{");
        bool first = true;
        foreach (KeyValuePair<string, Dictionary<string, string>> lang in names)
        {
            if (!lang.Value.TryGetValue(key, out string? name))
            {
                continue;
            }
            w.Write(first ? " " : ", ");
            first = false;
            WriteString(w, lang.Key);
            w.Write(": ");
            WriteString(w, name);
        }
        w.Write(first ? "}" : " }");
    }

    private static void WriteFile(TextWriter w, string? relative)
    {
        if (relative == null)
        {
            w.Write("null");
        }
        else
        {
            WriteString(w, relative);
        }
    }

    private static void WriteString(TextWriter w, string value)
    {
        w.Write('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    w.Write("\\\"");
                    break;
                case '\\':
                    w.Write("\\\\");
                    break;
                case '\n':
                    w.Write("\\n");
                    break;
                case '\r':
                    w.Write("\\r");
                    break;
                case '\t':
                    w.Write("\\t");
                    break;
                default:
                    if (c < 0x20)
                    {
                        w.Write("\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        w.Write(c);
                    }
                    break;
            }
        }
        w.Write('"');
    }

    /// <summary>The frame name must be usable directly as a file name (enhancer icons are enhancer/&lt;frame name&gt;.png).</summary>
    private static bool IsFileName(string name)
        => name.Length > 0 && name != "." && name != ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static string[] Tokens(string line) => line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

    private static int CountOccurrences(string text, string needle) => text.Split(new[] { needle }, StringSplitOptions.None).Length - 1;

    private static string Inv(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Inv(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
