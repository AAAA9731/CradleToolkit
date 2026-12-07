using CradleToolkit.Lang;
using System;
using System.Collections.Generic;
using System.IO;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// "Key → text" table for preview: all <c>.clang</c> files in the project of the <c>.cui</c>, so <c>&amp;&amp;mymod_hello</c> previews as its text.
    /// <para>
    /// In game, generated code calls <c>CLAPI.Localization.Text</c>: the game's text table first, then .clang, by current language. Preview only uses the neutral value from .clang.
    /// </para>
    /// <para>
    /// Parsing uses <see cref="ClangDocument"/>, the same implementation as the .clang editor and <see cref="CradleLangGenerator"/>.
    /// </para>
    /// </summary>
    internal sealed class ClangKeyCatalog
    {
        // Cached per project root: editors of the same project share one scan result and one watcher, kept until VS closes.
        private static readonly Dictionary<string, ClangKeyCatalog> Cache =
            new Dictionary<string, ClangKeyCatalog>(StringComparer.OrdinalIgnoreCase);

        private static readonly ClangKeyCatalog Empty = new ClangKeyCatalog(null);

        private readonly string _rootDir;
        private readonly object _gate = new object();
        private Dictionary<string, string> _entries;
        private FileSystemWatcher _watcher;

        /// <summary>Raised when scan results become stale (a .clang was added, deleted or changed), on a thread-pool thread.</summary>
        public event EventHandler Changed;

        private ClangKeyCatalog(string rootDir)
        {
            _rootDir = rootDir;
        }

        /// <summary>Table for the project of the <c>.cui</c>; returns an empty table when the path is empty or no project folder is found (preview shows <c>&amp;&amp;key</c> as is).</summary>
        public static ClangKeyCatalog ForCuiFile(string cuiFilePath)
        {
            string root = CuiProjectLocator.ResolveProjectDir(cuiFilePath);
            if (string.IsNullOrEmpty(root))
            {
                return Empty;
            }

            lock (Cache)
            {
                if (!Cache.TryGetValue(root, out ClangKeyCatalog catalog))
                {
                    catalog = new ClangKeyCatalog(root);
                    Cache[root] = catalog;
                }
                return catalog;
            }
        }

        /// <summary>Looks up a key; returns false when not found, when the scan failed, or when there is no project folder.</summary>
        public bool TryGet(string key, out string text)
        {
            text = null;
            if (string.IsNullOrEmpty(key) || _rootDir == null)
            {
                return false;
            }

            Dictionary<string, string> entries;
            lock (_gate)
            {
                if (_entries == null)
                {
                    _entries = Scan();
                    EnsureWatcher();
                }
                entries = _entries;
            }

            return entries.TryGetValue(key, out text);
        }

        /// <summary>Recursively scans <c>.clang</c> files under the root, skipping bin and obj. When a key appears in several files, the first one scanned wins.</summary>
        private Dictionary<string, string> Scan()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);

            string[] files;
            try
            {
                files = Directory.GetFiles(_rootDir, "*.clang", SearchOption.AllDirectories);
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

                Merge(result, file);
            }

            return result;
        }

        private static void Merge(Dictionary<string, string> target, string file)
        {
            try
            {
                foreach (ClangEntry entry in ClangDocument.Load(file).Entries)
                {
                    if (!string.IsNullOrEmpty(entry.Key) && !target.ContainsKey(entry.Key))
                    {
                        // Preview uses the neutral value, not chosen by language (as CuiLocalization.md says).
                        target[entry.Key] = entry.NeutralValue ?? "";
                    }
                }
            }
            catch
            {
                // Broken or unreadable files are skipped; their keys preview as is.
            }
        }

        /// <summary>Attaches a file watcher: the callback runs on a thread-pool thread, only clears the scan result and raises <see cref="Changed"/>; the next <see cref="TryGet"/> rescans.</summary>
        private void EnsureWatcher()
        {
            if (_watcher != null)
            {
                return;
            }

            try
            {
                _watcher = new FileSystemWatcher(_rootDir, "*.clang")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                _watcher.Changed += OnClangFileChanged;
                _watcher.Created += OnClangFileChanged;
                _watcher.Deleted += OnClangFileChanged;
                _watcher.Renamed += OnClangFileChanged;
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
                // If it cannot be attached (path too long, no permission), no auto-refresh: the table stays cached, and this project's .clang files are rescanned only after restarting VS.
                _watcher = null;
            }
        }

        private void OnClangFileChanged(object sender, FileSystemEventArgs e)
        {
            lock (_gate)
            {
                _entries = null;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
