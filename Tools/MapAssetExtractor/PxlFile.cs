using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>图集里一张图像的矩形（已去掉 margin，左上原点）。</summary>
internal readonly record struct ImageRect(int Atlas, int X, int Y, int W, int H);

internal sealed class PxlAtlas
{
    /// <summary>0 为普通图集，负值为空图集。</summary>
    public int ImgType { get; set; }

    public int Margin { get; set; }

    /// <summary>仅 flags&amp;1 时有值：贴图的“输入尺寸”。</summary>
    public int TexWidth { get; set; } = -1;

    /// <summary>flags&amp;1 为 0 时内嵌的整张 PNG 字节（图标包的图集）；贴图在外部文件时为 null。</summary>
    public byte[]? EmbeddedImage { get; set; }

    public Dictionary<(uint Id, double Key), (int X, int Y, int W, int H)> Uvs { get; } = new();
}

internal sealed class PxlLayer
{
    public PxlLayer(string name, bool isGroup)
    {
        Name = name;
        IsGroup = isGroup;
    }

    public string Name { get; }

    public bool IsGroup { get; }

    /// <summary>分组层：紧邻其前的子层数。</summary>
    public int Contain { get; set; }

    /// <summary>图像在图集中的矩形；图像不在任何普通图集中时为 null。</summary>
    public ImageRect? Image { get; set; }

    /// <summary>读入时已加上奇数宽高的 0.5 修正（PxlLayer.readFromBytes）。</summary>
    public double X { get; set; }

    public double Y { get; set; }

    public double ZoomX { get; set; } = 1;

    public double ZoomY { get; set; } = 1;

    public double Rotation { get; set; }

    /// <summary>位于 stamp_ 前缀分组之下；游戏不把它当图块。</summary>
    public bool InStampGroup { get; set; }

    /// <summary>PxlLayer.isTransformed。</summary>
    public bool IsTransformed => Rotation != 0 || ZoomX != 1 || ZoomY != 1;

    /// <summary>PxlLayer.rot_center_x：未变换层用图像左上角的整数格加半宽，变换层用 x。</summary>
    public double CenterX
    {
        get
        {
            if (IsTransformed)
            {
                return X;
            }
            int w = Image!.Value.W;
            return Math.Floor(X) - w / 2 + w * 0.5;
        }
    }

    public double CenterY
    {
        get
        {
            if (IsTransformed)
            {
                return Y;
            }
            int h = Image!.Value.H;
            return Math.Floor(Y) - h / 2 + h * 0.5;
        }
    }
}

/// <summary>序列头：画布尺寸、原点（bodyx/bodyy）、偏移（shiftx/shifty）和帧数。</summary>
internal readonly record struct PxlSequence(int Width, int Height, int BodyX, int BodyY, int ShiftX, int ShiftY, int FrameCount);

internal sealed class PxlPose
{
    public PxlPose(string title)
    {
        Title = title;
    }

    /// <summary>姿势名；芯片目录为 Title + "/"。</summary>
    public string Title { get; }

    /// <summary>所有 aim/帧的图层，按文件顺序。</summary>
    public List<PxlLayer> Layers { get; } = new();

    /// <summary>每一帧的图层，按文件顺序（第一个 aim 的帧在前）。只画一帧时取 <c>Frames[0]</c>。</summary>
    public List<List<PxlLayer>> Frames { get; } = new();

    /// <summary>每一帧的帧名，与 Frames 一一对应（帧头里的 str16）。</summary>
    public List<string> FrameNames { get; } = new();

    /// <summary>每个序列（aim）的头，按文件顺序；第一个序列的帧就是 Frames 开头的 Sequences[0].FrameCount 帧。</summary>
    public List<PxlSequence> Sequences { get; } = new();
}

internal sealed class PxlPackage
{
    public List<PxlAtlas> Atlases { get; } = new();

    public List<PxlPose> Poses { get; } = new();
}

/// <summary>PXLS 解析（只取姿势、图层与图集矩形；PxlsImgAtlas / PxlPose / PxlSequence 的字段布局）。</summary>
internal static class PxlFile
{
    private const uint Magic = 0x7741A8FF;

    public static PxlPackage Parse(byte[] raw)
    {
        var r = new BigEndianReader(raw);
        if (raw.Length < 8 || r.U32() != Magic || Encoding.ASCII.GetString(raw, 4, 4) != "PXLS")
        {
            throw new InvalidDataException("not a PXLS file");
        }
        r.Position = 8;

        var package = new PxlPackage();
        var images = new Dictionary<(uint Id, double Key), ImageRect>();
        while (raw.Length - r.Position > 14)
        {
            string section = Encoding.ASCII.GetString(raw, r.Position, 14);
            r.Position += 14;
            switch (section)
            {
                case "%PACK_SECTION%":
                    ReadPack(r.Sub(), package, images);
                    break;
                case "%POSE_SECTION%":
                {
                    BigEndianReader s = r.Sub();
                    int count = (int)s.U32();
                    for (int i = 0; i < count; i++)
                    {
                        package.Poses.Add(ReadPose(s, images));
                    }
                    break;
                }
                case "%PTCL_SECTION%":
                    r.Sub();
                    break;
                case "%IMGS_SECTION%":
                case "%IMGV_SECTION%":
                    throw new NotSupportedException(section + " is not used by map chips");
                default:
                    return package;
            }
        }
        return package;
    }

