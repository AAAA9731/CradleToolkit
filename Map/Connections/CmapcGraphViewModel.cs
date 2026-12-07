#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using CradleLoader.Map.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Connections;

/// <summary>
/// Data of the .cmapc editor. The connection graph (<see cref="CmapcDocument"/>) is the single source of truth; nodes, ports and connections are rebuilt from it and the project's .cmap files.
/// Call <see cref="Commit"/> after every change: it compares with the previous snapshot and, if different, records an undo step and updates the dirty flag.
/// </summary>
public sealed class CmapcGraphViewModel : CmapcObservable
{
    // Grid used when there are no saved positions: 4 maps per row.
    private const int GridColumns = 4;
    private const double GridColumnSpacing = 300;
    private const double GridRowSpacing = 200;

    // Auto layout: vertical spacing between nodes in a column, horizontal spacing between columns, spacing between connected components.
    private const double ArrangeRowGap = 30;
    private const double ArrangeColumnSpacing = 320;
    private const double ArrangeComponentGap = 80;

    private const int UndoLimit = 200;

    private readonly List<MapFile> files = new List<MapFile>();
    private readonly List<string> undoSteps = new List<string>();
    private readonly List<string> redoSteps = new List<string>();
    private readonly List<string> otherConnectionFiles = new List<string>();

    private CmapcDocument document = new CmapcDocument();

    // The current state (matching the top of the undo stack) and the state at the last load or save. Both are .cmapc XML text.
    private string committed = "";
    private string saved = "";

    private string status = "";

    // When not in any project, only the .cmapc's folder is scanned, without recursion.
    private bool inProject;
    private string loadError = "";

    public CmapcGraphViewModel()
    {
        Nodes = new ObservableCollection<CmapcNodeViewModel>();
        Links = new ObservableCollection<CmapcLinkViewModel>();
        SelectedLinks = new ObservableCollection<CmapcLinkViewModel>();
        Diagnostics = new ObservableCollection<CmapcDiagnosticItem>();
        ConnectCommand = new CmapcCommand(p => Connect(p));
    }

    /// <summary>Nodes in the editor: one per .cmap, plus maps mentioned in connections but not in the project.</summary>
    public ObservableCollection<CmapcNodeViewModel> Nodes { get; }

    public ObservableCollection<CmapcLinkViewModel> Links { get; }

    /// <summary>Connections selected on the canvas (Nodify's SelectedConnections binds here); the Delete key deletes these.</summary>
    public ObservableCollection<CmapcLinkViewModel> SelectedLinks { get; }

    public ObservableCollection<CmapcDiagnosticItem> Diagnostics { get; }

    /// <summary>Called after Nodify drags out a connection; the parameter is a <c>Tuple&lt;object, object&gt;</c> (the DataContexts of the two ports).</summary>
    public System.Windows.Input.ICommand ConnectCommand { get; }

    public string FilePath { get; internal set; } = "";

    /// <summary>Project folder (the nearest ancestor containing *.csproj); the .cmapc's folder when not found.</summary>
    public string ProjectDirectory { get; private set; } = "";

    /// <summary>Why reading the .cmapc failed. When not empty, saving is not allowed, otherwise it would overwrite the original file.</summary>
    public string LoadError
    {
        get => loadError;
        private set
        {
            if (Set(ref loadError, value))
                Raise(nameof(HasBanner));
        }
    }

    /// <summary>Banner text when the project has other .cmapc files; empty otherwise.</summary>
    public string BannerText
    {
        get
        {
            if (LoadError.Length > 0) return Strings.Map_ThisFileCanTBeRead + LoadError;
            if (otherConnectionFiles.Count == 0) return "";
            return Strings.Map_ThisProjectHasMoreThanOne + string.Join(", ", new[] { Path.GetFileName(FilePath) }.Concat(otherConnectionFiles.Select(f => Path.GetFileName(f))))
                   + Strings.Map_TheGeneratorStopsTheBuildUntil;
        }
    }

    public bool HasBanner => BannerText.Length > 0;

    public string Status { get => status; private set => Set(ref status, value); }

    public int ErrorCount => Diagnostics.Count(d => d.Severity == "Error");

    public bool IsDirty => Snapshot() != saved;

    public bool CanUndo => undoSteps.Count > 0;

    public bool CanRedo => redoSteps.Count > 0;

