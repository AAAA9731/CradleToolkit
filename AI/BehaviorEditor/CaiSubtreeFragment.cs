#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>Clipboard format of a subtree (JSON). Ids are reassigned on paste, so ids here are only valid within the fragment.</summary>
public sealed class CaiSubtreeFragment
{
    public const string FormatName = "cl.ai.subtree";
    public const int CurrentVersion = 1;

    static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
    {
        NullValueHandling = NullValueHandling.Ignore,
        MissingMemberHandling = MissingMemberHandling.Ignore,
        DateParseHandling = DateParseHandling.None,
    };

    [JsonProperty("format")]
    public string Format { get; set; } = FormatName;

    [JsonProperty("version")]
    public int Version { get; set; } = CurrentVersion;

    [JsonProperty("root")]
    public string Root { get; set; } = string.Empty;

    [JsonProperty("nodes")]
    public List<CaiNode> Nodes { get; set; } = new List<CaiNode>();

    /// <summary>Takes the nodes in <paramref name="ids"/> (in tree order), rooted at <paramref name="rootId"/>.</summary>
    public static string Create(string rootId, IEnumerable<CaiNode> treeNodes, HashSet<string> ids)
    {
        var fragment = new CaiSubtreeFragment { Root = rootId };
        foreach (CaiNode node in treeNodes)
            if (ids.Contains(node.Id)) fragment.Nodes.Add(node);
        return JsonConvert.SerializeObject(fragment, Formatting.Indented, Settings);
    }

    /// <summary>Parses clipboard text. Returns false when the format is wrong, ids are missing or duplicated, or the root is not in the fragment.</summary>
    public static bool TryParse(string? json, out CaiSubtreeFragment? fragment, out string error)
    {
        fragment = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "The clipboard has no .cai subtree.";
            return false;
        }

        try
        {
            fragment = JsonConvert.DeserializeObject<CaiSubtreeFragment>(json!, Settings);
        }
        catch (JsonException ex)
        {
            error = "The clipboard has no .cai subtree (" + ex.Message + ").";
            return false;
        }

        if (fragment == null || fragment.Format != FormatName || fragment.Version != CurrentVersion)
        {
            fragment = null;
            error = "The clipboard has no .cai subtree.";
            return false;
        }

        fragment.Nodes ??= new List<CaiNode>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (CaiNode node in fragment.Nodes)
        {
            node.Ports ??= new Dictionary<string, Newtonsoft.Json.Linq.JToken>(StringComparer.Ordinal);
            node.Children ??= new List<string>();
            if (string.IsNullOrEmpty(node.Id) || !ids.Add(node.Id))
            {
                fragment = null;
                error = "The copied subtree has a missing or duplicate node id.";
                return false;
            }
        }

        if (!ids.Contains(fragment.Root))
        {
            fragment = null;
            error = "The copied subtree has no root node.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
