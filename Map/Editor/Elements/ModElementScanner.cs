using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Xml.Linq;
using CradleToolkit.Map.Connections;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor.Elements;

/// <summary>
/// Reads the metadata of the DLL built from the cmap's project and lists the elements the mod registered (<c>CLMapElement</c> attribute).
/// Reads metadata only, without loading the assembly. Results are cached by DLL path, modification time and size.
/// </summary>
public static class ModElementScanner
{
    private const string ElementAttribute = "CradleLoader.Map.Elements.CLMapElementAttribute";
    private const string ParamAttribute = "CradleLoader.Map.Elements.CLElementParamAttribute";

    /// <summary>Notice when there is no DLL.</summary>
    public static readonly string NoBuildNotice = Strings.Map_BuildTheProjectToListIts;

    private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Scans the project <paramref name="cmapPath"/> is in. Returns an empty result with no notice when not in a project (or the path is null).
    /// Returns an empty result with the reason in the notice when reading fails (file in use, wrong format and so on).
    /// </summary>
    public static ModElementScanResult Scan(string? cmapPath)
    {
        if (cmapPath == null || cmapPath.Length == 0) return ModElementScanResult.Empty;
        try
        {
            string? project = CmapcProject.FindDirectory(cmapPath);
            if (project == null) return ModElementScanResult.Empty;

            string? dll = NewestDll(Path.Combine(project, "bin"), AssemblyNameOf(project));
            if (dll == null) return new ModElementScanResult(Array.Empty<MapElementKind>(), NoBuildNotice, project, null);

            var info = new FileInfo(dll);
            lock (Cache)
            {
                if (Cache.TryGetValue(dll, out CacheEntry? hit) && hit.Time == info.LastWriteTimeUtc && hit.Length == info.Length)
                    return hit.Result;
            }

            ModElementScanResult result = Read(dll, project);
            lock (Cache)
            {
                Cache[dll] = new CacheEntry(info.LastWriteTimeUtc, info.Length, result);
            }
            return result;
        }
        catch (Exception ex)
        {
            return new ModElementScanResult(Array.Empty<MapElementKind>(), Strings.Map_CouldNotReadCustomElements + ex.Message, null, null);
        }
    }

    /// <summary>AssemblyName from the project's *.csproj; the file name (without extension) when not set.</summary>
    private static string AssemblyNameOf(string projectDirectory)
    {
        string csproj = Directory.EnumerateFiles(projectDirectory, "*.csproj")
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .First();
        string? name = XDocument.Load(csproj).Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value.Trim();
        return string.IsNullOrEmpty(name) ? Path.GetFileNameWithoutExtension(csproj) ?? csproj : name!;
    }

    /// <summary>The most recently modified of all &lt;AssemblyName&gt;.dll under bin (including subfolders).</summary>
    private static string? NewestDll(string binDirectory, string assemblyName)
    {
        if (!Directory.Exists(binDirectory)) return null;
        string? newest = null;
        DateTime newestTime = DateTime.MinValue;
        foreach (string file in Directory.EnumerateFiles(binDirectory, assemblyName + ".dll", SearchOption.AllDirectories))
        {
            DateTime time = File.GetLastWriteTimeUtc(file);
            if (newest == null || time > newestTime)
            {
                newest = file;
                newestTime = time;
            }
        }
        return newest;
    }

    private static ModElementScanResult Read(string dll, string projectDirectory)
    {
        var kinds = new List<MapElementKind>();
        var notes = new List<string>();
        using (FileStream stream = File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var pe = new PEReader(stream))
        {
            MetadataReader reader = pe.GetMetadataReader();
            foreach (TypeDefinitionHandle typeHandle in reader.TypeDefinitions)
            {
                TypeDefinition type = reader.GetTypeDefinition(typeHandle);
                CustomAttribute? element = FindAttribute(reader, type.GetCustomAttributes(), ElementAttribute);
                if (element == null) continue;
                MapElementKind? kind = ReadKind(reader, type, element.Value, projectDirectory, notes);
                if (kind != null) kinds.Add(kind);
            }
        }
        string? notice = notes.Count == 0 ? null : string.Join(" ", notes);
        return new ModElementScanResult(kinds.AsReadOnly(), notice, projectDirectory, dll);
    }