    /// <summary>Raised when the dirty flag or undo state changes; the pane forwards it to VS.</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Reads the .cmapc and the project's .cmap files. Starts from an empty connection graph when the file doesn't exist or is empty.
    /// When <paramref name="isReload"/> is true it is a reload after an external change: if unreadable it rethrows, leaving the editor's connections, undo stack and dirty flag untouched; the pane notifies and keeps the editor's version.
    /// </summary>
    public void Load(string path, bool isReload)
    {
        // Parse into locals first and replace state only on success; if a reload fails, nothing has been touched yet.
        CmapcDocument loaded;
        string loadError = "";
        try
        {
            loaded = File.Exists(path) && new FileInfo(path).Length > 0
                ? CmapcDocument.Parse(File.ReadAllText(path), Path.GetFileName(path))
                : new CmapcDocument();
        }
        catch (Exception ex) when (!isReload)
        {
            // Unreadable on first open: open an empty connection graph as usual, keep the error in LoadError, and block saving.
            loaded = new CmapcDocument();
            loadError = ex.Message;
        }

        FilePath = path;
        string? project = CmapcProject.FindDirectory(path);
        inProject = project != null;
        ProjectDirectory = project ?? Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        document = loaded;
        LoadError = loadError;

        ScanMaps();
        undoSteps.Clear();
        redoSteps.Clear();
        Rebuild(keepLocations: false);
        committed = saved = Snapshot();
        Status = "";
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Rescans the project's .cmap files (leaving the connection graph alone).</summary>
    public void ReloadMaps()
    {
        ScanMaps();
        Rebuild(keepLocations: true);
        Status = Strings.Map_Reloaded + files.Count + Strings.Map_MapFileS;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Writes to disk. Records any unrecorded change as a step first, so undo and the saved content agree.</summary>
    public void Save(string path)
    {
        Commit();
        string xml = Snapshot();
        // Write a temp file, then replace: if it fails midway, the original still has the previous complete content; this throws, saved stays, and the editor stays dirty.
        SafeFile.WriteAllText(path, xml);
        saved = xml;
        FilePath = path;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>For changes that moved positions without going through a command, such as ending a node drag; records a step.</summary>
    public void NodesMoved() => Commit();

    public void Undo()
    {
        if (undoSteps.Count == 0) return;
        string previous = undoSteps[undoSteps.Count - 1];
        undoSteps.RemoveAt(undoSteps.Count - 1);
        redoSteps.Add(committed);
        ApplySnapshot(previous);
    }

    public void Redo()
    {
        if (redoSteps.Count == 0) return;
        string next = redoSteps[redoSteps.Count - 1];
        redoSteps.RemoveAt(redoSteps.Count - 1);
        undoSteps.Add(committed);
        ApplySnapshot(next);
    }

    /// <summary>
    /// Connects two ports, starting from an exit: when both ends are exits, it is a two-way link; when one end is an ordinary marker, it is one-way from the exit to the landing point.
    /// Refused when neither end is an exit.
    /// </summary>
    public bool TryConnect(CmapcPortViewModel a, CmapcPortViewModel b, out string message)
    {
        if (a.MapKey == b.MapKey && a.Lp == b.Lp)
        {
            message = Strings.Map_APointCanTBeLinked;
            return false;
        }

        if (!a.IsExit && !b.IsExit)
        {
            message = Strings.Map_AtLeastOneEndMustBe;
            return false;
        }

        CmapcLink link;
        if (a.IsExit && b.IsExit)
            link = new CmapcLink { Map = a.MapKey, Lp = a.Lp, ToMap = b.MapKey, ToLp = b.Lp };
        else if (a.IsExit)
            link = new CmapcLink { Map = a.MapKey, Lp = a.Lp, ToMap = b.MapKey, ToLp = b.Lp, OneWay = true };
        else
            link = new CmapcLink { Map = b.MapKey, Lp = b.Lp, ToMap = a.MapKey, ToLp = a.Lp, OneWay = true };

        if (document.Links.Any(l => SameEnds(l, link)))
        {
            message = Strings.Map_TheseTwoPointsAreAlreadyLinked;
            return false;
        }

        document.Links.Add(link);
        Rebuild(keepLocations: true);
        Commit();
        message = Strings.Map_Linked + link.Describe() + Strings.Map_Symbol4;
        return true;
    }

    /// <summary>Makes a connection one-way (starting from an exit) or two-way (only when both ends are exits).</summary>
    public void SetOneWay(CmapcLinkViewModel link, bool oneWay)
    {
        CmapcLink model = link.Model;
        if (model.OneWay == oneWay) return;
        if (oneWay)
        {
            if (!link.Source.IsExit && link.Target.IsExit)
                Swap(model);
            model.OneWay = true;
            Status = Strings.Map_MadeOneWay + model.Describe() + Strings.Map_Symbol4;
        }
        else
        {
            if (!(link.Source.IsExit && link.Target.IsExit))
            {
                Status = Strings.Map_OnlyALinkBetweenTwoExits;
                return;
            }
            model.OneWay = false;
            Status = Strings.Map_MadeTwoWay + model.Describe() + Strings.Map_Symbol4;
        }

        Rebuild(keepLocations: true);
        Commit();
    }

    /// <summary>Reverses a one-way connection: swaps the exit and the landing point. If the landing point is not an exit, the reversed link reports an error, so the menu offers it only when the landing point is an exit.</summary>
    public void Reverse(CmapcLinkViewModel link)
    {
        if (!link.Model.OneWay) return;
        Swap(link.Model);
        Rebuild(keepLocations: true);
        Commit();
        Status = Strings.Map_Reversed + link.Model.Describe() + Strings.Map_Symbol4;
    }

    public void DeleteLinks(IEnumerable<CmapcLinkViewModel> links)
    {
        List<CmapcLink> models = links.Select(l => l.Model).Distinct().ToList();
        if (models.Count == 0) return;
        foreach (CmapcLink model in models)
            document.Links.Remove(model);
        Rebuild(keepLocations: true);
        Commit();
        Status = Strings.Map_Deleted + models.Count + Strings.Map_LinkS;
    }

    public void RemoveLinksOf(CmapcNodeViewModel node)
        => DeleteLinks(Links.Where(l => l.Source.Node == node || l.Target.Node == node).ToList());

    /// <summary>Lays out left to right by connectivity: a connection between exits puts its two ends in adjacent columns. Unconnected maps get a column each.</summary>
    public void AutoArrange()
    {
        var byKey = Nodes.ToDictionary(n => n.MapKey, n => n);
        var neighbours = new Dictionary<string, List<string>>();
        foreach (CmapcNodeViewModel node in Nodes)
            neighbours[node.MapKey] = new List<string>();
        foreach (CmapcLink link in document.Links)
        {
            if (!neighbours.ContainsKey(link.Map) || !neighbours.ContainsKey(link.ToMap)) continue;
            neighbours[link.Map].Add(link.ToMap);
            neighbours[link.ToMap].Add(link.Map);
        }

        var placed = new HashSet<string>(StringComparer.Ordinal);
        double top = 0;
        foreach (CmapcNodeViewModel start in Nodes)
        {
            if (placed.Contains(start.MapKey)) continue;
            var levels = new List<List<string>>();
            var frontier = new List<string> { start.MapKey };
            placed.Add(start.MapKey);
            while (frontier.Count > 0)
            {
                levels.Add(frontier);
                var next = new List<string>();
                foreach (string key in frontier)
                {
                    foreach (string other in neighbours[key])
                    {
                        if (placed.Add(other)) next.Add(other);
                    }
                }
                frontier = next;
            }

            double componentBottom = top;
            for (int column = 0; column < levels.Count; column++)
            {
                double y = top;
                foreach (string key in levels[column])
                {
                    CmapcNodeViewModel node = byKey[key];
                    node.Location = new Point(column * ArrangeColumnSpacing, y);
                    y += EstimatedHeight(node) + ArrangeRowGap;
                }
                componentBottom = Math.Max(componentBottom, y);
            }

            top = componentBottom + ArrangeComponentGap;
        }

        Commit();
        Status = Strings.Map_Arranged + Nodes.Count + Strings.Map_MapS;
    }

    /// <summary>One .cmap in the editor (or a .cmap that failed to parse).</summary>
    private sealed class MapFile
    {
        public MapFile(string path) => Path = path;

        public string Path { get; }

        public string FileName => System.IO.Path.GetFileName(Path);

        public CmapDocument? Document { get; set; }

        public string? Error { get; set; }
    }

    private static bool SameEnds(CmapcLink a, CmapcLink b)
        => (a.Map == b.Map && a.Lp == b.Lp && a.ToMap == b.ToMap && a.ToLp == b.ToLp)
           || (a.Map == b.ToMap && a.Lp == b.ToLp && a.ToMap == b.Map && a.ToLp == b.Lp);

    private static void Swap(CmapcLink link)
    {
        (link.Map, link.ToMap) = (link.ToMap, link.Map);
        (link.Lp, link.ToLp) = (link.ToLp, link.Lp);
    }

    private static double EstimatedHeight(CmapcNodeViewModel node) => 48 + 24 * node.Ports.Count;

    private void Connect(object? parameter)
    {
        if (parameter is Tuple<object, object> pair && pair.Item1 is CmapcPortViewModel a && pair.Item2 is CmapcPortViewModel b)
        {
            TryConnect(a, b, out string message);
            Status = message;
        }
    }

    private void ScanMaps()
    {
        files.Clear();
        if (ProjectDirectory.Length == 0) return;
        IEnumerable<string> candidates = inProject
            ? CmapcProject.Files(ProjectDirectory, ".cmap")
            : Directory.GetFiles(ProjectDirectory).Where(f => string.Equals(Path.GetExtension(f), ".cmap", StringComparison.OrdinalIgnoreCase));
        foreach (string path in candidates.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var file = new MapFile(path);
            try
            {
                file.Document = CmapDocument.Parse(File.ReadAllText(path), file.FileName);
            }
            catch (Exception ex)
            {
                file.Error = ex.Message;
            }

            files.Add(file);
        }

        otherConnectionFiles.Clear();
        if (FilePath.Length > 0)
            otherConnectionFiles.AddRange(CmapcProject.OtherConnectionFiles(ProjectDirectory, FilePath));
    }

    private MapFile? FileFor(string mapKey)
        => files.FirstOrDefault(f => f.Document != null && f.Document.Key == mapKey);

    private CmapDocument? MapFor(string mapKey) => FileFor(mapKey)?.Document;

    /// <summary>
    /// Rebuilds nodes, ports, connections and diagnostics from the connection graph and maps. When <paramref name="keepLocations"/> is true, node positions come from the current canvas,
    /// otherwise from the positions saved in the connection graph (load, undo, redo).
    /// </summary>
    private void Rebuild(bool keepLocations)
    {
        var previous = keepLocations ? Nodes.ToDictionary(n => n.MapKey, n => n.Location) : new Dictionary<string, Point>();
        var savedPositions = new Dictionary<string, Point>();
        foreach (CmapcNodePosition position in document.Positions)
        {
            if (!savedPositions.ContainsKey(position.Map))
                savedPositions[position.Map] = new Point(position.X, position.Y);
        }

        // Nodes: maps in the project sorted by file name, then maps mentioned in connections but not in the project.
        var keys = new List<string>();
        var paths = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (MapFile file in files)
        {
            if (file.Document == null) continue;
            string key = file.Document.Key;
            if (paths.ContainsKey(key)) continue;
            paths[key] = file.Path;
            keys.Add(key);
        }

        foreach (CmapcLink link in document.Links)
        {
            foreach (string key in new[] { link.Map, link.ToMap })
            {
                if (key.Length == 0 || paths.ContainsKey(key)) continue;
                paths[key] = null;
                keys.Add(key);
            }
        }

        // Markers at the ends of connections: those in the map, plus those used in connections but missing from the map (shown in red).
        var referenced = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (CmapcLink link in document.Links)
        {
            AddReference(referenced, link.Map, link.Lp);
            AddReference(referenced, link.ToMap, link.ToLp);
        }

        Nodes.Clear();
        Links.Clear();
        SelectedLinks.Clear();
        var nodeByKey = new Dictionary<string, CmapcNodeViewModel>(StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            Point location = previous.TryGetValue(key, out Point p) ? p
                : savedPositions.TryGetValue(key, out Point s) ? s
                : new Point((i % GridColumns) * GridColumnSpacing, (i / GridColumns) * GridRowSpacing);
            var node = new CmapcNodeViewModel(key, paths[key], location);

            var lps = new List<string>();
            CmapDocument? map = MapFor(key);
            if (map != null)
            {
                foreach (CmapLayer layer in map.Layers)
                {
                    foreach (CmapElement element in layer.Elements)
                    {
                        if (element.Kind == CmapElementKind.LabelPoint && element.Key.Length > 0 && !lps.Contains(element.Key))
                            lps.Add(element.Key);
                    }
                }
            }

            var missing = new HashSet<string>(StringComparer.Ordinal);
            if (referenced.TryGetValue(key, out List<string>? used))
            {
                foreach (string lp in used)
                {
                    if (lp.Length == 0 || lps.Contains(lp)) continue;
                    lps.Add(lp);
                    missing.Add(lp);
                }
            }

            foreach (string lp in lps.OrderBy(lp => KindRank(CmapcEndpoints.Classify(lp))))
                node.Ports.Add(new CmapcPortViewModel(node, lp, CmapcEndpoints.Classify(lp), missing.Contains(lp)));

            nodeByKey[key] = node;
            Nodes.Add(node);
        }

        // Diagnostics: .cmap parse failures first, then connection rules.
        var diagnostics = document.Validate(MapFor);
        var badLinks = new HashSet<int>(diagnostics.Where(d => d.Severity == CmapcSeverity.Error).Select(d => d.LinkIndex));

        for (int i = 0; i < document.Links.Count; i++)
        {
            CmapcLink link = document.Links[i];
            if (link.Map.Length == 0 || link.Lp.Length == 0 || link.ToMap.Length == 0 || link.ToLp.Length == 0) continue;
            CmapcPortViewModel? source = nodeByKey[link.Map].Ports.FirstOrDefault(p => p.Lp == link.Lp);
            CmapcPortViewModel? target = nodeByKey[link.ToMap].Ports.FirstOrDefault(p => p.Lp == link.ToLp);
            if (source == null || target == null) continue;
            bool error = badLinks.Contains(i);
            Links.Add(new CmapcLinkViewModel(link, source, target, error));
            if (error)
            {
                source.Node.HasError = true;
                target.Node.HasError = true;
            }
        }

        Diagnostics.Clear();
        foreach (MapFile file in files.Where(f => f.Error != null))
            Diagnostics.Add(new CmapcDiagnosticItem("Error", file.Error!.StartsWith(file.FileName, StringComparison.Ordinal) ? file.Error! : file.FileName + ": " + file.Error, null));
        foreach (IGrouping<string, MapFile> group in files.Where(f => f.Document != null).GroupBy(f => f.Document!.Key).Where(g => g.Count() > 1))
            Diagnostics.Add(new CmapcDiagnosticItem("Error", Strings.Map_MapKey + group.Key + Strings.Map_IsUsedByMoreThanOne + string.Join(", ", group.Select(f => f.FileName)) + Strings.Map_Symbol4, null));
        foreach (CmapcDiagnostic d in diagnostics)
        {
            CmapcLinkViewModel? link = Links.FirstOrDefault(l => ReferenceEquals(l.Model, document.Links[d.LinkIndex]));
            Diagnostics.Add(new CmapcDiagnosticItem(d.Severity.ToString(), d.Message, link));
        }

        Raise(nameof(ErrorCount));
        Raise(nameof(BannerText));
        Raise(nameof(HasBanner));
    }

    private static void AddReference(Dictionary<string, List<string>> referenced, string map, string lp)
    {
        if (map.Length == 0) return;
        if (!referenced.TryGetValue(map, out List<string>? list))
        {
            list = new List<string>();
            referenced[map] = list;
        }

        if (!list.Contains(lp)) list.Add(lp);
    }

    private static int KindRank(CmapcEndpointKind kind) => kind switch
    {
        CmapcEndpointKind.Edge => 0,
        CmapcEndpointKind.Door => 1,
        _ => 2,
    };

    /// <summary>XML of the current state: the connection graph's links plus each node's position on the canvas.</summary>
    private string Snapshot()
    {
        var copy = new CmapcDocument();
        foreach (CmapcLink link in document.Links)
        {
            copy.Links.Add(new CmapcLink { Map = link.Map, Lp = link.Lp, ToMap = link.ToMap, ToLp = link.ToLp, OneWay = link.OneWay });
        }

        foreach (CmapcNodeViewModel node in Nodes)
            copy.Positions.Add(new CmapcNodePosition { Map = node.MapKey, X = node.Location.X, Y = node.Location.Y });
        return copy.ToXml();
    }

    private void Commit()
    {
        string now = Snapshot();
        if (now == committed) return;
        undoSteps.Add(committed);
        if (undoSteps.Count > UndoLimit) undoSteps.RemoveAt(0);
        redoSteps.Clear();
        committed = now;
        Changed();
    }

    private void ApplySnapshot(string xml)
    {
        document = CmapcDocument.Parse(xml, Path.GetFileName(FilePath));
        committed = xml;
        Rebuild(keepLocations: false);
        Changed();
    }

    private void Changed()
    {
        Raise(nameof(IsDirty));
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
