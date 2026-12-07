using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CradleToolkit.Map.Assets;

/// <summary>Lazily loaded cache of chip images. Returned images are frozen and usable across threads.</summary>
public sealed class MapChipImages
{
    private readonly object _gate = new object();
    private readonly Dictionary<string, BitmapSource?> _cache = new Dictionary<string, BitmapSource?>(StringComparer.OrdinalIgnoreCase);

    public MapChipImages(MapChipCatalog catalog)
    {
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    public MapChipCatalog Catalog { get; }

    /// <summary>Gets the main image; null when loading fails (one warning per path).</summary>
    public ImageSource? Get(MapChipInfo chip)
        => chip == null ? null : Load(chip.Png);

    /// <summary>Gets an extra layer image; null when loading fails.</summary>
    public ImageSource? GetExtra(MapChipExtra extra)
        => extra == null ? null : Load(extra.Png);

    private ImageSource? Load(string path)
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(path, out BitmapSource? cached)) return cached;

            BitmapSource? bitmap = null;
            try
            {
                bitmap = Decode(path);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("MapChipImages: cannot load " + path + ": " + ex.Message);
            }
            _cache.Add(path, bitmap);
            return bitmap;
        }
    }

    private static BitmapSource Decode(string path)
    {
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }
}