    private static MapElementKind? ReadKind(MetadataReader reader, TypeDefinition type, CustomAttribute element,
        string projectDirectory, List<string> notes)
    {
        CustomAttributeValue<string> args = element.DecodeValue(ArgumentTypes.Instance);
        string? prefix = args.FixedArguments.Length > 0 ? args.FixedArguments[0].Value as string : null;
        string className = reader.GetString(type.Name);
        if (string.IsNullOrEmpty(prefix))
        {
            notes.Add(Strings.Map_Skipped + className + Strings.Map_CLMapElementNeedsAPrefix);
            return null;
        }

        string? displayName = Named(args, "DisplayName");
        string? category = Named(args, "Category");
        string? description = Named(args, "Description");
        string? previewPxls = Named(args, "PreviewPxls");
        string? previewPose = Named(args, "PreviewPose");

        var metaKeys = new List<MapElementMetaKey>();
        foreach (PropertyDefinitionHandle propertyHandle in type.GetProperties())
        {
            PropertyDefinition property = reader.GetPropertyDefinition(propertyHandle);
            string propertyName = reader.GetString(property.Name);
            CustomAttribute? param = FindAttribute(reader, property.GetCustomAttributes(), ParamAttribute);
            if (param == null) continue;

            MethodDefinitionHandle getterHandle = property.GetAccessors().Getter;
            if (getterHandle.IsNil) continue;
            MethodDefinition getter = reader.GetMethodDefinition(getterHandle);
            if ((getter.Attributes & MethodAttributes.Public) == 0 || (getter.Attributes & MethodAttributes.Static) != 0) continue;

            CustomAttributeValue<string> paramArgs = param.Value.DecodeValue(ArgumentTypes.Instance);
            string? key = paramArgs.FixedArguments.Length > 0 ? paramArgs.FixedArguments[0].Value as string : null;
            if (string.IsNullOrEmpty(key))
            {
                notes.Add(Strings.Map_Skipped + className + "." + propertyName + Strings.Map_CLElementParamNeedsAKey);
                continue;
            }

            (string? valueType, MapEnumValues? enumValues) = ParamType(reader, getter);
            if (valueType == null)
            {
                notes.Add(Strings.Map_Skipped + className + "." + propertyName + Strings.Map_UnsupportedType);
                continue;
            }

            string meaning = Named(paramArgs, "Description") ?? "";
            if (enumValues != null) meaning = (meaning.Length == 0 ? "" : meaning + " ") + Strings.Map_OneOf + string.Join(Strings.Map_Symbol5, enumValues.Members) + Strings.Map_Symbol4;
            metaKeys.Add(new MapElementMetaKey(key!, valueType, "-", meaning, enumValues));
        }

        string name = displayName ?? className;
        string group = string.IsNullOrWhiteSpace(category) ? "Mod" : category!.Trim();
        return new MapElementKind(
            name,
            description ?? "",
            new[] { prefix + "_*", prefix! },
            metaKeys.AsReadOnly(),
            group,
            ModElementPreview.ResolvePxls(projectDirectory, previewPxls),
            string.IsNullOrWhiteSpace(previewPose) ? null : previewPose!.Trim());
    }

    /// <summary>
    /// Parameter type for a property's return type: string, int, float (float/double), bool(0/1), enum (an enum in the same assembly, with member names and the underlying type's range).
    /// null for other types. Recognizes only basic signature elements; generics and arrays are not parsed.
    /// </summary>
    private static (string? Type, MapEnumValues? Enum) ParamType(MetadataReader reader, MethodDefinition getter)
    {
        BlobReader blob = reader.GetBlobReader(getter.Signature);
        blob.ReadByte();                 // calling convention (HASTHIS)
        blob.ReadCompressedInteger();    // parameter count, 0 for a getter
        byte element;
        do
        {
            element = blob.ReadByte();
            if (element == 0x1F || element == 0x20) blob.ReadCompressedInteger(); // custom modifier, skipped
        }
        while (element == 0x1F || element == 0x20);

        switch (element)
        {
            case 0x0E: return ("string", null);   // ELEMENT_TYPE_STRING
            case 0x08: return ("int", null);      // I4
            case 0x0C:                            // R4
            case 0x0D: return ("float", null);    // R8
            case 0x02: return ("bool(0/1)", null); // BOOLEAN
            case 0x11:                            // VALUETYPE, usually the case for enums
            {
                int coded = blob.ReadCompressedInteger();
                if ((coded & 3) != 0) return (null, null);
                var handle = MetadataTokens.TypeDefinitionHandle(coded >> 2);
                TypeDefinition def = reader.GetTypeDefinition(handle);
                if (!IsEnum(reader, def)) return (null, null);
                (decimal min, decimal max)? range = EnumRange(reader, def);
                if (range == null) return (null, null);
                return ("enum", new MapEnumValues(EnumMembers(reader, def), range.Value.min, range.Value.max));
            }
            default: return (null, null);
        }
    }

    private static bool IsEnum(MetadataReader reader, TypeDefinition type)
    {
        if (type.BaseType.Kind != HandleKind.TypeReference) return false;
        TypeReference baseType = reader.GetTypeReference((TypeReferenceHandle)type.BaseType);
        return reader.GetString(baseType.Name) == "Enum" && reader.GetString(baseType.Namespace) == "System";
    }

