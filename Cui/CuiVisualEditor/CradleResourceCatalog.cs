using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CradleToolkit.Res;
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// Image resources a CUI <c>Image</c> can reference: <c>MImage</c> static fields with <c>[CLResource]</c> in static classes with <c>[CLResourceFolder]</c> in the project.
    /// <para>
    /// <see cref="Reference"/> is stored in the <c>.cui</c> and written out unchanged by generated code (with <c>global::</c>). At runtime CradleLoader.Res's <c>AutoBindScanner</c>
    /// has already filled the image into this field, and CUI reads it and hands it to <c>DsnDataImg.MI</c>.
    /// </para>
    /// </summary>
    public sealed class CradleImageResource
    {
        private bool _thumbnailLoaded;
        private ImageSource _thumbnail;
        private bool _fullImageLoaded;
        private BitmapSource _fullImage;

        /// <summary>C# field reference, such as <c>MyMod.Res.testImage</c> (<c>Res.testImage</c> without a namespace).</summary>
        public string Reference { get; }

        /// <summary>Short name shown in the dropdown, such as <c>Res.testImage</c> (namespace removed).</summary>
        public string DisplayName { get; }

        /// <summary>Folder written in <c>[CLResourceFolder]</c> (relative to the dll folder; the editor looks under the project folder).</summary>
        public string Folder { get; }

        /// <summary>Relative mount path written in <c>[CLResource]</c> (usually without extension).</summary>
        public string ResourcePath { get; }

        /// <summary>Absolute path of the image file found on disk; null when not found (the reference still works, just without a preview).</summary>
        public string FilePath { get; }

        /// <summary>Subtitle in the dropdown: <c>folder/path</c>, plus a note when the file is not found.</summary>
        public string Detail { get; }

        private readonly string _searchText;

        internal CradleImageResource(string reference, string displayName, string folder, string resourcePath, string filePath)
        {
            Reference = reference;
            DisplayName = displayName;
            Folder = folder ?? "";
            ResourcePath = resourcePath ?? "";
            FilePath = filePath;

            // The attribute accepts both "sub\inner" and "sub/inner"; display normalizes to '/'.
            string displayPath = ResourcePath.Replace('\\', '/');
            string mountPath = string.IsNullOrEmpty(Folder)
                ? displayPath
                : Folder.Replace('\\', '/').TrimEnd('/') + "/" + displayPath;
            Detail = filePath == null ? mountPath + Strings.Cui_FileNotFound : mountPath;
            _searchText = (reference + " " + mountPath).ToLowerInvariant();
        }

        /// <summary>Small image for the dropdown (decoded at 32px); null when the file does not exist or fails to decode.</summary>
        public ImageSource Thumbnail
        {
            get
            {
                if (!_thumbnailLoaded)
                {
                    _thumbnailLoaded = true;
                    _thumbnail = Load(32);
                }
                return _thumbnail;
            }
        }

        /// <summary>Full-size image for the preview (<see cref="BitmapSource"/>; cropping by Uv needs <see cref="CroppedBitmap"/>); null when the file does not exist or fails to decode.</summary>
        public BitmapSource FullImage
        {
            get
            {
                if (!_fullImageLoaded)
                {
                    _fullImageLoaded = true;
                    _fullImage = Load(0);
                }
                return _fullImage;
            }
        }

        /// <summary>Search: every word must appear in the field reference or mount path (in any order); with no words, everything matches.</summary>
        public bool Matches(string[] terms)
        {
            if (terms == null)
            {
                return true;
            }

            foreach (string term in terms)
            {
                if (_searchText.IndexOf(term, StringComparison.Ordinal) < 0)
                {
                    return false;
                }
            }
            return true;
        }

        // OnLoad: release the file once decoded so project images are not locked; after Freeze it can be used across threads and cached long-term.
        private BitmapSource Load(int decodePixelWidth)
        {
            if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath))
            {
                return null;
            }

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.UriSource = new Uri(FilePath, UriKind.Absolute);
                if (decodePixelWidth > 0)
                {
                    bitmap.DecodePixelWidth = decodePixelWidth;
                }
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                // A broken or unsupported image (such as a 0-byte placeholder) has no preview, but the reference still works.
                return null;
            }
        }
    }

    /// <summary>
    /// Image resource list for the project (for the editor): scans all <c>.cs</c> files in the project of the <c>.cui</c> for fields like <see cref="CradleImageResource"/>,
    /// for the Image resource dropdown and the preview.
    /// <para>
    /// Uses text scanning, not Roslyn: finding attributes and fields does not justify packing Microsoft.CodeAnalysis into the VSIX. A parse failure only loses the preview and does not affect editing.
    /// At runtime <c>AutoBindScanner</c> fills images into the fields; finding the folder here only affects the preview.
    /// </para>
    /// </summary>
    internal sealed class CradleResourceCatalog
    {
        // Cached per project root: editors of the same project share one scan result and one watcher, kept until VS closes.
        private static readonly Dictionary<string, CradleResourceCatalog> Cache =
            new Dictionary<string, CradleResourceCatalog>(StringComparer.OrdinalIgnoreCase);

        private static readonly CradleResourceCatalog EmptyCatalog = new CradleResourceCatalog(null);

        // Same order as the runtime ResourceKindExtensions.TextureExtensions, so when a png and jpg with the same name both exist, the preview and the game use the same one.
        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };

        private readonly string _rootDir;
        private readonly object _gate = new object();
        private List<CradleImageResource> _images;
        private Dictionary<string, CradleImageResource> _byReference;
        private string[] _directoryCache;
        private FileSystemWatcher _watcher;

        /// <summary>Raised when scan results become stale (a <c>.cs</c> or image in the project was added, deleted or changed), on a thread-pool thread.</summary>
        public event EventHandler Changed;

        private CradleResourceCatalog(string rootDir)
        {
            _rootDir = rootDir;
        }

        /// <summary>Resource list for the project of the <c>.cui</c>; returns an empty list when the path is empty or no project folder is found.</summary>
        public static CradleResourceCatalog ForCuiFile(string cuiFilePath)
        {
            string root = CuiProjectLocator.ResolveProjectDir(cuiFilePath);
            if (string.IsNullOrEmpty(root))
            {
                return EmptyCatalog;
            }

            lock (Cache)
            {
                if (!Cache.TryGetValue(root, out CradleResourceCatalog catalog))
                {
                    catalog = new CradleResourceCatalog(root);
                    Cache[root] = catalog;
                }
                return catalog;
            }
        }

        /// <summary>All image resources sorted by <see cref="CradleImageResource.DisplayName"/>.</summary>
        public IReadOnlyList<CradleImageResource> Images => EnsureScanned().Images;

        /// <summary>Finds an entry by field reference (the string stored in the <c>.cui</c>). Returns false when not found (field renamed or deleted); the caller shows it without clearing the value.</summary>
        public bool TryGet(string reference, out CradleImageResource resource)
        {
            resource = null;
            if (string.IsNullOrEmpty(reference))
            {
                return false;
            }

            return EnsureScanned().ByReference.TryGetValue(reference, out resource);
        }

        private (IReadOnlyList<CradleImageResource> Images, Dictionary<string, CradleImageResource> ByReference) EnsureScanned()
        {
            lock (_gate)
            {
                if (_images == null)
                {
                    _images = _rootDir == null ? new List<CradleImageResource>() : Scan();
                    _byReference = new Dictionary<string, CradleImageResource>(StringComparer.Ordinal);
                    foreach (CradleImageResource image in _images)
                    {
                        // When the same reference appears twice (for example once in each #if branch), the first one scanned wins.
                        if (!_byReference.ContainsKey(image.Reference))
                        {
                            _byReference[image.Reference] = image;
                        }
                    }
                    EnsureWatcher();
                }
                return (_images, _byReference);
            }
        }

        private List<CradleImageResource> Scan()
        {
            var result = new List<CradleImageResource>();
            // The resource folder may have just been created or moved, so list folders again on every rescan.
            _directoryCache = null;

            string[] files;
            try
            {
                files = Directory.GetFiles(_rootDir, "*.cs", SearchOption.AllDirectories);
            }
            catch
            {
                return result;
            }

            foreach (string file in files)
            {
                if (CuiProjectLocator.IsBuildOutput(_rootDir, file))
                {
                    continue;
                }

                try
                {
                    ScanFile(File.ReadAllText(file), result);
                }
                catch
                {
                    // Files that cannot be read or fail to parse are skipped.
                }
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>
        /// Scans one <c>.cs</c> file for fields a CUI <c>Image</c> can reference (parsed with <see cref="CSharpResourceScanner"/>):
        /// of type <c>MImage</c>, accessible to generated code in the same assembly, in a class with the folder attribute (without it, AutoBindScanner does not fill it).
        /// </summary>
        private void ScanFile(string text, List<CradleImageResource> result)
        {
            foreach (ResourceFieldDeclaration declaration in CSharpResourceScanner.Scan(text))
            {
                if (!declaration.IsTypeNamed("MImage"))
                {
                    continue;
                }

                if (!declaration.IsStatic || !declaration.IsAccessible || !declaration.DeclaringTypeHasFolderAttribute)
                {
                    continue;
                }

                result.Add(new CradleImageResource(
                    declaration.Reference,
                    declaration.DisplayName,
                    declaration.Folder,
                    declaration.ResourcePath,
                    ResolveImageFile(declaration.Folder, declaration.ResourcePath)));
            }
        }


        /// <summary>
        /// Finds the image file for the preview: first "project folder\folder" (plugins: copied next to the dll at build), then "project folder\Res\folder" (mod packages),
        /// then folders in the project whose name ends the same. Returns null when none is found.
        /// </summary>
        private string ResolveImageFile(string folder, string resourcePath)
        {
            if (string.IsNullOrEmpty(resourcePath))
            {
                return null;
            }

            string relative = string.IsNullOrEmpty(folder)
                ? resourcePath
                : Path.Combine(folder.Replace('/', '\\'), resourcePath.Replace('/', '\\'));

            string direct = ProbeExtensions(SafeCombine(_rootDir, relative));
            if (direct != null)
            {
                return direct;
            }

            // Resources of mod projects (CradleLoader Mod template) are under Res\: [CLResourceFolder("pics")] means Res\pics.
            string inRes = ProbeExtensions(SafeCombine(_rootDir, Path.Combine("Res", relative)));
            if (inRes != null)
            {
                return inRes;
            }

            if (string.IsNullOrEmpty(folder))
            {
                return null;
            }

            string folderTail = folder.Replace('/', '\\').Trim('\\');
            foreach (string dir in AllDirectories())
            {
                if (CuiProjectLocator.IsBuildOutput(_rootDir, dir))
                {
                    continue;
                }
                if (!dir.EndsWith("\\" + folderTail, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string hit = ProbeExtensions(SafeCombine(dir, resourcePath.Replace('/', '\\')));
                if (hit != null)
                {
                    return hit;
                }
            }

            return null;
        }

        /// <summary>
        /// Project folder list for the last step, listed only once per scan (when several resources are not found, listing recursively for each one takes seconds).
        /// Used only in <see cref="Scan"/>, already inside <see cref="_gate"/>.
        /// </summary>
        private IReadOnlyList<string> AllDirectories()
        {
            if (_directoryCache == null)
            {
                try
                {
                    _directoryCache = Directory.GetDirectories(_rootDir, "*", SearchOption.AllDirectories);
                }
                catch
                {
                    _directoryCache = new string[0];
                }
            }
            return _directoryCache;
        }

        private static string SafeCombine(string root, string relative)
        {
            try
            {
                return Path.GetFullPath(Path.Combine(root, relative));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>When the path has an extension, looks for that file; otherwise tries candidate extensions in turn, same as the runtime <c>DirectoryMount</c> (<c>[CLResource("test")]</c> means test.png).</summary>
        private static string ProbeExtensions(string pathWithoutExtension)
        {
            if (string.IsNullOrEmpty(pathWithoutExtension))
            {
                return null;
            }

            try
            {
                if (Path.HasExtension(pathWithoutExtension))
                {
                    return File.Exists(pathWithoutExtension) ? pathWithoutExtension : null;
                }

                foreach (string ext in ImageExtensions)
                {
                    string candidate = pathWithoutExtension + ext;
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
                // An invalid path (too long, illegal characters) counts as not found.
            }

            return null;
        }

        private static bool Watched(string path)
        {
            string ext = Path.GetExtension(path);
            return string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase)
                || Array.Exists(ImageExtensions, e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Attaches a file watcher: the callback runs on a thread-pool thread, only clears the scan result and raises <see cref="Changed"/>; the next access rescans.
        /// One per project root, kept with the cache until VS closes (same as <see cref="ClangKeyCatalog"/>).
        /// </summary>
        private void EnsureWatcher()
        {
            if (_watcher != null || _rootDir == null)
            {
                return;
            }

            try
            {
                // Both code ([CLResource] declarations) and image files matter: FileSystemWatcher allows only one filter, so filter by extension in the callback.
                _watcher = new FileSystemWatcher(_rootDir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                _watcher.Changed += OnSourceFileChanged;
                _watcher.Created += OnSourceFileChanged;
                _watcher.Deleted += OnSourceFileChanged;
                _watcher.Renamed += OnSourceFileChanged;
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
                // If it cannot be attached (path too long, no permission), no auto-refresh: the list stays cached, and this project's resources are rescanned only after restarting VS.
                _watcher = null;
            }
        }

        private void OnSourceFileChanged(object sender, FileSystemEventArgs e)
        {
            if (!Watched(e.FullPath) && !(e is RenamedEventArgs renamed && Watched(renamed.OldFullPath)))
            {
                return;
            }

            if (CuiProjectLocator.IsBuildOutput(_rootDir, e.FullPath))
            {
                // Files under obj\ and bin\ are not scanned, so changes there need no rescan.
                return;
            }

            lock (_gate)
            {
                _images = null;
                _byReference = null;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
