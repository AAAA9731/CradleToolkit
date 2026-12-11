using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using CradleLoader.Addons.Authoring;
using CradleLoader.Magic.Authoring;
using CradleLoader.Map.Authoring;
using CradleLoader.Particles;
using CradleToolkit;
using CradleToolkit.Addons.Generation;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.AI.Generation;
using CradleToolkit.AI.Npc;
using CradleToolkit.Crafting;
using CradleToolkit.Cui;
using CradleToolkit.Cui.CuiVisualEditor;
using CradleToolkit.Lang;
using CradleToolkit.Localization;
using CradleToolkit.Magic;
using CradleToolkit.Magic.CodeBehind;
using CradleToolkit.Magic.Generation;
using CradleToolkit.Map.Editor;
using CradleToolkit.Map.Generation;
using CradleToolkit.Mod;
using CradleToolkit.Particles.Generation;
using CradleToolkit.Res.Cres;

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = new UTF8Encoding(false);
try
{
    var request = JsonSerializer.Deserialize<Request>(Console.In.ReadToEnd(), json)
        ?? throw new InvalidDataException("The toolkit request is empty.");
    Strings.Culture = CultureInfo.GetCultureInfo(request.Language?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true ? "zh-Hans" : "en");
    object result = request.Action switch
    {
        "generate" => (request.Items ?? []).Select(file => Generate(file.Path, ExistingNamespace(file.Path, file.Namespace))).ToArray(),
        "manifest" => Manifest(request.Path!),
        "settings" => Settings(request.Path!, request.GameDirectory, request.Deploy),
        "companion" => Companion(request.Path!, ExistingNamespace(request.Path!, request.Namespace ?? ""), request.Callback, request.Marker),
        "identifier" => new { identifier = CSharpLiteral.SanitizeIdentifier(request.Path!) },
        _ => throw new InvalidOperationException("Unknown toolkit command.")
    };
    Console.Write(JsonSerializer.Serialize(result, json));
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    Environment.ExitCode = 1;
}

static FileResult Generate(string path, string ns)
{
    var diagnostics = new List<Problem>();
    var sections = Array.Empty<Section>();
    string? generated = null;
    string? source = null;
    void Report(string message, bool isError, int line) => diagnostics.Add(new(message, isError, line, 0));
    void Warn(string message) => Report(message, false, 0);
    try
    {
        source = File.ReadAllText(path);
        var effectWarnings = new List<(string Message, int Line)>();
        generated = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cui" => CradleCuiGenerator.GenerateCSharp(path, source, ns),
            ".clang" => CradleLangGenerator.GenerateCSharp(path, source, ns, Report),
            ".cres" => CradleCresGenerator.GenerateCSharp(path, source, ns, Report),
            ".ceffect" => Effect(),
            ".cmap" => CradleCmapGenerator.Build(path, source, CompanionNamespace(path, ns)),
            ".cmapc" => CradleCmapcGenerator.Build(path, source, ns),
            ".cnpc" => CradleCnpcGenerator.Build(path, source, ns, Warn),
            ".cai" => CradleCaiGenerator.Build(path, source, ns, Report),
            ".cmagic" => CradleMagicGenerator.Build(path, source, CompanionNamespace(path, ns)),
            ".citem" => new CradleItemGenerator().Build(path, source, CompanionNamespace(path, ns), Warn),
            ".cplugin" => new CradlePluginGenerator().Build(path, source, CompanionNamespace(path, ns), Warn),
            ".cskill" => new CradleSkillGenerator().Build(path, source, CompanionNamespace(path, ns), Warn),
            ".cct" => CradleCctGenerator.Build(path, source, ns),
            ".cminfo" => CheckManifest(),
            _ => throw new InvalidOperationException($"Unsupported file type: {path}")
        };

        string Effect()
        {
            sections = CEffectSyntax.Parse(source, Path.GetFileName(path)).Sections
                .Select(s => new Section(s.Key, s.Kind.ToString(), s.Line)).ToArray();
            string code = CradleCEffectGenerator.Build(path, source, ns, effectWarnings);
            foreach (var warning in effectWarnings)
                Report(warning.Message, false, warning.Line);
            return code;
        }

        string? CheckManifest()
        {
            try { Manifest(path); }
            catch (Exception error) when (error is FormatException or InvalidDataException) { Report(error.Message, true, 0); }
            return null;
        }
    }
    catch (Exception error)
    {
        var (line, column) = GeneratorOutput.Locate(error);
        diagnostics.Add(new(error.Message, true, line, column));
    }

    string? output = null;
    if (source != null && GeneratedNameClash.OutputNameOf(path) != null)
    {
        Problem? error = diagnostics.Find(item => item.IsError);
        output = error != null
            ? GeneratorOutput.Failed(Path.GetFileName(path), source, error.Message)
            : GeneratorOutput.WithHashLine(source, generated!);
    }
    return new(path, output, source != null ? GeneratorOutput.SourceHash(source) : null, diagnostics, sections);
}