    private static void ReadPack(BigEndianReader s, PxlPackage package, Dictionary<(uint Id, double Key), ImageRect> images)
    {
        int count = (int)s.U32();
        for (int n = 0; n < count; n++)
        {
            var atlas = new PxlAtlas();
            atlas.ImgType = s.U8() - 22;
            if (atlas.ImgType < 0)
            {
                package.Atlases.Add(atlas);
                continue;
            }
            int flags = s.U8();
            atlas.Margin = s.U8();
            int uvCount = (int)s.U32();
            for (int i = 0; i < uvCount; i++)
            {
                uint id1 = s.U32();
                double id2 = s.F64();
                int x = (int)s.U32();
                int y = (int)s.U32();
                int w = (int)s.U32();
                int h = (int)s.U32();
                atlas.Uvs[(id1, id2)] = (x, y, w, h);
            }
            if ((flags & 1) != 0)
            {
                atlas.TexWidth = (int)s.U32();
                s.U32();
            }
            else
            {
                // 图标包把整张 PNG 内嵌在这里，留给调用方解码；图块包的贴图是外部文件（flags&1），走不到这里。
                int len = (int)s.U32();
                atlas.EmbeddedImage = s.Bytes(len);
            }
            package.Atlases.Add(atlas);
        }

        for (int ai = 0; ai < package.Atlases.Count; ai++)
        {
            PxlAtlas atlas = package.Atlases[ai];
            if (atlas.ImgType != 0)
            {
                continue;
            }
            int m = atlas.Margin;
            foreach (var kv in atlas.Uvs)
            {
                (int x, int y, int w, int h) = kv.Value;
                images[kv.Key] = new ImageRect(ai, x + m, y + m, w - 2 * m, h - 2 * m);
            }
        }
    }

    private static PxlPose ReadPose(BigEndianReader s, Dictionary<(uint Id, double Key), ImageRect> images)
    {
        BigEndianReader h = s.Sub();
        h.U8();
        h.U8();
        h.U8();
        string title = h.Str16();
        h.U16();
        h.U16();
        h.U16();
        h.Str16();
        int aliasCount = h.U16();
        for (int i = 0; i < aliasCount; i++)
        {
            h.Str16();
        }

        var pose = new PxlPose(title);
        while (true)
        {
            int aimTag = s.U8();
            if (aimTag == 0)
            {
                break;
            }
            BigEndianReader sequence = s.Sub();
            sequence.U8();
            int width = sequence.U16();
            int height = sequence.U16();
            int bodyX = sequence.I16();
            int bodyY = sequence.I16();
            int shiftX = sequence.I16();
            int shiftY = sequence.I16();
            sequence.I16();
            int sndCount = sequence.U16();
            for (int i = 0; i < sndCount; i++)
            {
                sequence.Str16();
            }

            int frameCount = s.U16();
            pose.Sequences.Add(new PxlSequence(width, height, bodyX, bodyY, shiftX, shiftY, frameCount));
            for (int f = 0; f < frameCount; f++)
            {
                BigEndianReader frame = s.Sub();
                frame.U8();
                frame.I16();
                pose.FrameNames.Add(frame.Str16());
                int layerCount = s.I16();
                var frameLayers = new List<PxlLayer>(layerCount);
                for (int i = 0; i < layerCount; i++)
                {
                    frameLayers.Add(ReadLayer(s, images));
                }
                MarkGroupChildren(frameLayers);
                pose.Layers.AddRange(frameLayers);
                pose.Frames.Add(frameLayers);
            }
        }
        return pose;
    }

    private static PxlLayer ReadLayer(BigEndianReader s, Dictionary<(uint Id, double Key), ImageRect> images)
    {
        uint id1 = s.U32();
        double id2 = s.F64();
        int type = s.U8();
        string name = s.Str16();
        s.I16();
        var layer = new PxlLayer(name, (type & 8) != 0);
        if (layer.IsGroup)
        {
            layer.Contain = (int)s.U32();
            return layer;
        }

        double x = s.I16() / 10.0;
        double y = s.I16() / 10.0;
        double zoomX = s.F64();
        double zoomY = s.F64();
        double rotation = s.F64();
        s.U16();
        s.U32();
        s.U8();
        s.U8();

        if (images.TryGetValue((id1, id2), out ImageRect rect))
        {
            layer.Image = rect;
            if (rotation == 0)
            {
                if (rect.W % 2 == 1)
                {
                    x += 0.5;
                }
                if (rect.H % 2 == 1)
                {
                    y += 0.5;
                }
            }
        }
        layer.X = x;
        layer.Y = y;
        layer.ZoomX = zoomX;
        layer.ZoomY = zoomY;
        layer.Rotation = rotation;
        return layer;
    }

    /// <summary>
    /// 分组层的子层是它之前紧邻的 Contain 个图层；嵌套分组的子层只计一次（PxlGroupContainer.fineLinks）。
    /// </summary>
    private static void MarkGroupChildren(List<PxlLayer> layers)
    {
        var whole = new Dictionary<int, int>();
        for (int i = 0; i < layers.Count; i++)
        {
            PxlLayer group = layers[i];
            if (!group.IsGroup)
            {
                continue;
            }
            int n = Math.Min(i, group.Contain);
            int j = i - 1;
            int total = 0;
            while (n > 0 && j >= 0)
            {
                PxlLayer child = layers[j];
                if (group.Name.StartsWith("stamp_", StringComparison.Ordinal))
                {
                    child.InStampGroup = true;
                }
                total++;
                if (child.IsGroup)
                {
                    total += whole[j];
                    j -= whole[j];
                }
                j--;
                n--;
            }
            whole[i] = total;
        }
    }
}
