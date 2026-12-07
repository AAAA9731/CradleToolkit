using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>
/// Non-premultiplied BGRA pixel buffer, top-left origin, row stride Width*4. Same memory layout as Format32bppArgb;
/// rows are copied into a Bitmap when saving PNG, with alpha kept straight.
/// </summary>
internal sealed class BgraImage
{
    public BgraImage(int width, int height)
        : this(width, height, new byte[checked(width * height * 4)])
    {
    }

    public BgraImage(int width, int height, byte[] pixels)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public byte[] Pixels { get; }

    public void SavePng(string path)
    {
        if (Width <= 0 || Height <= 0)
        {
            throw new InvalidOperationException("empty image cannot be saved: " + path);
        }
        using (var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
        {
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = Width * 4;
                for (int y = 0; y < Height; y++)
                {
                    Marshal.Copy(Pixels, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            bitmap.Save(path, ImageFormat.Png);
        }
    }
}

/// <summary>Image transforms; pixel selection matches PIL (crop / transpose / resize NEAREST / rotate expand).</summary>
internal static class ImageOps
{
    /// <summary>Rectangular crop; areas outside the source are fully transparent.</summary>
    public static BgraImage Crop(BgraImage src, int x, int y, int w, int h)
    {
        var dst = new BgraImage(w, h);
        int x0 = Math.Max(0, x);
        int x1 = Math.Min(src.Width, x + w);
        if (x1 <= x0)
        {
            return dst;
        }
        for (int dy = 0; dy < h; dy++)
        {
            int sy = y + dy;
            if (sy < 0 || sy >= src.Height)
            {
                continue;
            }
            Buffer.BlockCopy(src.Pixels, (sy * src.Width + x0) * 4, dst.Pixels, (dy * w + (x0 - x)) * 4, (x1 - x0) * 4);
        }
        return dst;
    }

    public static BgraImage FlipHorizontal(BgraImage src)
    {
        var dst = new BgraImage(src.Width, src.Height);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                CopyPixel(src, x, y, dst, src.Width - 1 - x, y);
            }
        }
        return dst;
    }

    public static BgraImage FlipVertical(BgraImage src)
    {
        var dst = new BgraImage(src.Width, src.Height);
        int rowBytes = src.Width * 4;
        for (int y = 0; y < src.Height; y++)
        {
            Buffer.BlockCopy(src.Pixels, y * rowBytes, dst.Pixels, (src.Height - 1 - y) * rowBytes, rowBytes);
        }
        return dst;
    }

    /// <summary>Nearest-neighbor scaling; indices computed in NearestIndices.</summary>
    public static BgraImage ResizeNearest(BgraImage src, int w, int h)
    {
        var dst = new BgraImage(w, h);
        if (src.Width == 0 || src.Height == 0)
        {
            return dst;
        }
        int[] xs = NearestIndices(src.Width, w);
        int[] ys = NearestIndices(src.Height, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                CopyPixel(src, xs[x], ys[y], dst, x, y);
            }
        }
        return dst;
    }

    /// <summary>
    /// Nearest-neighbor sample indices, pixel-identical to Pillow resize(NEAREST): positions start at scale/2, add scale per cell, then floor.
    /// Cannot be computed as (i+0.5)*scale directly: floating-point error makes a few edge cells pick the neighboring source pixel.
    /// </summary>
    private static int[] NearestIndices(int srcSize, int dstSize)
    {
        double scale = (double)srcSize / dstSize;
        var result = new int[dstSize];
        double pos = scale * 0.5;
        for (int i = 0; i < dstSize; i++)
        {
            result[i] = Math.Min((int)pos, srcSize - 1);
            pos += scale;
        }
        return result;
    }

    /// <summary>Rotates counterclockwise by angleDeg degrees (PIL convention, expand=True, nearest neighbor). Multiples of 90 use integer mapping.</summary>
    public static BgraImage Rotate(BgraImage src, int angleDeg)
    {
        int a = ((angleDeg % 360) + 360) % 360;
        switch (a)
        {
            case 0:
                return src;
            case 90:
                return RotateQuarter(src, counterClockwise: true);
            case 270:
                return RotateQuarter(src, counterClockwise: false);
            case 180:
            {
                var dst = new BgraImage(src.Width, src.Height);
                for (int y = 0; y < src.Height; y++)
                {
                    for (int x = 0; x < src.Width; x++)
                    {
                        CopyPixel(src, x, y, dst, src.Width - 1 - x, src.Height - 1 - y);
                    }
                }
                return dst;
            }
            default:
                return RotateArbitrary(src, a);
        }
    }

    private static BgraImage RotateQuarter(BgraImage src, bool counterClockwise)
    {
        int w = src.Width;
        int h = src.Height;
        var dst = new BgraImage(h, w);
        for (int oy = 0; oy < w; oy++)
        {
            for (int ox = 0; ox < h; ox++)
            {
                if (counterClockwise)
                {
                    CopyPixel(src, w - 1 - oy, ox, dst, ox, oy);
                }
                else
                {
                    CopyPixel(src, oy, h - 1 - ox, dst, ox, oy);
                }
            }
        }
        return dst;
    }

    private static BgraImage RotateArbitrary(BgraImage src, int angleDeg)
    {
        double rad = angleDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        double hw = src.Width / 2.0;
        double hh = src.Height / 2.0;
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        foreach (double cx in new[] { -hw, hw })
        {
            foreach (double cy in new[] { -hh, hh })
            {
                double rx = cx * cos + cy * sin;
                double ry = -cx * sin + cy * cos;
                minX = Math.Min(minX, rx);
                maxX = Math.Max(maxX, rx);
                minY = Math.Min(minY, ry);
                maxY = Math.Max(maxY, ry);
            }
        }
        int dw = (int)Math.Ceiling(maxX - minX);
        int dh = (int)Math.Ceiling(maxY - minY);
        var dst = new BgraImage(dw, dh);
        double dcx = dw / 2.0;
        double dcy = dh / 2.0;
        for (int oy = 0; oy < dh; oy++)
        {
            double py = oy + 0.5 - dcy;
            for (int ox = 0; ox < dw; ox++)
            {
                double px = ox + 0.5 - dcx;
                double vx = px * cos - py * sin;
                double vy = px * sin + py * cos;
                int sx = (int)Math.Floor(src.Width / 2.0 + vx);
                int sy = (int)Math.Floor(src.Height / 2.0 + vy);
                if (sx >= 0 && sx < src.Width && sy >= 0 && sy < src.Height)
                {
                    CopyPixel(src, sx, sy, dst, ox, oy);
                }
            }
        }
        return dst;
    }

    private static void CopyPixel(BgraImage src, int sx, int sy, BgraImage dst, int dx, int dy)
    {
        int si = (sy * src.Width + sx) * 4;
        int di = (dy * dst.Width + dx) * 4;
        byte[] s = src.Pixels;
        byte[] d = dst.Pixels;
        d[di] = s[si];
        d[di + 1] = s[si + 1];
        d[di + 2] = s[si + 2];
        d[di + 3] = s[si + 3];
    }
}