static object Manifest(string path)
{
    ModAbout mod = ModAbout.Load(path) ?? throw new FileNotFoundException("Main.cminfo is missing.", path);
    if (ModRules.CheckId(mod.Id) is { } idProblem)
        throw new InvalidDataException(idProblem);
    if (!ModRules.IsVersion(mod.Version))
        throw new InvalidDataException(string.Format(Strings.Mod_VersionIsNotASemanticVersion, mod.Version));
    return new { id = mod.Id, version = mod.Version };
}

static string CompanionNamespace(string path, string ns) => CuiViewModelSync.NamespaceOf(path + ".cs") ?? ns;

static string ExistingNamespace(string path, string ns)
{
    string output = path + ".g.cs";
    if (CuiViewModelSync.NamespaceOf(output) is not { } previous)
        return ns;
    string suffix = Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cmapc" => ".CmapcGenerated",
        ".cct" => ".CctGenerated",
        _ => ""
    };
    return suffix.Length != 0 && previous.EndsWith(suffix, StringComparison.Ordinal)
        ? previous[..^suffix.Length] : previous;
}

static object Companion(string path, string ns, string? callback, string? marker)
{
    if (AddonDocumentFiles.TryKindOf(path, out AddonDocumentKind kind))
    {
        string defaultCallback = AddonCodeBehind.CallbackNameOf(kind);
        string method = callback ?? defaultCallback;
        bool allowed = method == defaultCallback
            || kind == AddonDocumentKind.Item && method is "OnEat" or "OnExplode"
            || kind == AddonDocumentKind.Skill && method == "OnTrigger";
        if (!allowed) throw new InvalidDataException("This definition does not support the selected callback.");
        var (file, line) = AddonCodeBehind.Ensure(path, CompanionNamespace(path, ns), kind, method);
        return new { path = file, line };
    }
    string companion = path + ".cs";
    if (path.EndsWith(".cmagic", StringComparison.OrdinalIgnoreCase))
    {
        string name = MagicFileGroup.ClassNameOf(path);
        MagicCodeBehindSync.EnsureFile(companion, CompanionNamespace(path, ns), name);
        MagicCodeBehindSync.EnsureRunMethod(companion, CompanionNamespace(path, ns), name);
    }
    else if (path.EndsWith(".cui", StringComparison.OrdinalIgnoreCase))
    {
        using (var stream = File.Exists(companion) ? null : new FileStream(companion, FileMode.CreateNew))
        {
            if (stream != null)
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(true));
                writer.Write(CradleCuiGenerator.GenerateCodeBehindSkeleton(path, ns));
            }
        }
        CuiCodeBehindSync.EnsureAllHandlerStubs(path, companion);
    }
    else if (path.EndsWith(".cmap", StringComparison.OrdinalIgnoreCase))
    {
        string name = MapCodeBehind.ClassNameOf(path);
        if (!File.Exists(companion))
        {
            using var stream = new FileStream(companion, FileMode.CreateNew);
            using var writer = new StreamWriter(stream, new UTF8Encoding(true));
            writer.Write(MapCodeBehind.Skeleton(string.IsNullOrWhiteSpace(ns) ? MapCodeBehind.FallbackNamespace : ns, name, Path.GetFileName(path)));
        }
        string text = File.ReadAllText(companion);
        int line = MapCodeBehind.ClassLine(text, name);
        if (callback is "Enter" or "Check" or "Stand")
        {
            var eventKind = Enum.Parse<MapEventKind>(callback);
            CmapDocument map = CmapDocument.Parse(File.ReadAllText(path), Path.GetFileName(path));
            if (eventKind != MapEventKind.Enter && (string.IsNullOrWhiteSpace(marker) || MapCodeBehind.CanonicalLabel(map, marker) == null))
                throw new InvalidDataException("The map event requires an existing label point key.");
            string updated = MapCodeBehind.AddEvent(text, name, eventKind, marker, out line,
                label => MapCodeBehind.CanonicalLabel(map, label));
            if (updated != text)
                ProjectFileText.Write(companion, updated);
        }
        return new { path = companion, line };
    }
    else
    {
        throw new InvalidDataException("This file type has no C# companion command.");
    }
    return new { path = companion, line = 1 };
}

