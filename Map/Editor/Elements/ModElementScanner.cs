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

namespace CradleToolkit.Map.Editor.Elements;

/// <summary>
/// 读 cmap 所在项目编译出的 DLL 元数据，列出模组登记的原件（<c>CLMapElement</c> 特性）。
/// 只读元数据，不加载程序集。结果按 DLL 路径、修改时间和大小缓存。
/// </summary>
public static class ModElementScanner
{
    private const string ElementAttribute = "CradleLoader.Map.Elements.CLMapElementAttribute";
    private const string ParamAttribute = "CradleLoader.Map.Elements.CLElementParamAttribute";

    /// <summary>没有 DLL 时的提示。</summary>
    public const string NoBuildNotice = "Build the project to list its custom elements.";

    private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 扫描 <paramref name="cmapPath"/> 所在项目。不在项目里（或路径为 null）时返回空结果、没有提示。
    /// 读失败（文件被占用、格式不对等）时返回空结果，提示里写出原因。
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
            return new ModElementScanResult(Array.Empty<MapElementKind>(), "Could not read custom elements: " + ex.Message, null, null);
        }
    }

    /// <summary>项目里 *.csproj 的 AssemblyName；没写就用文件名（不含扩展名）。</summary>
    private static string AssemblyNameOf(string projectDirectory)
    {
        string csproj = Directory.EnumerateFiles(projectDirectory, "*.csproj")
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .First();
        string? name = XDocument.Load(csproj).Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value.Trim();
        return string.IsNullOrEmpty(name) ? Path.GetFileNameWithoutExtension(csproj) ?? csproj : name!;
    }

    /// <summary>bin 下（含子目录）所有 &lt;AssemblyName&gt;.dll 里修改时间最新的一个。</summary>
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
            notes.Add("Skipped " + className + ": CLMapElement needs a prefix.");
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
                notes.Add("Skipped " + className + "." + propertyName + ": CLElementParam needs a key.");
                continue;
            }

            (string? valueType, MapEnumValues? enumValues) = ParamType(reader, getter);
            if (valueType == null)
            {
                notes.Add("Skipped " + className + "." + propertyName + ": unsupported type.");
                continue;
            }

            string meaning = Named(paramArgs, "Description") ?? "";
            if (enumValues != null) meaning = (meaning.Length == 0 ? "" : meaning + " ") + "One of: " + string.Join(", ", enumValues.Members) + ".";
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
    /// 属性的返回类型对应的参数类型：string、int、float（float/double）、bool(0/1)、enum（同程序集的枚举，另给成员名和底层类型的范围）。
    /// 其它类型返回 null。只识别基本签名元素，不解析泛型和数组。
    /// </summary>
    private static (string? Type, MapEnumValues? Enum) ParamType(MetadataReader reader, MethodDefinition getter)
    {
        BlobReader blob = reader.GetBlobReader(getter.Signature);
        blob.ReadByte();                 // 调用约定（HASTHIS）
        blob.ReadCompressedInteger();    // 参数个数，getter 为 0
        byte element;
        do
        {
            element = blob.ReadByte();
            if (element == 0x1F || element == 0x20) blob.ReadCompressedInteger(); // 自定义修饰符，跳过
        }
        while (element == 0x1F || element == 0x20);

        switch (element)
        {
            case 0x0E: return ("string", null);   // ELEMENT_TYPE_STRING
            case 0x08: return ("int", null);      // I4
            case 0x0C:                            // R4
            case 0x0D: return ("float", null);    // R8
            case 0x02: return ("bool(0/1)", null); // BOOLEAN
            case 0x11:                            // VALUETYPE，枚举通常是这个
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
    /// 枚举底层类型的取值范围，读实例字段 value__ 的签名。运行时 Enum.Parse 收超出这个范围的数字会抛 OverflowException、保留默认值，
    /// 所以编辑器要按同样的范围拦。读不出时返回 null（当作不支持的类型）。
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

    /// <summary>枚举的字面量成员名，按声明顺序。</summary>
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

    /// <summary>特性构造函数所在类型的全名。本程序集里的特性是 MethodDefinition，引用的是 MemberReference。</summary>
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

    /// <summary>具名参数的字符串值（只取字符串）。</summary>
    private static string? Named(CustomAttributeValue<string> args, string name)
    {
        foreach (CustomAttributeNamedArgument<string> named in args.NamedArguments)
        {
            if (named.Name == name) return named.Value as string;
        }
        return null;
    }

    /// <summary>
    /// 特性参数的类型解析。只需要字符串和基本类型的值，枚举参数按 int 读。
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

/// <summary>一次扫描的结果。Notice 非 null 时面板顶上显示这句话。</summary>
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

    /// <summary>模组登记的原件，没有时为空。</summary>
    public IReadOnlyList<MapElementKind> Kinds { get; }

    /// <summary>给用户看的提示（没编译、读失败、跳过了某个参数）；没有时为 null。</summary>
    public string? Notice { get; }

    /// <summary>项目目录；不在项目里时为 null。</summary>
    public string? ProjectDirectory { get; }

    /// <summary>读的 DLL；没有 DLL 时为 null。</summary>
    public string? DllPath { get; }
}
