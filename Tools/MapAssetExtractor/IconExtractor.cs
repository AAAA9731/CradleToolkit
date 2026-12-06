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

/// <summary>icons 模式的计数：写出的 PNG 数（没有图层的图标不算）。</summary>
internal sealed class IconSummary
{
    public int Items { get; set; }

    public int Enhancers { get; set; }
}

/// <summary>
/// 原版图标提取。图标都在 _icons.pxls 里：姿势 itemrow_category 的第一个序列的第 n 帧就是物品图标 n；
/// 姿势 enhancer_icon 的第一个序列按帧名命名插件图标。一帧可以由好几个图像层叠成（物品的 +、四角框等），
/// 所以每帧按图层位置画到画布上。物品表（resources.assets 的 TextAsset "item"）给出每个图标被哪些物品用，
/// 名字来自 localization 下各语言的 _tx_item.txt。输出：item/&lt;编号&gt;.png、enhancer/&lt;帧名&gt;.png 和 icons.json。
/// </summary>
internal static class IconExtractor
{
    private const int FormatVersion = 1;
    private const string ItemPoseTitle = "itemrow_category";
    private const string EnhancerPoseTitle = "enhancer_icon";
    private const string ItemTableAsset = "item";
    private const string ItemNamePrefix = "%ITEM ";
    private const string ItemNameFileSuffix = "_tx_item.txt";

    /// <summary>json 里一个图标的文件信息；没有图层的帧 Relative 为 null，宽高为 0。</summary>
    private readonly record struct IconImage(string? Relative, int Width, int Height);

    /// <summary>物品表里的一行 ICON：物品 Key 用了图标 Icon。</summary>
    private readonly record struct ItemUse(string Key, int Icon);

    /// <summary>一个图像层在序列画布上的位置（左上角，相对原点，像素）和变换：先翻转，再逆时针旋转 Angle 度。</summary>
    private readonly record struct Placement(ImageRect Rect, int Left, int Top, int Width, int Height, bool FlipX, bool FlipY, int Angle);

    /// <summary>
    /// 一个姿势的所有帧共用一块画布，原点对齐，同一姿势的图标互相对得上。Frames[f] 为空表示这一帧没有图像层。
    /// </summary>
    private sealed record PoseLayout(List<Placement>[] Frames, int Width, int Height, int OriginX, int OriginY);

    /// <summary>
    /// 提取到 outputDir（调用方给的 .partial 目录）。任何一项找不到都抛异常，调用方会删掉 .partial，不留半截输出。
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

        // ICON 超出姿势的帧数说明读错了文件或版本不对，直接报错；不能丢掉，否则作者选到的图标会对不上。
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

    /// <summary>icons.json 已存在时（别的进程已经提取完）从里面数出 PNG 数，给 DONE 行用。</summary>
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

    /// <summary>第一个序列。原点和偏移都为 0 时画布的位置才确定（原点在画布中心）；否则报错，不去猜。</summary>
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
    /// 算出所有帧的摆放和共用画布的尺寸。画布至少是序列的尺寸（原点在中心）；图层伸出去的部分把画布扩大到装下。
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
    /// 帧里的图像层（Image 为 null 的层游戏也会丢掉，这里同样忽略）。图层的 x/y 是图像中心，
    /// 已经含了奇数宽高的 0.5 修正（PxlFile.ReadLayer），所以左上角 = 中心 - 宽高的一半。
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
    /// 旋转弧度 → 逆时针角度（ImageOps.Rotate 的约定）。游戏的 rotR 按 y 向上记，取负和 chips 的 makeMesh(-rotR) 一致（chip-extraction.md 1.2）。
    /// 不是 90 的整数倍时报错；数据里只有整数倍。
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
    /// 把一帧画到共用画布上并存 PNG；帧里没有图像层时返回空图标。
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

    /// <summary>直通 alpha 的 over 合成（后画的层盖在前面的层上）。</summary>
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

    /// <summary>每张图集的内嵌 PNG 解码成 BGRA（直通 alpha），和 BgraImage 的像素布局一致。</summary>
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
    /// 物品表：一条物品是 "key 稀有度 价格 堆叠 {" 开头、"}" 结束的块，块里的 "ICON n" 是图标编号。
    /// 其它行（%ID、_STOCK0=20 之类）不是物品；"//" 后面是注释。没有 ICON 行的物品不记。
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
    /// 各语言的物品名：localization 下每个文件夹里的 &lt;文件夹名&gt;_tx_item.txt，行 "%ITEM key 名字" 给出名字（名字是 key 后面的全部文字）。
    /// 文件夹 _ 里是游戏自带的日文，语言名记成 ja。没有这个文件的文件夹（如 __AdditionalFonts）跳过。
    /// 少数物品（如 workbench_capacity）的 %ITEM 行写在同文件夹别的 &lt;文件夹名&gt;_tx*.txt 里，_tx_item.txt 之后按文件名顺序再查这些，只补还没找到的 key。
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
            // File.ReadAllLines 会去掉 UTF-8 BOM；同一个 key 出现多次时取第一次。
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
    /// 按名字取 TextAsset 的文本（UTF-8）。resources.assets 不带 type tree，不能用 GetBaseField，
    /// 所以直接按 Unity 的布局读原始字节（小端）：m_Name 是 int32 长度 + 字节，m_Script 是同样的布局，两者都补齐到 4 字节。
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
    /// 写 icons.json：UTF-8 无 BOM。items 按编号排序、每个编号都有一项；enhancers 按姿势里的帧序。
    /// 每个物品对象一行，方便人读和 diff。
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

    /// <summary>{ "en": "...", "zh-cn": "..." }，只放找到了名字的语言；一个都没有时写 {}。</summary>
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

    /// <summary>帧名要能直接当文件名用（插件图标是 enhancer/&lt;帧名&gt;.png）。</summary>
    private static bool IsFileName(string name)
        => name.Length > 0 && name != "." && name != ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static string[] Tokens(string line) => line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

    private static int CountOccurrences(string text, string needle) => text.Split(new[] { needle }, StringSplitOptions.None).Length - 1;

    private static string Inv(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Inv(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
