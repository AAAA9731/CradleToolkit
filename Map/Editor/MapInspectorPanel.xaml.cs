using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;
using CradleToolkit.Map.Editor.Elements;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor;

/// <summary>Property panel: shows the fields of a selected element, or the current layer and map when nothing is selected.
/// Commits once on focus loss or Enter (one undo step); a validation failure only shows red text under the box and doesn't commit.</summary>
public partial class MapInspectorPanel : UserControl
{
    /// <summary>32767 px / 28 px, the coordinate limit (cells) for LP, GRD and chip anchors.</summary>
    private const double CellLimit = 1170;

    /// <summary>Map width and height limit (cells), matching TMAP's u16 pixels.</summary>
    private const int MapCellLimit = 2340;

    private const int MetaByteLimit = 65535;

    private static readonly string?[] AimValues = { null, "L", "T", "R", "B" };

    private MapEditSession? _session;
    private MapChipImages? _images;
    private string? _filePath;

    /// <summary>Set while refreshing controls; SelectionChanged then is not a user action and must not commit.</summary>
    private bool _populating;

    /// <summary>The currently bound element (single selection). Checked before committing that it is still the only selected item.</summary>
    private MapElementRef? _element;

    /// <summary>The currently bound layer number (no element selected).</summary>
    private int _layerIndex = -1;

    /// <summary>The kind of the current META form. Switching elements of the same kind reuses the form rows and refreshes only values.</summary>
    private MapElementKind? _metaKind;

    private readonly List<MetaRow> _metaRows = new List<MetaRow>();

    private readonly FieldState _elementX;
    private readonly FieldState _elementY;
    private readonly FieldState _elementOpacity;
    private readonly FieldState _pictureRotation;
    private readonly FieldState _labelKeySuffix;
    private readonly FieldState _lpX;
    private readonly FieldState _lpY;
    private readonly FieldState _lpWidth;
    private readonly FieldState _lpHeight;
    private readonly FieldState _lpFocusX;
    private readonly FieldState _lpFocusY;
    private readonly FieldState _doorTarget;
    private readonly FieldState _lpComment;
    private readonly FieldState _lpCommand;
    private readonly FieldState _layerName;
    private readonly FieldState _layerColor;
    private readonly FieldState _layerComment;
    private readonly FieldState _mapKey;
    private readonly FieldState _mapWidth;
    private readonly FieldState _mapHeight;
    private readonly FieldState _mapBackground;
    private readonly FieldState _mapComment;

    public MapInspectorPanel()
    {
        InitializeComponent();

        _elementX = Track(ElementXBox, ElementXError, f => CommitElement(f,
            v => MapText.ValidateNumber(v, -CellLimit, CellLimit, "X"), (e, v) => e.X = MapText.ToFloat(v)));
        _elementY = Track(ElementYBox, ElementYError, f => CommitElement(f,
            v => MapText.ValidateNumber(v, -CellLimit, CellLimit, "Y"), (e, v) => e.Y = MapText.ToFloat(v)));
        _elementOpacity = Track(ElementOpacityBox, ElementOpacityError, f => CommitElement(f,
            v => MapText.ValidateInt(v, 1, 100, Strings.Map_Opacity), (e, v) => e.Opacity = MapText.ToInt(v)));
        _pictureRotation = Track(PictureRotationBox, PictureRotationError, f => CommitElement(f,
            v => MapText.ValidateInt(v, short.MinValue, short.MaxValue, Strings.Map_Rotation2), (e, v) => e.Rotation = MapText.ToInt(v)));

        _labelKeySuffix = Track(LabelKeySuffixBox, LabelKeyError, _ => CommitLabelKey());
        _lpX = Track(LpXBox, LpXError, f => CommitElement(f,
            v => MapText.ValidateNumber(v, -CellLimit, CellLimit, "X"), (e, v) => e.X = MapText.ToFloat(v)));
        _lpY = Track(LpYBox, LpYError, f => CommitElement(f,
            v => MapText.ValidateNumber(v, -CellLimit, CellLimit, "Y"), (e, v) => e.Y = MapText.ToFloat(v)));
        _lpWidth = Track(LpWBox, LpWError, f => CommitElement(f,
            v => MapText.ValidateNumber(v, 0, CellLimit, Strings.Map_Width), (e, v) => e.Width = MapText.ToFloat(v)));
        _lpHeight = Track(LpHBox, LpHError, f => CommitElement(f,
            v => MapText.ValidateNumber(v, 0, CellLimit, Strings.Map_Height), (e, v) => e.Height = MapText.ToFloat(v)));
        _lpFocusX = Track(LpFocusXBox, LpFocusXError, f => CommitElement(f,
            v => MapText.ValidateNumber(v, -CellLimit, CellLimit, Strings.Map_FocusX), (e, v) => e.FocusX = MapText.ToFloat(v)));
        _lpFocusY = Track(LpFocusYBox, LpFocusYError, f => CommitElement(f,
            v => MapText.ValidateNumber(v, -CellLimit, CellLimit, Strings.Map_FocusY), (e, v) => e.FocusY = MapText.ToFloat(v)));
        _doorTarget = Track(DoorTargetBox, DoorTargetError, f => CommitElement(f,
            v => v.Length == 0 ? Strings.Map_EnterTheTargetMapKey : MapText.ValidateKey(v),
            (e, v) => e.Comment = MapMeta.Set(e.Comment, "goto", "goto " + v)));
        _lpComment = Track(LpCommentBox, LpCommentError, f => CommitElement(f,
            MapText.ValidateLong, (e, v) => e.Comment = MapMeta.Normalize(v)), singleLine: false);
        _lpCommand = Track(LpCommandBox, LpCommandError, f => CommitElement(f,
            MapText.ValidateLong, (e, v) => e.Command = MapMeta.Normalize(v)), singleLine: false);

        _layerName = Track(LayerNameBox, LayerNameError, f => CommitLayer(f,
            MapText.ValidateName, (l, v) => l.Name = v));
        _layerColor = Track(LayerColorBox, LayerColorError, f => CommitLayer(f,
            v => MapText.ValidateColor(v, allowAlpha: true), (l, v) => l.Color = MapText.NormalizeLayerColor(v)));
        _layerComment = Track(LayerCommentBox, LayerCommentError, f => CommitLayer(f,
            MapText.ValidateLong, (l, v) => l.Comment = MapMeta.Normalize(v)), singleLine: false);

        _mapKey = Track(MapKeyBox, MapKeyError, f => CommitMap(f,
            MapText.ValidateKey, (d, v) => d.Key = v));
        _mapWidth = Track(MapWidthBox, MapWidthError, f => CommitMap(f,
            v => MapText.ValidateInt(v, 1, MapCellLimit, Strings.Map_Width), (d, v) => d.Width = MapText.ToInt(v)));
        _mapHeight = Track(MapHeightBox, MapHeightError, f => CommitMap(f,
            v => MapText.ValidateInt(v, 1, MapCellLimit, Strings.Map_Height), (d, v) => d.Height = MapText.ToInt(v)));
        _mapBackground = Track(MapBackgroundBox, MapBackgroundError, f => CommitMap(f,
            v => MapText.ValidateColor(v, allowAlpha: false), (d, v) => d.Background = CmapDocument.NormalizeColor(v)));
        _mapComment = Track(MapCommentBox, MapCommentError, f => CommitMap(f,
            MapText.ValidateLong, (d, v) => d.Comment = MapMeta.Normalize(v)), singleLine: false);
    }

