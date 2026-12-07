using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CradleToolkit.Tools.MapAssetExtractor;

namespace CradleToolkit.Map.Editor.Elements;

/// <summary>
/// Preview image of a mod element: the layers of <c>PreviewPose</c> (the first pose when not set) in the .pxls that <c>PreviewPxls</c> points to, composed into one bitmap.
/// Textures are looked up next to the .pxls by CradleLoader's naming (PxlsNaming): <c>X.pxls.texture_0.png</c> or <c>X.pxls.bytes.texture_0.png</c>.
/// Returns null when textures are unavailable or parsing fails; the panel draws a color block instead.
/// </summary>
public static class ModElementPreview
{
    /// <summary>Maximum length of the bitmap's longest side (pixels).</summary>
    private const double MaxSide = 256;

    private static readonly Dictionary<string, ImageSource?> Cache = new Dictionary<string, ImageSource?>(StringComparer.Ordinal);

    /// <summary>The two texture namings (PxlsNaming): <c>X.pxls.texture_N.png</c> and <c>X.pxls.bytes.texture_N.png</c>. Shared by LoadTexture and the cache key.</summary>
    private static readonly string[] TextureSuffixes = { ".texture_", ".bytes.texture_" };

    /// <summary>
    /// Resolves a relative path in the project (same as CLResource paths, extension optional) into the absolute .pxls path; null when not found.
    /// Tries the name as is, then with .pxls, then with .pxl.
    /// </summary>
    public static string? ResolvePxls(string projectDirectory, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        try
        {
            string basePath = Path.Combine(projectDirectory, relative!.Trim().Replace('/', Path.DirectorySeparatorChar));
            if (IsPxl(basePath) && File.Exists(basePath)) return basePath;
            foreach (string extension in new[] { ".pxls", ".pxl" })
            {
                string candidate = basePath + extension;
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch (ArgumentException)
        {
            // The path has invalid characters.
        }
        return null;
    }

    /// <summary>
    /// Preview image of an element (frozen). null when kind has no preview path. Results are cached by path, pose and modification time.
    /// Replacing only the texture doesn't change the .pxls time, so the key also includes the latest texture modification time, otherwise the preview stays stale.
    /// </summary>
    public static ImageSource? Load(MapElementKind kind)
    {
        string? path = kind.PreviewPxlsPath;
        if (path == null || !File.Exists(path)) return null;

        string key = path + "|" + (kind.PreviewPose ?? "") + "|" + File.GetLastWriteTimeUtc(path).Ticks.ToString(CultureInfo.InvariantCulture)
            + "|" + NewestTextureTicks(path).ToString(CultureInfo.InvariantCulture);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out ImageSource? cached)) return cached;
        }