static object Settings(string project, string? gameDirectory, bool? deploy)
{
    string settingsPath = project + ".user";
    XDocument document = File.Exists(settingsPath)
        ? XDocument.Load(settingsPath, LoadOptions.PreserveWhitespace)
        : new XDocument(new XElement("Project"));
    XElement root = document.Root ?? throw new InvalidDataException("Invalid MSBuild user settings.");
    if (root.Name.LocalName != "Project")
        throw new InvalidDataException("Invalid MSBuild user settings.");
    XNamespace ns = root.Name.Namespace;
    var groups = root.Elements(ns + "PropertyGroup").Where(g => g.Attribute("Condition") == null).ToList();
    XElement? Find(string name) => groups.SelectMany(g => g.Elements(ns + name)).LastOrDefault(e => e.Attribute("Condition") == null);
    if (deploy.HasValue)
    {
        if (gameDirectory is not null)
        {
            if (gameDirectory.Length == 0)
            {
                foreach (XElement element in groups.SelectMany(g => g.Elements(ns + "AicGameDir"))
                    .Where(e => e.Attribute("Condition") == null).ToList())
                    element.Remove();
            }
            else
            {
                Set("AicGameDir", gameDirectory);
            }
        }
        Set("CradleModDeploy", deploy.Value ? "true" : "false");
        SafeFile.WriteAllText(settingsPath, document.ToString(SaveOptions.DisableFormatting) + Environment.NewLine, new UTF8Encoding(false));
    }
    return new { gameDirectory = Find("AicGameDir")?.Value ?? "", deploy = string.Equals(Find("CradleModDeploy")?.Value, "true", StringComparison.OrdinalIgnoreCase) };

    void Set(string name, string value)
    {
        if (Find(name) is { } element) { element.Value = value; return; }
        var group = groups.LastOrDefault();
        if (group == null)
        {
            group = new XElement(ns + "PropertyGroup");
            root.Add(group);
            groups.Add(group);
        }
        group.Add(new XElement(ns + name, value));
    }
}

internal sealed record Request(string Action, string? Path, SourceFile[]? Items, string? Namespace,
    string? Language, string? GameDirectory, bool? Deploy, string? Callback, string? Marker);
internal sealed record SourceFile(string Path, string Namespace);
internal sealed record Problem(string Message, bool IsError, int Line, int Column);
internal sealed record Section(string Key, string Kind, int Line);
internal sealed record FileResult(string Path, string? Output, string? SourceHash, List<Problem> Diagnostics, Section[] Sections);