    /// <summary>"Add ... event" button: asks the editor to add this C# event in X.cmap.cs (or jump to it if it exists).</summary>
    internal event EventHandler<MapEventRequestEventArgs>? MapEventRequested;

    /// <summary>Path of the current .cmap: used to find mod elements in its project.</summary>
    public string? FilePath
    {
        get => _filePath;
        set
        {
            if (string.Equals(_filePath, value, StringComparison.OrdinalIgnoreCase)) return;
            _filePath = value;
            Populate();
        }
    }

    public MapEditSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            if (_session != null) _session.Changed -= OnSessionChanged;
            _session = value;
            if (_session != null) _session.Changed += OnSessionChanged;
            Populate();
        }
    }

    /// <summary>Thumbnail source for chips and pictures; the display refreshes immediately when changed.</summary>
    public MapChipImages? Images
    {
        get => _images;
        set
        {
            _images = value;
            Populate();
        }
    }

    private void OnSessionChanged(object? sender, MapChangedEventArgs e)
    {
        const MapChangeKind relevant = MapChangeKind.Elements | MapChangeKind.Layers | MapChangeKind.Map
            | MapChangeKind.Selection | MapChangeKind.Catalog | MapChangeKind.Tool;
        if ((e.Kind & relevant) != 0) Populate();
    }

    // ============ Refresh ============

    /// <summary>Refills all controls from the session's current state. Called before and after commits, so uncommitted text in input boxes is overwritten.</summary>
    private void Populate()
    {
        _populating = true;
        try
        {
            MapEditSession? session = _session;
            IReadOnlyList<MapElementRef> selection = session?.Selection ?? Array.Empty<MapElementRef>();
            _element = selection.Count == 1 ? selection[0] : (MapElementRef?)null;

            if (session == null)
            {
                ShowSections();
                HeaderText.Text = Strings.Map_NoMapLoaded;
            }
            else if (selection.Count == 0)
            {
                PopulateNothingSelected(session);
            }
            else if (selection.Count > 1)
            {
                ShowSections(multi: true);
                HeaderText.Text = Strings.Map_Selection;
                MultiText.Text = selection.Count + Strings.Map_ElementsSelected;
            }
            else
            {
                PopulateElement(session, selection[0].Element);
            }
        }
        finally
        {
            _populating = false;
        }
    }

    private void ShowSections(bool element = false, bool label = false, bool summary = false,
        bool multi = false, bool layer = false, bool map = false)
    {
        ElementSection.Visibility = Vis(element);
        LabelSection.Visibility = Vis(label);
        SummarySection.Visibility = Vis(summary);
        MultiSection.Visibility = Vis(multi);
        LayerSection.Visibility = Vis(layer);
        MapSection.Visibility = Vis(map);
    }

    private static Visibility Vis(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void PopulateNothingSelected(MapEditSession session)
    {
        ShowSections(layer: true, map: true);
        HeaderText.Text = Strings.Map_MapAndCurrentLayer;

        CmapDocument document = session.Document;
        int count = document.Layers.Count;
        int index = Math.Min(Math.Max(session.CurrentLayer, 0), count - 1);
        _layerIndex = index;
        CmapLayer layer = document.Layers[index];

        LayerTitle.Text = Strings.Map_Layer2 + (index + 1) + Strings.Map_Of + count + (layer.IsKeyLayer ? Strings.Map_KeyLayer : "");
        _layerName.Show(layer.Name);
        _layerColor.Show(layer.Color);
        _layerComment.Show(layer.Comment);
        LayerBackgroundBox.IsChecked = MapMeta.Has(layer.Comment, "background");
        LayerGroundBox.IsChecked = MapMeta.Has(layer.Comment, "ground");
        LayerOvertopBox.IsChecked = MapMeta.Has(layer.Comment, "overtop");
        LayerLightBox.IsChecked = MapMeta.Has(layer.Comment, "light");
        LayerNoDrawBox.IsChecked = MapMeta.Has(layer.Comment, "no_draw");
        LayerFakeBox.IsChecked = MapMeta.Has(layer.Comment, "fake");

        _mapKey.Show(document.Key);
        _mapWidth.Show(document.Width.ToString(CultureInfo.InvariantCulture));
        _mapHeight.Show(document.Height.ToString(CultureInfo.InvariantCulture));
        _mapBackground.Show(document.Background);
        _mapComment.Show(document.Comment);
    }

    private void PopulateElement(MapEditSession session, CmapElement element)
    {
        switch (element.Kind)
        {
            case CmapElementKind.Chip:
            case CmapElementKind.Picture:
                PopulateImageElement(session, element);
                break;
            case CmapElementKind.LabelPoint:
                PopulateLabelPoint(element);
                break;
            case CmapElementKind.Gradation:
            case CmapElementKind.SubMap:
            case CmapElementKind.Joint:
                PopulateSummary(element);
                break;
        }
    }

    private void PopulateImageElement(MapEditSession session, CmapElement element)
    {
        bool chip = element.Kind == CmapElementKind.Chip;
        ShowSections(element: true);
        HeaderText.Text = chip ? Strings.Map_Chip : Strings.Map_Picture;

        MapChipInfo? info = session.Catalog?.Resolve(element.Image);
        ElementThumb.Source = info == null ? null : _images?.Get(info);
        ElementImageText.Text = element.Image;
        SetError(ElementImageError, session.Catalog == null ? null : ImageProblem(element, info));

        _elementX.Show(MapText.Format(element.X));
        _elementY.Show(MapText.Format(element.Y));
        _elementOpacity.Show(element.Opacity.ToString(CultureInfo.InvariantCulture));
        ElementFlipBox.IsChecked = element.Flip;
        ElementPatternText.Text = element.PatternId == 0 ? Strings.Map_N0None : element.PatternId.ToString(CultureInfo.InvariantCulture);

        ChipRotationBox.Visibility = Vis(chip);
        PictureRotationBox.Visibility = Vis(!chip);
        PictureRotationError.Visibility = Visibility.Collapsed;
        RotationLabel.Text = chip ? Strings.Map_Rotation90DegreeSteps : Strings.Map_RotationDegrees;
        if (chip)
        {
            ChipRotationBox.SelectedIndex = ((element.Rotation % 4) + 4) % 4;
        }
        else
        {
            _pictureRotation.Show(element.Rotation.ToString(CultureInfo.InvariantCulture));
        }
    }

    private void PopulateLabelPoint(CmapElement element)
    {
        ShowSections(label: true);
        HeaderText.Text = Strings.Map_LabelPoint2;

        LabelKind kind = MapText.KindOf(element.Key);
        LabelTypeBox.SelectedIndex = (int)kind;
        bool isStart = kind == LabelKind.Start;
        LabelKeyRow.Visibility = Vis(!isStart);
        LabelKeyFixedText.Visibility = Vis(isStart);
        LabelKeyFixedText.Text = element.Key;
        LabelKeyPrefixText.Text = MapText.PrefixOf(kind);
        LabelKeyLabel.Text = kind == LabelKind.Other ? Strings.Map_Key : Strings.Map_Name;
        _labelKeySuffix.Show(MapText.SuffixOf(element.Key, kind));

        _lpX.Show(MapText.Format(element.X));
        _lpY.Show(MapText.Format(element.Y));
        _lpWidth.Show(MapText.Format(element.Width));
        _lpHeight.Show(MapText.Format(element.Height));
        _lpFocusX.Show(MapText.Format(element.FocusX));
        _lpFocusY.Show(MapText.Format(element.FocusY));

        DoorPanel.Visibility = Vis(kind == LabelKind.Door);
        _doorTarget.Show(MapMeta.Value(element.Comment, "goto") ?? "");
        string aim = (MapMeta.Value(element.Comment, "aim") ?? "").ToUpperInvariant();
        DoorAimBox.SelectedIndex = aim switch { "L" => 1, "T" => 2, "R" => 3, "B" => 4, _ => 0 };
        DoorOutBox.IsChecked = MapMeta.Value(element.Comment, "is_out") == "1";

        _lpComment.Show(element.Comment);
        _lpCommand.Show(element.Command);
        PopulateKind(element);
    }

    /// <summary>When the key matches a catalog kind, shows the kind name, description and META form; hidden when it doesn't (plain LP).</summary>
    private void PopulateKind(CmapElement element)
    {
        MapElementKind? kind = MapElementCatalog.Find(element.Key, _filePath);
        KindPanel.Visibility = Vis(kind != null);
        if (kind == null)
        {
            _metaKind = null;
            _metaRows.Clear();
            MetaRows.Children.Clear();
            return;
        }

        if (!ReferenceEquals(kind, _metaKind))
        {
            BuildMetaRows(kind);
            _metaKind = kind;
        }
        KindName.Text = kind.Name + "   " + kind.PrefixText;
        KindName.ToolTip = kind.Requirements.Count == 0 ? null : string.Join("\n", kind.Requirements.Select(r => "- " + r));
        KindDescription.Text = kind.Description;
        KindPreview.Source = kind.IsMod ? ModElementPreview.Load(kind) : null;
        KindPreview.Visibility = Vis(KindPreview.Source != null);
        MetaEmptyText.Visibility = Vis(kind.MetaKeys.Count == 0);
        foreach (MetaRow row in _metaRows)
            row.Field.Show(MapMeta.Value(element.Comment, row.Meta.Name) ?? "");
    }

    /// <summary>One row per META key: name (hover shows description, type, default), input box (default as placeholder when empty), error line.</summary>
    private void BuildMetaRows(MapElementKind kind)
    {
        MetaRows.Children.Clear();
        _metaRows.Clear();
        foreach (MapElementMetaKey meta in kind.MetaKeys)
        {
            string tip = MapText.MetaTip(meta);
            var label = new TextBlock
            {
                Text = meta.Name,
                ToolTip = tip,
                FontFamily = new FontFamily("Consolas"),
                Style = (Style)FindResource("CradleFieldLabelStyle"),
            };
            var box = new TextBox { Style = (Style)FindResource("CradleTextBoxStyle"), ToolTip = tip, Tag = meta.Name };
            // The placeholder shows only defaults that can be written into META directly; descriptions such as "unknown (see code)" go only in the tooltip.
            var hint = new TextBlock { Text = meta.PrefillValue ?? "", Style = (Style)FindResource("CradleWatermarkStyle") };
            box.TextChanged += (s, e) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var error = new TextBlock { Style = (Style)FindResource("FieldErrorStyle") };

            var boxHost = new Grid();
            boxHost.Children.Add(box);
            boxHost.Children.Add(hint);
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(label);
            row.Children.Add(boxHost);
            row.Children.Add(error);
            MetaRows.Children.Add(row);

            FieldState field = Track(box, error, f => CommitMeta(f, meta));
            _metaRows.Add(new MetaRow(meta, field));
        }
    }

    /// <summary>Commits a META row: changes only this line of comment, one Replace per undo step; an empty value deletes the line.</summary>
    private void CommitMeta(FieldState field, MapElementMetaKey meta)
    {
        CommitElement(field,
            v => MapText.ValidateMetaValue(meta, v.Trim()),
            (e, v) => e.Comment = MapMeta.Set(e.Comment, meta.Name, MapText.MetaLine(meta.Name, v.Trim())));
    }

    private void PopulateSummary(CmapElement element)
    {
        ShowSections(summary: true);
        string text;
        switch (element.Kind)
        {
            case CmapElementKind.Gradation:
                HeaderText.Text = Strings.Map_Gradation;
                SummaryTitle.Text = Strings.Map_GradationReadOnly;
                text = Strings.Map_Key2 + element.Key + "\n"
                    + Strings.Map_PositionX + MapText.Format(element.X) + Strings.Map_Y + MapText.Format(element.Y) + "\n"
                    + Strings.Map_Size + MapText.Format(element.Width) + " x " + MapText.Format(element.Height) + Strings.Map_Cells
                    + "order " + element.Order + ", direction " + element.Direction + "\n"
                    + "colors: " + element.StartColor + " -> " + element.EndColor;
                if (element.Direction == 13)
                    text += "\nslicer: " + element.SlicerColumns + " x " + element.SlicerRows;
                break;
            case CmapElementKind.SubMap:
                HeaderText.Text = Strings.Map_SubMap;
                SummaryTitle.Text = Strings.Map_SubMapReadOnly;
                text = Strings.Map_Target + element.TargetMap + "\n"
                    + Strings.Map_PositionX + MapText.Format(element.X) + Strings.Map_Y + MapText.Format(element.Y) + "\n"
                    + Strings.Map_Base + MapText.Format(element.BaseX) + ", " + MapText.Format(element.BaseY)
                    + "   scale: " + MapText.Format(element.ScaleX) + ", " + MapText.Format(element.ScaleY) + "\n"
                    + "scroll: " + MapText.Format(element.ScrollX) + ", " + MapText.Format(element.ScrollY) + "\n"
                    + "order " + element.Order + ", repeat " + element.RepeatX + " x " + element.RepeatY;
                break;
            default:
                HeaderText.Text = Strings.Map_Joint;
                SummaryTitle.Text = Strings.Map_JointReadOnly;
                text = Strings.Map_Thickness + element.Thickness + ", " + element.Points.Count + Strings.Map_Points
                    + Strings.Map_PositionX + MapText.Format(element.X) + Strings.Map_Y + MapText.Format(element.Y);
                break;
        }
        SummaryText.Text = text;
    }

    // ============ Commit ============

    /// <summary>Entry for focus loss, Enter (single-line boxes) and Escape (revert).</summary>
    private FieldState Track(TextBox box, TextBlock error, Action<FieldState> commit, bool singleLine = true)
    {
        var field = new FieldState(box, error);
        box.LostFocus += (s, e) => commit(field);
        if (singleLine)
        {
            box.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    commit(field);
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    field.Show(field.Shown);
                }
            };
        }
        return field;
    }

    /// <summary>Returns the reference when exactly one element is selected and it is still the bound one; otherwise null.</summary>
    private MapElementRef? CurrentTarget()
    {
        MapEditSession? session = _session;
        if (session == null || _element == null || session.Selection.Count != 1) return null;
        MapElementRef selected = session.Selection[0];
        return ReferenceEquals(selected.Element, _element.Value.Element) ? selected : null;
    }

    private void CommitElement(FieldState field, Func<string, string?> validate, Action<CmapElement, string> apply)
    {
        MapEditSession? session = _session;
        if (_populating || session == null || !field.Dirty) return;
        MapElementRef? target = CurrentTarget();
        if (target == null) return;

        string text = field.Text;
        string? error = validate(text);
        if (error != null)
        {
            field.SetError(error);
            return;
        }
        if (!TryApply(field, () => session.Replace(target.Value, e => apply(e, text)))) return;
        if (field.Dirty) Populate();
    }

    private void CommitLayer(FieldState field, Func<string, string?> validate, Action<CmapLayer, string> apply)
    {
        MapEditSession? session = _session;
        if (_populating || session == null || !field.Dirty) return;
        if (_layerIndex < 0 || _layerIndex >= session.Document.Layers.Count) return;

        string text = field.Text;
        string? error = validate(text);
        if (error != null)
        {
            field.SetError(error);
            return;
        }
        int index = _layerIndex;
        if (!TryApply(field, () => session.UpdateLayer(index, layer => apply(layer, text)))) return;
        if (field.Dirty) Populate();
    }

    private void CommitMap(FieldState field, Func<string, string?> validate, Action<CmapDocument, string> apply)
    {
        MapEditSession? session = _session;
        if (_populating || session == null || !field.Dirty) return;

        string text = field.Text;
        string? error = validate(text);
        if (error != null)
        {
            field.SetError(error);
            return;
        }
        if (!TryApply(field, () => session.UpdateMap(document => apply(document, text)))) return;
        if (field.Dirty) Populate();
    }

    /// <summary>A label point key is "type prefix + name"; losing focus in the name box changes only the key, and the type dropdown is handled separately.</summary>
    private void CommitLabelKey()
    {
        MapElementRef? target = CurrentTarget();
        if (_populating || !_labelKeySuffix.Dirty || target == null) return;

        LabelKind kind = MapText.KindOf(target.Value.Element.Key);
        if (kind == LabelKind.Start) return;

        string text = _labelKeySuffix.Text;
        string key = MapText.PrefixOf(kind) + text;
        if (kind != LabelKind.Other && text.Length == 0)
        {
            _labelKeySuffix.SetError(Strings.Map_EnterANameAfter + MapText.PrefixOf(kind) + Strings.Map_Symbol6);
            return;
        }
        string? error = MapText.ValidateKey(key);
        if (error != null)
        {
            _labelKeySuffix.SetError(error);
            return;
        }
        if (!TryApply(_labelKeySuffix, () => _session!.Replace(target.Value, e => e.Key = key))) return;
        if (_labelKeySuffix.Dirty) Populate();
    }

    /// <summary>When the session refuses (such as the target no longer existing), shows the reason under the field instead of throwing into VS.</summary>
    private static bool TryApply(FieldState field, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (InvalidOperationException ex)
        {
            field.SetError(ex.Message);
            return false;
        }
    }

    private void OnChipRotationChanged(object sender, SelectionChangedEventArgs e)
    {
        MapElementRef? target = CurrentTarget();
        if (_populating || _session == null || target == null || ChipRotationBox.SelectedIndex < 0) return;

        int value = ChipRotationBox.SelectedIndex;
        try
        {
            _session.Replace(target.Value, element =>
            {
                int old = element.Rotation;
                element.Rotation = value;
                // Odd rotations swap the image's width and height, and the visual size follows.
                if (((old ^ value) & 1) != 0)
                    (element.VisualWidth, element.VisualHeight) = (element.VisualHeight, element.VisualWidth);
            });
        }
        catch (InvalidOperationException)
        {
        }
        Populate();
    }

    private void OnElementFlipClick(object sender, RoutedEventArgs e)
    {
        MapElementRef? target = CurrentTarget();
        if (_session == null || target == null) return;

        bool flip = ElementFlipBox.IsChecked == true;
        string? error = null;
        try
        {
            // Flipped with opacity 0 makes the file invalid (CmapDocument.Validate), so flipping raises it to 1.
            _session.Replace(target.Value, element =>
            {
                element.Flip = flip;
                if (flip && element.Opacity == 0) element.Opacity = 1;
            });
        }
        catch (InvalidOperationException ex)
        {
            error = ex.Message;
        }
        Populate();
        if (error != null) SetError(ElementImageError, error);
    }

    private void OnLabelTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        MapElementRef? target = CurrentTarget();
        if (_populating || _session == null || target == null || LabelTypeBox.SelectedIndex < 0) return;

        CmapElement current = target.Value.Element;
        LabelKind oldKind = MapText.KindOf(current.Key);
        var newKind = (LabelKind)LabelTypeBox.SelectedIndex;
        if (newKind == oldKind) return;

        string name = MapText.SuffixOf(current.Key, oldKind);
        if (name.Length == 0) name = "new";
        string key = newKind == LabelKind.Start ? "start" : MapText.PrefixOf(newKind) + name;
        string? error = newKind == LabelKind.Start ? null : MapText.ValidateKey(key);
        if (error == null)
        {
            try
            {
                _session.Replace(target.Value, element =>
                {
                    element.Key = key;
                    // Leaving the door type removes the goto / aim / is_out lines.
                    if (oldKind == LabelKind.Door && newKind != LabelKind.Door)
                        element.Comment = MapMeta.StripDoorLines(element.Comment);
                });
            }
            catch (InvalidOperationException ex)
            {
                error = ex.Message;
            }
        }
        Populate();
        if (error != null) SetError(_labelKeySuffix.Error, error);
    }

    private void OnDoorAimChanged(object sender, SelectionChangedEventArgs e)
    {
        MapElementRef? target = CurrentTarget();
        if (_populating || _session == null || target == null || DoorAimBox.SelectedIndex < 0) return;

        string? aim = AimValues[DoorAimBox.SelectedIndex];
        try
        {
            _session.Replace(target.Value, element =>
                element.Comment = MapMeta.Set(element.Comment, "aim", aim == null ? null : "aim " + aim));
        }
        catch (InvalidOperationException)
        {
        }
        Populate();
    }

    private void OnDoorOutClick(object sender, RoutedEventArgs e)
    {
        MapElementRef? target = CurrentTarget();
        if (_session == null || target == null) return;

        string? line = DoorOutBox.IsChecked == true ? "is_out 1" : null;
        try
        {
            _session.Replace(target.Value, element => element.Comment = MapMeta.Set(element.Comment, "is_out", line));
        }
        catch (InvalidOperationException)
        {
        }
        Populate();
    }

    private void OnLayerMetaClick(object sender, RoutedEventArgs e)
    {
        MapEditSession? session = _session;
        if (session == null || _layerIndex < 0 || _layerIndex >= session.Document.Layers.Count) return;

        // Name → the line written into META. When a line with the same name already exists (such as background 2), unchecking deletes it.
        (string key, string line) = sender switch
        {
            _ when sender == LayerBackgroundBox => ("background", "background"),
            _ when sender == LayerGroundBox => ("ground", "ground"),
            _ when sender == LayerOvertopBox => ("overtop", "overtop 1"),
            _ when sender == LayerLightBox => ("light", "light"),
            _ when sender == LayerNoDrawBox => ("no_draw", "no_draw 1"),
            _ => ("fake", "fake"),
        };
        bool on = ((CheckBox)sender).IsChecked == true;
        int index = _layerIndex;
        try
        {
            session.UpdateLayer(index, layer => layer.Comment = MapMeta.Set(layer.Comment, key, on ? line : null));
        }
        catch (InvalidOperationException)
        {
        }
        Populate();
    }

    private void OnDeleteSelection(object sender, RoutedEventArgs e)
    {
        MapEditSession? session = _session;
        if (session == null || session.Selection.Count == 0) return;
        session.Remove(session.Selection.ToArray());
    }

    private void OnAddEnterEvent(object sender, RoutedEventArgs e)
        => MapEventRequested?.Invoke(this, new MapEventRequestEventArgs(MapEventKind.Enter, null));

    private void OnAddCheckEvent(object sender, RoutedEventArgs e) => RequestLabelEvent(MapEventKind.Check);

    private void OnAddStandEvent(object sender, RoutedEventArgs e) => RequestLabelEvent(MapEventKind.Stand);

    // C# event of the selected label point. When another layer has a label point with the same key, written as "layerName..key" (at runtime a bare key takes the first match); otherwise just the key.
    private void RequestLabelEvent(MapEventKind kind)
    {
        MapElementRef? target = CurrentTarget();
        MapEditSession? session = _session;
        if (target == null || session == null) return;

        CmapElement element = target.Value.Element;
        if (element.Kind != CmapElementKind.LabelPoint || element.Key.Length == 0) return;

        var layers = session.Document.Layers;
        bool shared = false;
        for (int i = 0; i < layers.Count; i++)
        {
            if (i == target.Value.LayerIndex) continue;
            foreach (CmapElement other in layers[i].Elements)
            {
                if (other.Kind == CmapElementKind.LabelPoint && other.Key == element.Key)
                    shared = true;
            }
        }

        string key = shared && target.Value.LayerIndex >= 0 && target.Value.LayerIndex < layers.Count
            ? layers[target.Value.LayerIndex].Name + ".." + element.Key
            : element.Key;
        MapEventRequested?.Invoke(this, new MapEventRequestEventArgs(kind, key));
    }

    /// <summary>Hint about problems with a picture element; null when there are none. Mod images (res:) get their own explanation, spelling out the cases the game skips.</summary>
    private static string? ImageProblem(CmapElement element, MapChipInfo? info)
    {
        if (!CmapImageSource.IsModImage(element.Image))
            return info == null ? Strings.Map_NotFoundInTheChipCatalog : null;
        if (element.Kind == CmapElementKind.Chip)
            return Strings.Map_ModImagesCanOnlyBePlaced;
        if (info == null)
            return Strings.Map_FileNotFoundInTheProject;
        if (info.Width > CmapImageSource.MaxModImageSize || info.Height > CmapImageSource.MaxModImageSize)
            return Strings.Map_TheImageIs + info.Width + "x" + info.Height + Strings.Map_PixelsTheGameSkipsPicturesLarger
                + CmapImageSource.MaxModImageSize + "x" + CmapImageSource.MaxModImageSize + Strings.Map_Symbol4;
        return null;
    }

    private static void SetError(TextBlock block, string? message)
    {
        block.Text = message ?? "";
        block.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ============ Input box state ============

    /// <summary>One row of the META form: the key's definition and its input box.</summary>
    private sealed class MetaRow
    {
        public MetaRow(MapElementMetaKey meta, FieldState field)
        {
            Meta = meta;
            Field = field;
        }

        public MapElementMetaKey Meta { get; }

        public FieldState Field { get; }
    }

    /// <summary>An input box and the error line below it. Shown is the text last refreshed from the session; differing from the current text means uncommitted.</summary>
    private sealed class FieldState
    {
        public FieldState(TextBox box, TextBlock error)
        {
            Box = box;
            Error = error;
        }

        public TextBox Box { get; }

        public TextBlock Error { get; }

        public string Shown { get; private set; } = "";

        public string Text => Box.Text;

        public bool Dirty => Box.Text != Shown;

        public void Show(string text)
        {
            Shown = text;
            Box.Text = text;
            SetError(null);
        }

        public void SetError(string? message) => MapInspectorPanel.SetError(Error, message);
    }

}

