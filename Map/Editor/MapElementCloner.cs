using System;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Editor;

/// <summary>Copies all public properties and lists of a <see cref="CmapElement"/>; joint points are copied one by one, so changing the clone's points doesn't affect the original.</summary>
public static class MapElementCloner
{
    public static CmapElement Clone(CmapElement source)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));

        var copy = new CmapElement
        {
            Kind = source.Kind,
            Id = source.Id,
            Image = source.Image,
            X = source.X,
            Y = source.Y,
            Rotation = source.Rotation,
            Flip = source.Flip,
            Opacity = source.Opacity,
            PatternId = source.PatternId,
            Key = source.Key,
            Width = source.Width,
            Height = source.Height,
            FocusX = source.FocusX,
            FocusY = source.FocusY,
            Command = source.Command,
            Comment = source.Comment,
            Order = source.Order,
            Direction = source.Direction,
            StartColor = source.StartColor,
            EndColor = source.EndColor,
            SlicerColumns = source.SlicerColumns,
            SlicerRows = source.SlicerRows,
            TargetMap = source.TargetMap,
            BaseX = source.BaseX,
            BaseY = source.BaseY,
            ScaleX = source.ScaleX,
            ScaleY = source.ScaleY,
            ScrollX = source.ScrollX,
            ScrollY = source.ScrollY,
            RepeatX = source.RepeatX,
            RepeatY = source.RepeatY,
            IntervalX = source.IntervalX,
            IntervalY = source.IntervalY,
            CameraLength = source.CameraLength,
            Thickness = source.Thickness,
            VisualWidth = source.VisualWidth,
            VisualHeight = source.VisualHeight,
            Color = source.Color,
            Label = source.Label,
        };
        copy.InternalX.AddRange(source.InternalX);
        copy.InternalY.AddRange(source.InternalY);
        copy.Levels.AddRange(source.Levels);
        foreach (CmapJointPoint point in source.Points)
            copy.Points.Add(new CmapJointPoint { X = point.X, Y = point.Y, ChipId = point.ChipId });
        return copy;
    }
}
