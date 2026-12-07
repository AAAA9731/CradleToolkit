using System;
using System.Collections.Generic;
using System.IO;
using CradleToolkit.Res;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// Classes in the project that implement <c>CradleLoader.UI.ICuiCustomControl</c> (for the editor), offered in Custom's BackendType dropdown
    /// so a hand-typed name does not miss its namespace and make the generated <c>new global::Xxx()</c> fail to compile. Scans like <see cref="CradleResourceCatalog"/> (<see cref="CSharpResourceScanner"/>).
    /// </summary>
    internal sealed class CradleCustomControlCatalog
    {
        private const string InterfaceSimpleName = "ICuiCustomControl";

        private static readonly Dictionary<string, CradleCustomControlCatalog> Cache =
            new Dictionary<string, CradleCustomControlCatalog>(StringComparer.OrdinalIgnoreCase);

        private static readonly CradleCustomControlCatalog EmptyCatalog = new CradleCustomControlCatalog(null);

        private readonly string _rootDir;
        private readonly object _gate = new object();
        private List<TypeImplementation> _types;
        private Dictionary<string, TypeImplementation> _byQualifiedName;
        private FileSystemWatcher _watcher;

        /// <summary>Raised when scan results become stale (a <c>.cs</c> was added, deleted or changed), on a thread-pool thread.</summary>
        public event EventHandler Changed;

        private CradleCustomControlCatalog(string rootDir)
        {
            _rootDir = rootDir;
        }

        /// <summary>Type list for the project of the <c>.cui</c>; returns an empty list when the path is empty or no project folder is found.</summary>
        public static CradleCustomControlCatalog ForCuiFile(string cuiFilePath)
        {
            string root = CuiProjectLocator.ResolveProjectDir(cuiFilePath);
            if (string.IsNullOrEmpty(root))
            {
                return EmptyCatalog;
            }

            lock (Cache)
            {
                if (!Cache.TryGetValue(root, out CradleCustomControlCatalog catalog))
                {
                    catalog = new CradleCustomControlCatalog(root);
                    Cache[root] = catalog;
                }
                return catalog;
            }
        }

        /// <summary>All backend types sorted by <see cref="TypeImplementation.DisplayName"/>.</summary>
        public IReadOnlyList<TypeImplementation> Types => EnsureScanned().Types;

        /// <summary>Finds an entry by full name (the string stored in the <c>.cui</c>); returns false when not found.</summary>
        public bool TryGet(string qualifiedName, out TypeImplementation type)
        {
            type = null;
            if (string.IsNullOrEmpty(qualifiedName))
            {
                return false;
            }

            return EnsureScanned().ByQualifiedName.TryGetValue(qualifiedName, out type);
        }

        private (IReadOnlyList<TypeImplementation> Types, Dictionary<string, TypeImplementation> ByQualifiedName) EnsureScanned()
        {
            lock (_gate)
            {
                if (_types == null)
                {
                    _types = _rootDir == null ? new List<TypeImplementation>() : Scan();
                    _byQualifiedName = new Dictionary<string, TypeImplementation>(StringComparer.Ordinal);
                    foreach (TypeImplementation type in _types)
                    {
                        if (!_byQualifiedName.ContainsKey(type.QualifiedName))
                        {
                            _byQualifiedName[type.QualifiedName] = type;
                        }
                    }
                    EnsureWatcher();
                }
                return (_types, _byQualifiedName);
            }
        }

        private List<TypeImplementation> Scan()
        {
            var result = new List<TypeImplementation>();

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
                    result.AddRange(CSharpResourceScanner.ScanTypesImplementing(File.ReadAllText(file), InterfaceSimpleName));
                }
                catch
                {
                    // Files that cannot be read or fail to parse are skipped.
                }
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>Attaches a file watcher, same as <see cref="CradleResourceCatalog"/>.</summary>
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
                    NotifyFilter = System.IO.NotifyFilters.LastWrite | System.IO.NotifyFilters.FileName | System.IO.NotifyFilters.Size,
                };
                _watcher.Changed += OnSourceFileChanged;
                _watcher.Created += OnSourceFileChanged;
                _watcher.Deleted += OnSourceFileChanged;
                _watcher.Renamed += OnSourceFileChanged;
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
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
                _types = null;
                _byQualifiedName = null;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
