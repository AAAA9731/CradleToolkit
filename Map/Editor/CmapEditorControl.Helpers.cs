using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Editor;

public partial class CmapEditorControl
{
    private static bool IsImageElement(CmapElementKind kind)
        => kind == CmapElementKind.Chip || kind == CmapElementKind.Picture;

    private static string ElementKindName(CmapElementKind kind)
    {
        switch (kind)
        {
            case CmapElementKind.Chip: return "Chip";
            case CmapElementKind.Picture: return "Picture";
            case CmapElementKind.LabelPoint: return "Label Point (LP)";
            case CmapElementKind.Gradation: return "Gradation (GRD)";
            case CmapElementKind.SubMap: return "Sub-map (SM)";
            case CmapElementKind.Joint: return "Joint";
            default: return kind.ToString();
        }
    }

    private static string ElementPrefix(CmapElementKind kind)
    {
        switch (kind)
        {
            case CmapElementKind.LabelPoint: return "lp";
            case CmapElementKind.Gradation: return "grd";
            case CmapElementKind.SubMap: return "sm";
            default: return kind.ToString().ToLowerInvariant();
        }
    }

    private static string ElementGlyph(CmapElementKind kind)
    {
        switch (kind)
        {
            case CmapElementKind.Chip: return "■";
            case CmapElementKind.Picture: return "▰";
            case CmapElementKind.LabelPoint: return "▣";
            case CmapElementKind.Gradation: return "◩";
            case CmapElementKind.SubMap: return "▧";
            case CmapElementKind.Joint: return "⌁";
            default: return "·";
        }
    }

    private static string DefaultElementColor(CmapElementKind kind)
    {
        switch (kind)
        {
            case CmapElementKind.Chip: return "#5B6477";
            case CmapElementKind.Picture: return "#B68A5A";
            case CmapElementKind.LabelPoint: return "#4B9B77";
            case CmapElementKind.Gradation: return "#8874B8AA";
            case CmapElementKind.SubMap: return "#4A83A8";
            case CmapElementKind.Joint: return "#E0A048";
            default: return "#7F7F7F";
        }
    }

    private static string DefaultElementLabel(CmapElement element)
    {
        if (IsImageElement(element.Kind)) return Path.GetFileNameWithoutExtension(element.Image);
        if (element.Kind == CmapElementKind.SubMap) return element.TargetMap;
        if (element.Kind == CmapElementKind.Joint) return "Joint";
        return element.Key;
    }

    private static string RuntimeKey(CmapElement element)
    {
        if (IsImageElement(element.Kind)) return element.Image;
        if (element.Kind == CmapElementKind.SubMap) return element.TargetMap;
        return element.Key;
    }

    private static string Pair(float x, float y) => F(x) + "," + F(y);
    private static string FloatList(IEnumerable<float> values) => string.Join(",", values.Select(F));

    private static bool TryPair(string value, out float x, out float y)
    {
        x = y = 0;
        string[] fields = (value ?? "").Split(',');
        return fields.Length == 2 && TryFloat(fields[0].Trim(), out x) && TryFloat(fields[1].Trim(), out y);
    }

    private static bool TryInts(string value, int count, out int[] values)
    {
        string[] fields = (value ?? "").Split(',');
        values = new int[count];
        if (fields.Length != count) return false;
        for (int i = 0; i < count; i++)
            if (!int.TryParse(fields[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i])) return false;
        return true;
    }

    private static bool TryReplaceFloatList(ICollection<float> target, string text)
    {
        var parsed = new List<float>();
        if (!string.IsNullOrWhiteSpace(text))
        {
            foreach (string field in text.Split(','))
            {
                if (!TryFloat(field.Trim(), out float value)) return false;
                parsed.Add(value);
            }
        }
        target.Clear();
        foreach (float value in parsed) target.Add(value);
        return true;
    }

    private static bool TryReplaceJointPoints(ICollection<CmapJointPoint> target, string text)
    {
        var parsed = new List<CmapJointPoint>();
        string[] lines = (text ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string line in lines)
        {
            string[] fields = line.Split(',');
            if (fields.Length < 2 || fields.Length > 3
                || !TryFloat(fields[0].Trim(), out float x) || !TryFloat(fields[1].Trim(), out float y)) return false;
            parsed.Add(new CmapJointPoint { X = x, Y = y, ChipId = fields.Length == 3 ? fields[2].Trim() : "" });
        }
        target.Clear();
        foreach (CmapJointPoint point in parsed) target.Add(point);
        return true;
    }

    private static void ReplaceLines(ICollection<string> target, string text)
    {
        target.Clear();
        foreach (string line in (text ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            target.Add(line);
    }

    private static string FormatMeshRects(IEnumerable<CmapMeshRect> values)
        => string.Join(Environment.NewLine, values.Select(value => value.Index + "," + Pair(value.X, value.Y)
            + "," + F(value.Width) + "," + F(value.Height)));

    private static bool TryReplaceMeshRects(ICollection<CmapMeshRect> target, string text)
    {
        var parsed = new List<CmapMeshRect>();
        foreach (string line in (text ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Split(',');
            if (fields.Length != 5 || !int.TryParse(fields[0].Trim(), out int index)
                || !TryFloat(fields[1].Trim(), out float x) || !TryFloat(fields[2].Trim(), out float y)
                || !TryFloat(fields[3].Trim(), out float width) || !TryFloat(fields[4].Trim(), out float height)) return false;
            parsed.Add(new CmapMeshRect { Index = index, X = x, Y = y, Width = width, Height = height });
        }
        target.Clear();
        foreach (CmapMeshRect value in parsed) target.Add(value);
        return true;
    }
}