/// <summary>Label point type, decided by the key prefix. Values follow the order of the type dropdown.</summary>
internal enum LabelKind
{
    Start = 0,
    Door = 1,
    Event = 2,
    Walk = 3,
    Other = 4,
}

/// <summary>Validation and formatting shared by the map editor panels.</summary>
internal static class MapText
{
    private static readonly Regex KeyPattern = new Regex(@"^[A-Za-z0-9_-][A-Za-z0-9_.-]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex ColorPattern = new Regex(@"^[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?\z", RegexOptions.CultureInvariant);

    /// <summary>Key rules same as <see cref="MapFormat"/>: ASCII letters, digits, _ - ., not starting with ., at most 255 bytes in UTF-8.</summary>
    public static string? ValidateKey(string key)
    {
        if (key.Length == 0) return Strings.Map_KeyCannotBeEmpty;
        if (!KeyPattern.IsMatch(key)) return Strings.Map_UseOnlyLettersDigitsAndNot;
        if (Encoding.UTF8.GetByteCount(key) > 255) return Strings.Map_KeyIsLongerThan255Bytes;
        return null;
    }

    public static string? ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Strings.Map_NameCannotBeEmpty;
        if (Encoding.UTF8.GetByteCount(name) > 255) return Strings.Map_NameIsLongerThan255Bytes;
        return null;
    }

    /// <summary>META and script: at most 65535 bytes in UTF-8.</summary>
    public static string? ValidateLong(string text)
        => Encoding.UTF8.GetByteCount(MapMeta.Normalize(text)) > 65535 ? Strings.Map_TextIsLongerThan65535Bytes : null;

    public static string? ValidateColor(string text, bool allowAlpha)
    {
        string digits = text.Trim();
        if (digits.StartsWith("#", StringComparison.Ordinal)) digits = digits.Substring(1);
        bool ok = ColorPattern.IsMatch(digits) && (digits.Length == 6 || (allowAlpha && digits.Length == 8));
        if (ok) return null;
        return allowAlpha ? Strings.Map_UseRRGGBBOrRRGGBBAA : Strings.Map_UseRRGGBB;
    }

    /// <summary>Layer colors are stored as #RRGGBBAA; alpha is FF when only RRGGBB is given.</summary>
    public static string NormalizeLayerColor(string text)
    {
        string digits = text.Trim();
        if (digits.StartsWith("#", StringComparison.Ordinal)) digits = digits.Substring(1);
        if (digits.Length == 6) digits += "FF";
        return CmapDocument.NormalizeColor("#" + digits);
    }

    public static string? ValidateNumber(string text, double min, double max, string what)
    {
        if (!TryParse(text, out double value)) return Strings.Map_EnterANumber;
        if (value < min || value > max) return what + Strings.Map_MustBeBetween + min + Strings.Map_And + max + Strings.Map_Symbol7;
        return null;
    }

    public static string? ValidateInt(string text, int min, int max, string what)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            return Strings.Map_EnterAWholeNumber;
        if (value < min || value > max) return what + Strings.Map_MustBeBetween + min + Strings.Map_And + max + Strings.Map_Symbol7;
        return null;
    }

