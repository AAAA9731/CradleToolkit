using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>Rectangle of an image in the atlas (margin removed, top-left origin).</summary>
internal readonly record struct ImageRect(int Atlas, int X, int Y, int W, int H);

internal sealed class PxlAtlas
{
    /// <summary>0 for a normal atlas, negative for an empty atlas.</summary>
    public int ImgType { get; set; }

    public int Margin { get; set; }

    /// <summary>Set only when flags&amp;1: the texture's "input size".</summary>
    public int TexWidth { get; set; } = -1;

    /// <summary>Bytes of the whole embedded PNG when flags&amp;1 is 0 (icon package atlases); null when the texture is in an external file.</summary>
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

    /// <summary>Group layer: number of child layers directly before it.</summary>
    public int Contain { get; set; }

    /// <summary>The image's rectangle in the atlas; null when the image is in no normal atlas.</summary>
    public ImageRect? Image { get; set; }

    /// <summary>Includes the 0.5 correction for odd widths/heights when read (PxlLayer.readFromBytes).</summary>
    public double X { get; set; }

    public double Y { get; set; }

    public double ZoomX { get; set; } = 1;

    public double ZoomY { get; set; } = 1;

    public double Rotation { get; set; }

    /// <summary>Under a group with the stamp_ prefix; the game does not treat it as a chip.</summary>
    public bool InStampGroup { get; set; }

    /// <summary>PxlLayer.isTransformed.</summary>
    public bool IsTransformed => Rotation != 0 || ZoomX != 1 || ZoomY != 1;

    /// <summary>PxlLayer.rot_center_x: untransformed layers use the image's top-left integer cell plus half the width; transformed layers use x.</summary>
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

/// <summary>Sequence header: canvas size, origin (bodyx/bodyy), offset (shiftx/shifty) and frame count.</summary>
internal readonly record struct PxlSequence(int Width, int Height, int BodyX, int BodyY, int ShiftX, int ShiftY, int FrameCount);

internal sealed class PxlPose
{
    public PxlPose(string title)
    {
        Title = title;
    }

    /// <summary>Pose name; the chip folder is Title + "/".</summary>
    public string Title { get; }

    /// <summary>Layers of all aims/frames, in file order.</summary>
    public List<PxlLayer> Layers { get; } = new();

    /// <summary>Layers of each frame, in file order (frames of the first aim first). Use <c>Frames[0]</c> to draw only one frame.</summary>
    public List<List<PxlLayer>> Frames { get; } = new();

    /// <summary>Name of each frame, matching Frames one to one (str16 in the frame header).</summary>
    public List<string> FrameNames { get; } = new();

    /// <summary>Header of each sequence (aim), in file order; the frames of the first sequence are the first Sequences[0].FrameCount frames of Frames.</summary>
    public List<PxlSequence> Sequences { get; } = new();
}

internal sealed class PxlPackage
{
    public List<PxlAtlas> Atlases { get; } = new();

    public List<PxlPose> Poses { get; } = new();
}

/// <summary>PXLS parsing (only poses, layers and atlas rectangles; field layouts of PxlsImgAtlas / PxlPose / PxlSequence).</summary>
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
                // Icon packages embed the whole PNG here for the caller to decode; chip package textures are external files (flags&1) and never get here.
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
    /// A group layer's children are the Contain layers directly before it; children of nested groups count only once (PxlGroupContainer.fineLinks).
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
