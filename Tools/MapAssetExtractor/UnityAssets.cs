using System;
using System.IO;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>
/// Reads TextAssets (PXLS bytes) and Texture2Ds (atlas textures) from the MapChips bundle (UnityFS bundle).
/// The bundle has a type tree, so no class database is needed.
/// </summary>
internal static class UnityAssets
{
    private const int TextureFormatDxt5 = 12;
    private const int TextureFormatBc7 = 25;

    private static readonly BcDecoder Decoder = new BcDecoder();

    public static byte[] ReadTextAsset(string bundlePath)
    {
        var manager = new AssetsManager();
        BundleFileInstance bundle = manager.LoadBundleFile(bundlePath, true);
        AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
        foreach (AssetFileInfo info in file.file.GetAssetsOfType(AssetClassID.TextAsset))
        {
            AssetTypeValueField field = manager.GetBaseField(file, info);
            return field["m_Script"].AsByteArray;
        }
        throw new InvalidDataException("no TextAsset in " + bundlePath);
    }

    /// <summary>Returns a BGRA image with top-left origin (Unity's row order flipped).</summary>
    public static BgraImage ReadTexture2D(string bundlePath)
    {
        var manager = new AssetsManager();
        BundleFileInstance bundle = manager.LoadBundleFile(bundlePath, true);
        AssetsFileInstance file = manager.LoadAssetsFileFromBundle(bundle, 0, false);
        foreach (AssetFileInfo info in file.file.GetAssetsOfType(AssetClassID.Texture2D))
        {
            AssetTypeValueField tex = manager.GetBaseField(file, info);
            int width = tex["m_Width"].AsInt;
            int height = tex["m_Height"].AsInt;
            int format = tex["m_TextureFormat"].AsInt;
            byte[] data = ReadTextureData(bundle, tex);
            return Decode(data, width, height, format);
        }
        throw new InvalidDataException("no Texture2D in " + bundlePath);
    }

    /// <summary>Uses the inline m_PictureData when m_StreamData.size is 0, otherwise reads from the .resS entry in the bundle.</summary>
    private static byte[] ReadTextureData(BundleFileInstance bundle, AssetTypeValueField tex)
    {
        AssetTypeValueField stream = tex["m_StreamData"];
        uint size = stream["size"].AsUInt;
        if (size == 0)
        {
            return tex["m_PictureData"].AsByteArray;
        }

        string path = stream["path"].AsString;
        ulong offset = stream["offset"].AsULong;
        string entry = path.Substring(path.LastIndexOf('/') + 1);
        int index = bundle.file.GetFileIndex(entry);
        if (index < 0)
        {
            throw new InvalidDataException("stream entry not found: " + path);
        }
        bundle.file.GetFileRange(index, out long rangeOffset, out long rangeLength);
        if ((long)offset + size > rangeLength)
        {
            throw new InvalidDataException("stream range out of bounds: " + path);
        }
        bundle.file.DataReader.Position = rangeOffset + (long)offset;
        return bundle.file.DataReader.ReadBytes((int)size);
    }

    private static BgraImage Decode(byte[] data, int width, int height, int format)
    {
        CompressionFormat compression;
        switch (format)
        {
            case TextureFormatBc7:
                compression = CompressionFormat.Bc7;
                break;
            case TextureFormatDxt5:
                compression = CompressionFormat.Bc3;
                break;
            default:
                throw new NotSupportedException("texture format " + format + " is not supported");
        }

        ColorRgba32[] colors = Decoder.DecodeRaw(data, width, height, compression);
        var image = new BgraImage(width, height);
        byte[] pixels = image.Pixels;
        for (int y = 0; y < height; y++)
        {
            int srcRow = height - 1 - y;
            for (int x = 0; x < width; x++)
            {
                ColorRgba32 c = colors[srcRow * width + x];
                int di = (y * width + x) * 4;
                pixels[di] = c.b;
                pixels[di + 1] = c.g;
                pixels[di + 2] = c.r;
                pixels[di + 3] = c.a;
            }
        }
        return image;
    }
}