    public static float ToFloat(string text) => (float)double.Parse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);

    public static int ToInt(string text) => int.Parse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);

    public static string Format(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static bool TryParse(string text, out double value)
    {
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && !double.IsNaN(value) && !double.IsInfinity(value);
    }

    /// <summary>
    /// META value: a single line only, validated by type. Rules match the runtime MapElementLp.TryConvert; on mismatch the game only warns in the log and keeps the default.
    /// An empty value means deleting the line and is not validated.
    /// </summary>
    public static string? ValidateMetaValue(MapElementMetaKey meta, string value)
    {
        if (value.IndexOfAny(new[] { '\r', '\n' }) >= 0) return Strings.Map_UseOneLine;
        if (value.Length == 0) return null;
        if (meta.IsWholeNumber)
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ? null : Strings.Map_EnterAWholeNumber;
        if (meta.IsZeroOneBool)
            return IsZeroOneText(value) ? null : Strings.Map_Enter01TrueOrFalse;
        if (meta.EnumValues is { } choices)
            return choices.Accepts(value) ? null : Strings.Map_EnterOneOf + string.Join(Strings.Map_Symbol5, choices.Members) + Strings.Map_Symbol4;
        if (meta.IsNumber && !TryParse(value, out _)) return Strings.Map_EnterANumber;
        return null;
    }

    /// <summary>Same as the runtime: 0 and 1 only as written, true and false case-insensitive.</summary>
    private static bool IsZeroOneText(string text)
        => text == "0" || text == "1"
            || text.Equals("true", StringComparison.OrdinalIgnoreCase)
            || text.Equals("false", StringComparison.OrdinalIgnoreCase);

    /// <summary>One META line "key value"; null when the value is empty, meaning delete the line.</summary>
    public static string? MetaLine(string name, string value) => value.Length == 0 ? null : name + " " + value;

    public static string MetaTip(MapElementMetaKey meta)
    {
        string meaning = meta.Meaning.Length == 0 ? Strings.Map_NoDescription : meta.Meaning;
        // The type name of a mod bool says bool(0/1), but both spellings are accepted; the hint says so, so users don't think only 0 and 1 work.
        string accepts = meta.IsZeroOneBool ? Strings.Map_Accepts01OrTrueFalse
            : meta.EnumValues != null ? Strings.Map_AcceptsAMemberNameAnyCase
            : "";
        return meaning + "\ntype: " + meta.Type + "\ndefault: " + meta.Default + accepts;
    }

    public static LabelKind KindOf(string key)
    {
        if (key == "start") return LabelKind.Start;
        if (key.StartsWith("ExitD_", StringComparison.Ordinal)) return LabelKind.Door;
        if (key.StartsWith("Ev_", StringComparison.Ordinal)) return LabelKind.Event;
        if (key.StartsWith("WalkDecline_", StringComparison.Ordinal)) return LabelKind.Walk;
        return LabelKind.Other;
    }

    public static string PrefixOf(LabelKind kind) => kind switch
    {
        LabelKind.Door => "ExitD_",
        LabelKind.Event => "Ev_",
        LabelKind.Walk => "WalkDecline_",
        _ => "",
    };

    public static string SuffixOf(string key, LabelKind kind)
    {
        string prefix = PrefixOf(kind);
        if (kind == LabelKind.Start) return "";
        return key.StartsWith(prefix, StringComparison.Ordinal) ? key.Substring(prefix.Length) : key;
    }
}