        ImageSource? image = Render(path, kind.PreviewPose);
        lock (Cache)
        {
            Cache[key] = image;
        }
        return image;
    }

    /// <summary>
    /// Clears the preview cache. Used by the refresh button: copying textures may keep old modification times, which timestamp comparison can't detect.
    /// </summary>
    public static void ClearCache()
    {
        lock (Cache) Cache.Clear();
    }

    internal static ImageSource? RenderPose(string pxlsPath, string? poseName) => Render(pxlsPath, poseName);

    /// <summary>
    /// The latest modification time (UTC ticks) of the two texture namings LoadTexture accepts; 0 when there are no textures or the folder is unavailable.
    /// </summary>
    private static long NewestTextureTicks(string pxlsPath)
    {
        try
        {
            string directory = Path.GetDirectoryName(pxlsPath) ?? "";
            string name = Path.GetFileName(pxlsPath);
            long newest = 0;
            foreach (string suffix in TextureSuffixes)
            {
                foreach (string file in Directory.GetFiles(directory, name + suffix + "*.png"))
                    newest = Math.Max(newest, File.GetLastWriteTimeUtc(file).Ticks);
            }
            return newest;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            // Invalid path or unreadable folder: treat as no textures; after Render, return null as usual.
            return 0;
        }
    }

    private static bool IsPxl(string path)
        => path.EndsWith(".pxls", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".pxl", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns null when parsing fails, the pose is not found, there are no drawable layers, or textures are missing.</summary>
    private static ImageSource? Render(string pxlsPath, string? poseName)
    {
        try
        {
            PxlPackage package = PxlFile.Parse(File.ReadAllBytes(pxlsPath));
            PxlPose? pose = poseName == null
                ? package.Poses.FirstOrDefault()
                : package.Poses.FirstOrDefault(p => string.Equals(p.Title, poseName, StringComparison.OrdinalIgnoreCase));
            if (pose == null) return null;

            var textures = new Dictionary<int, BitmapSource?>();
            var root = new DrawingGroup();
            RenderOptions.SetBitmapScalingMode(root, BitmapScalingMode.NearestNeighbor);
            // Draw only the first frame: stacking all frames of the pose makes a mess.
            IEnumerable<PxlLayer> firstFrame = pose.Frames.Count > 0 ? pose.Frames[0] : pose.Layers;
            foreach (PxlLayer layer in firstFrame)
            {
                if (layer.Image is not ImageRect rect || layer.IsGroup) continue;
                if (rect.Atlas < 0 || rect.Atlas >= package.Atlases.Count) continue;
                if (!textures.TryGetValue(rect.Atlas, out BitmapSource? texture))
                {
                    texture = LoadTexture(pxlsPath, rect.Atlas);
                    textures[rect.Atlas] = texture;
                }
                if (texture == null) continue;
                AddLayer(root, texture, package.Atlases[rect.Atlas], layer, rect);
            }

            if (root.Children.Count == 0) return null;
            return Flatten(root);
        }
        catch (Exception)
        {
            // Parsing or reading the image failed: the panel draws a color block instead, no error.
            return null;
        }
    }

    /// <summary>A layer's image is cut from the texture by its atlas rectangle, then scaled, flipped and rotated into place centered at (CenterX, CenterY).</summary>
    private static void AddLayer(DrawingGroup root, BitmapSource texture, PxlAtlas atlas, PxlLayer layer, ImageRect rect)
    {
        double scale = atlas.TexWidth > 0 ? texture.PixelWidth / (double)atlas.TexWidth : 1.0;
        int x0 = (int)Math.Round(rect.X * scale);
        int y0 = (int)Math.Round(rect.Y * scale);
        int x1 = (int)Math.Round((rect.X + rect.W) * scale);
        int y1 = (int)Math.Round((rect.Y + rect.H) * scale);
        x0 = Math.Max(0, Math.Min(x0, texture.PixelWidth));
        y0 = Math.Max(0, Math.Min(y0, texture.PixelHeight));
        x1 = Math.Max(x0, Math.Min(x1, texture.PixelWidth));
        y1 = Math.Max(y0, Math.Min(y1, texture.PixelHeight));
        if (x1 == x0 || y1 == y0) return;

        var piece = new CroppedBitmap(texture, new Int32Rect(x0, y0, x1 - x0, y1 - y0));
        double cx = layer.CenterX;
        double cy = layer.CenterY;
        double w = rect.W;
        double h = rect.H;

        var transform = new TransformGroup();
        transform.Children.Add(new ScaleTransform(layer.ZoomX, layer.ZoomY, cx, cy));
        // The game's angle is -rot (radians to degrees); positive WPF angles are clockwise. Whether the direction matches is still to be checked in VS.
        transform.Children.Add(new RotateTransform(-layer.Rotation * 180.0 / Math.PI, cx, cy));

        var group = new DrawingGroup { Transform = transform };
        group.Children.Add(new ImageDrawing(piece, new Rect(cx - w / 2, cy - h / 2, w, h)));
        root.Children.Add(group);
    }

    /// <summary>Draws all layers onto one bitmap: computes the bounding box first and scales down proportionally when it exceeds MaxSide.</summary>
    private static ImageSource? Flatten(DrawingGroup root)
    {
        Rect bounds = root.Bounds;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return null;

        double scale = Math.Min(1.0, MaxSide / Math.Max(bounds.Width, bounds.Height));
        int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale));
        int height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));

        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(scale, scale));
            context.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
            context.DrawDrawing(root);
            context.Pop();
            context.Pop();
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Texture: <c>X.pxls.texture_N.png</c> or <c>X.pxls.bytes.texture_N.png</c> (the two PxlsNaming spellings).</summary>
    private static BitmapSource? LoadTexture(string pxlsPath, int atlasIndex)
    {
        foreach (string suffix in TextureSuffixes)
        {
            string candidate = pxlsPath + suffix + atlasIndex.ToString(CultureInfo.InvariantCulture) + ".png";
            if (!File.Exists(candidate)) continue;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(candidate);
            image.EndInit();
            image.Freeze();
            return image;
        }
        return null;
    }
}
