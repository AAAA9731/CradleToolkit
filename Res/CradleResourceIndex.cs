using System;
using System.Collections.Generic;
using System.IO;
using CradleToolkit.Cui.CuiVisualEditor;

namespace CradleToolkit.Res
{
    /// <summary>
    /// Index of all CradleLoader.Res resource fields in a project, cached per project root and marked dirty by
    /// <see cref="FileSystemWatcher"/>.
    ///
    /// Project lookup reuses <see cref="CuiProjectLocator"/>: the <c>.cui</c> editor and <c>.clang</c> lookups agree on the same project root.
    /// The watcher only marks dirty and does not parse; rescanning waits until the next access.
    /// </summary>
    internal sealed class CradleResourceIndex
    {
        private static readonly Dictionary<string, CradleResourceIndex> Cache =
            new Dictionary<string, CradleResourceIndex>(StringComparer.OrdinalIgnoreCase);

        private static readonly CradleResourceIndex EmptyIndex = new CradleResourceIndex(null);

        private readonly string _rootDir;
        private readonly object _gate = new object();
        private Dictionary<string, ResourceFieldDeclaration> _byReference;
        private FileSystemWatcher _watcher;

        /// <summary>Raised when scan results become stale (a <c>.cs</c> file was added, deleted or changed).</summary>
        public event EventHandler Changed;

        private CradleResourceIndex(string rootDir) => _rootDir = rootDir;

        /// <summary>Gets the resource index of the project a source file belongs to. Returns an always-empty index when no project is found.</summary>
        public static CradleResourceIndex ForFile(string filePath)
        {
            string root = CuiProjectLocator.ResolveProjectDir(filePath);
            if (string.IsNullOrEmpty(root))
            {
                return EmptyIndex;
            }

            lock (Cache)
            {
                if (!Cache.TryGetValue(root, out CradleResourceIndex index))
                {
                    index = new CradleResourceIndex(root);
                    Cache[root] = index;
                }
                return index;
            }
        }

        /// <summary>Project root folder; null when not found.</summary>
        public string RootDirectory => _rootDir;

        /// <summary>Looks up a declaration by field reference. Returns null when not found; callers treat it as "not resolvable yet".</summary>
        public ResourceFieldDeclaration Find(string reference)
        {
            if (string.IsNullOrEmpty(reference))
            {
                return null;
            }

            return Snapshot().TryGetValue(reference, out ResourceFieldDeclaration declaration) ? declaration : null;
        }

        public IReadOnlyCollection<ResourceFieldDeclaration> All => Snapshot().Values;

        private Dictionary<string, ResourceFieldDeclaration> Snapshot()
        {
            lock (_gate)
            {
                if (_byReference != null)
                {
                    return _byReference;
                }

                var map = new Dictionary<string, ResourceFieldDeclaration>(StringComparer.Ordinal);
                if (_rootDir != null)
                {
                    EnsureWatcher();

                    foreach (string file in EnumerateSources())
                    {
                        string text;
                        try
                        {
                            text = File.ReadAllText(file);
                        }
                        catch
                        {
                            continue; // Skip files that are locked or badly encoded rather than breaking the whole index.
                        }

                        foreach (ResourceFieldDeclaration declaration in CSharpResourceScanner.Scan(text))
                            map[declaration.Reference] = declaration;
                    }
                }

                _byReference = map;
                return map;
            }
        }

        private IEnumerable<string> EnumerateSources()
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(_rootDir, "*.cs", SearchOption.AllDirectories);
            }
            catch
            {
                yield break;
            }

            foreach (string file in files)
            {
                // bin/obj hold build output, not source files written by the author.
                if (!CuiProjectLocator.IsBuildOutput(_rootDir, file))
                    yield return file;
            }
        }

        /// <summary>
        /// The watcher only marks dirty and does not parse: the callback runs on a thread-pool thread, so clearing the cache and raising the event is enough.
        /// One watcher per project root, living as long as the VS process.
        /// </summary>
        private void EnsureWatcher()
        {
            if (_watcher != null || _rootDir == null)
            {
                return;
            }

            try
            {
                _watcher = new FileSystemWatcher(_rootDir, "*.cs")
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
                // If it cannot be attached, fall back to "no auto-refresh this session".
                _watcher = null;
            }
        }

        private void OnSourceFileChanged(object sender, FileSystemEventArgs e)
        {
            if (CuiProjectLocator.IsBuildOutput(_rootDir, e.FullPath))
            {
                return;
            }

            lock (_gate)
            {
                _byReference = null;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