/// <summary>META lines in comment (one "key value" per line). Changes only lines with matching keys; other lines stay as is.</summary>
internal static class MapMeta
{
    public static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    public static bool Has(string text, string key)
        => Split(text).Any(line => FirstToken(line) == key);

    /// <summary>Returns the key's value (key and surrounding whitespace removed); null when the line doesn't exist.</summary>
    public static string? Value(string text, string key)
    {
        foreach (string line in Split(text))
        {
            if (FirstToken(line) == key) return line.TrimStart().Substring(key.Length).Trim();
        }
        return null;
    }

    /// <summary>Deletes all lines with key key; when line is not null, inserts it at the position of the first original line (appends when none).</summary>
    public static string Set(string text, string key, string? line)
    {
        List<string> lines = Split(text);
        int at = lines.FindIndex(l => FirstToken(l) == key);
        lines.RemoveAll(l => FirstToken(l) == key);
        if (line != null)
        {
            if (at < 0 || at > lines.Count) at = lines.Count;
            lines.Insert(at, line);
        }
        return string.Join("\n", lines);
    }

    /// <summary>LPs other than the door type should not have goto / aim / is_out.</summary>
    public static string StripDoorLines(string text)
        => Set(Set(Set(text, "goto", null), "aim", null), "is_out", null);

    private static List<string> Split(string text)
    {
        var lines = Normalize(text).Split('\n').ToList();
        if (text.Length == 0) lines.Clear();
        return lines;
    }

    private static string FirstToken(string line)
    {
        string t = line.TrimStart();
        int i = 0;
        while (i < t.Length && !char.IsWhiteSpace(t[i])) i++;
        return t.Substring(0, i);
    }
}