    /// <summary>
    /// Value range of the enum's underlying type, read from the signature of the instance field value__. The runtime Enum.Parse throws OverflowException for numbers outside this range and keeps the default,
    /// so the editor blocks by the same range. null when it can't be read (treated as an unsupported type).
    /// </summary>
    private static (decimal Min, decimal Max)? EnumRange(MetadataReader reader, TypeDefinition type)
    {
        foreach (FieldDefinitionHandle fieldHandle in type.GetFields())
        {
            FieldDefinition field = reader.GetFieldDefinition(fieldHandle);
            if ((field.Attributes & FieldAttributes.Static) != 0) continue;
            BlobReader blob = reader.GetBlobReader(field.Signature);
            if (blob.ReadByte() != 0x06) return null; // FIELD
            switch (blob.ReadByte())
            {
                case 0x04: return (sbyte.MinValue, sbyte.MaxValue);   // I1
                case 0x05: return (byte.MinValue, byte.MaxValue);     // U1
                case 0x06: return (short.MinValue, short.MaxValue);   // I2
                case 0x07: return (ushort.MinValue, ushort.MaxValue); // U2
                case 0x08: return (int.MinValue, int.MaxValue);       // I4
                case 0x09: return (uint.MinValue, uint.MaxValue);     // U4
                case 0x0A: return (long.MinValue, long.MaxValue);     // I8
                case 0x0B: return (ulong.MinValue, ulong.MaxValue);   // U8
                default: return null;
            }
        }
        return null;
    }

    /// <summary>Literal member names of the enum, in declaration order.</summary>
    private static List<string> EnumMembers(MetadataReader reader, TypeDefinition type)
    {
        var names = new List<string>();
        foreach (FieldDefinitionHandle fieldHandle in type.GetFields())
        {
            FieldDefinition field = reader.GetFieldDefinition(fieldHandle);
            if ((field.Attributes & FieldAttributes.Literal) != 0) names.Add(reader.GetString(field.Name));
        }
        return names;
    }

    private static CustomAttribute? FindAttribute(MetadataReader reader, CustomAttributeHandleCollection attributes, string fullName)
    {
        foreach (CustomAttributeHandle handle in attributes)
        {
            CustomAttribute attribute = reader.GetCustomAttribute(handle);
            if (TypeNameOf(reader, attribute.Constructor) == fullName) return attribute;
        }
        return null;
    }

    /// <summary>Full name of the type declaring the attribute constructor. Attributes in this assembly are MethodDefinition; referenced ones are MemberReference.</summary>
    private static string? TypeNameOf(MetadataReader reader, EntityHandle constructor)
    {
        EntityHandle parent;
        if (constructor.Kind == HandleKind.MethodDefinition)
            parent = reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType();
        else if (constructor.Kind == HandleKind.MemberReference)
            parent = reader.GetMemberReference((MemberReferenceHandle)constructor).Parent;
        else
            return null;

        if (parent.Kind == HandleKind.TypeReference)
        {
            TypeReference r = reader.GetTypeReference((TypeReferenceHandle)parent);
            return Qualified(reader.GetString(r.Namespace), reader.GetString(r.Name));
        }
        if (parent.Kind == HandleKind.TypeDefinition)
        {
            TypeDefinition d = reader.GetTypeDefinition((TypeDefinitionHandle)parent);
            return Qualified(reader.GetString(d.Namespace), reader.GetString(d.Name));
        }
        return null;
    }

    private static string Qualified(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;

    /// <summary>String value of a named argument (strings only).</summary>
    private static string? Named(CustomAttributeValue<string> args, string name)
    {
        foreach (CustomAttributeNamedArgument<string> named in args.NamedArguments)
        {
            if (named.Name == name) return named.Value as string;
        }
        return null;
    }

    /// <summary>
    /// Type resolution for attribute arguments. Only strings and primitive values are needed; enum arguments are read as int.
    /// </summary>
    private sealed class ArgumentTypes : ICustomAttributeTypeProvider<string>
    {
        public static readonly ArgumentTypes Instance = new ArgumentTypes();

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

        public string GetSystemType() => "System.Type";

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            TypeDefinition d = reader.GetTypeDefinition(handle);
            return Qualified(reader.GetString(d.Namespace), reader.GetString(d.Name));
        }

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            TypeReference r = reader.GetTypeReference(handle);
            return Qualified(reader.GetString(r.Namespace), reader.GetString(r.Name));
        }

        public string GetTypeFromSerializedName(string name) => name;

        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;

        public bool IsSystemType(string type) => false;
    }

    private sealed class CacheEntry
    {
        public CacheEntry(DateTime time, long length, ModElementScanResult result)
        {
            Time = time;
            Length = length;
            Result = result;
        }

        public DateTime Time { get; }

        public long Length { get; }

        public ModElementScanResult Result { get; }
    }
}

/// <summary>Result of one scan. When Notice is not null, the panel shows it at the top.</summary>
public sealed class ModElementScanResult
{
    public static readonly ModElementScanResult Empty = new ModElementScanResult(Array.Empty<MapElementKind>(), null, null, null);

    public ModElementScanResult(IReadOnlyList<MapElementKind> kinds, string? notice, string? projectDirectory, string? dllPath)
    {
        Kinds = kinds;
        Notice = notice;
        ProjectDirectory = projectDirectory;
        DllPath = dllPath;
    }

    /// <summary>Elements registered by the mod; empty when none.</summary>
    public IReadOnlyList<MapElementKind> Kinds { get; }

    /// <summary>Notice for the user (not built, read failed, skipped a parameter); null when none.</summary>
    public string? Notice { get; }

    /// <summary>Project folder; null when not in a project.</summary>
    public string? ProjectDirectory { get; }

    /// <summary>The DLL read; null when there is no DLL.</summary>
    public string? DllPath { get; }
}
