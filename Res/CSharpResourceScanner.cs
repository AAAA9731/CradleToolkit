using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace CradleToolkit.Res
{
    /// <summary>
    /// One scanned CradleLoader.Res resource field declaration.
    ///
    /// Records only what is statically visible in source and does not read field values; at runtime the values are filled in by CradleLoader.Res's
    /// <c>AutoBindScanner</c> once the game is ready. Editors and generators only copy field names into generated code.
    /// </summary>
    internal sealed class ResourceFieldDeclaration
    {
        /// <summary>C# field reference, such as <c>MyMod.Res.testImage</c>.</summary>
        public string Reference { get; }

        /// <summary>Short name without the namespace, such as <c>Res.testImage</c>.</summary>
        public string DisplayName { get; }

        /// <summary>Folder written in <c>[CLResourceFolder]</c>.</summary>
        public string Folder { get; }

        /// <summary>Relative mount path written in <c>[CLResource]</c>.</summary>
        public string ResourcePath { get; }

        /// <summary>Declared type name of the field; may include a namespace qualifier and nullable marker.</summary>
        public string TypeName { get; }

        public bool IsStatic { get; }

        /// <summary>Whether the accessibility lets generated code in the same assembly reference it directly.</summary>
        public bool IsAccessible { get; }

        /// <summary>Whether the field has <c>[CLResource]</c>. The scan only collects fields with the attribute, so this is always true.</summary>
        public bool HasResourceAttribute { get; }

        /// <summary>Whether the field's declaring type has <c>[CLResourceFolder]</c>.</summary>
        public bool DeclaringTypeHasFolderAttribute { get; }

        public ResourceFieldDeclaration(
            string reference,
            string displayName,
            string folder,
            string resourcePath,
            string typeName,
            bool isStatic,
            bool isAccessible,
            bool hasResourceAttribute,
            bool declaringTypeHasFolderAttribute)
        {
            Reference = reference;
            DisplayName = displayName;
            Folder = folder ?? "";
            ResourcePath = resourcePath ?? "";
            TypeName = typeName ?? "";
            IsStatic = isStatic;
            IsAccessible = isAccessible;
            HasResourceAttribute = hasResourceAttribute;
            DeclaringTypeHasFolderAttribute = declaringTypeHasFolderAttribute;
        }

        /// <summary>Last segment of the type name, without namespace qualifier and nullable marker.</summary>
        public string SimpleTypeName
        {
            get
            {
                string t = TypeName.TrimEnd('?');
                int lastDot = t.LastIndexOf('.');
                return lastDot >= 0 ? t.Substring(lastDot + 1) : t;
            }
        }

        public bool IsTypeNamed(string simpleName) =>
            string.Equals(SimpleTypeName, simpleName, StringComparison.Ordinal);

        public override string ToString() => $"{Reference} : {SimpleTypeName}";
    }

    /// <summary>
    /// One result of <see cref="CSharpResourceScanner.ScanTypesImplementing"/>: a concrete type that implements the target interface
    /// and can be created directly with <c>new()</c>.
    /// </summary>
    internal sealed class TypeImplementation
    {
        /// <summary>Full compilable reference, such as <c>MyMod.Controls.MyGraphControl</c> (generated code adds the <c>global::</c> prefix).</summary>
        public string QualifiedName { get; }

        /// <summary>Short name without the namespace, such as <c>Controls.MyGraphControl</c>.</summary>
        public string DisplayName { get; }

        internal TypeImplementation(string qualifiedName, string displayName)
        {
            QualifiedName = qualifiedName;
            DisplayName = displayName;
        }
    }

    /// <summary>
    /// Shared source scanner for CradleLoader.Res resource fields.
    ///
    /// <b>Text scanning instead of Roslyn</b>: the only information needed is "which class has the folder attribute, which fields in it have the
    /// resource attribute, and what type each field is", so regex plus brace matching is enough; a Roslyn workspace would drag the whole
    /// Microsoft.CodeAnalysis stack into the VSIX and have to handle unloaded projects and mid-build states.
    ///
    /// Independent of resource type: callers (such as CUI's <c>CradleResourceCatalog</c>, which only wants <c>MImage</c>) pick by field type themselves.
    /// </summary>
    internal static class CSharpResourceScanner
    {
        // Type/member declarations. record/struct are recognized too: if an author writes a resource container as something other than a static class,
        // the runtime AutoBindScanner still finds it (it only looks at attributes, not the kind of type). The mods group is only used by
        // ScanTypesImplementing (to filter abstract); the resource field scan itself ignores it.
        private static readonly Regex TypeDeclRegex = new Regex(
            @"\b(?<mods>(?:(?:public|internal|protected|private|static|sealed|abstract|partial|unsafe|new)\s+)*)" +
            @"(?:class|struct|record)\s+(?<name>[A-Za-z_]\w*)",
            RegexOptions.Compiled);

        private static readonly Regex NamespaceRegex =
            new Regex(@"\bnamespace\s+(?<name>[A-Za-z_][\w.]*)", RegexOptions.Compiled);

        private static readonly Regex FolderAttrRegex =
            new Regex(@"\[\s*(?:CLResourceFolder|CLResourceFolderAttribute)\s*\(\s*(?<lit>@?""(?:[^""\\]|\\.|"""")*"")",
                RegexOptions.Compiled);

        // [CLResource("path")] + modifiers + type + field name. Other attributes may appear among the modifiers;
        // the type may have a namespace qualifier, array rank (byte[], used by the .cres Bytes kind) and nullable marker.
        // Without array support these fields would be skipped entirely, missing from the index, so nothing elsewhere could report "wrong type".
        private static readonly Regex ResourceFieldRegex = new Regex(
            @"\[\s*(?:CLResource|CLResourceAttribute)\s*\(\s*(?<lit>@?""(?:[^""\\]|\\.|"""")*"")\s*\)\s*\]" +
            @"(?<mods>(?:\s*\[[^\]]*\]|\s+(?:public|internal|protected|private|static|readonly|volatile|unsafe|new))*)" +
            @"\s+(?<type>[A-Za-z_][\w.:]*(?:\[\s*,*\s*\])*\??)\s+(?<name>[A-Za-z_]\w*)\s*(?<tail>[=;,])",
            RegexOptions.Compiled);

        private sealed class TypeDecl
        {
            public string Name;
            public string Mods = "";
            public int DeclIndex;
            public int NameEnd;
            public int BodyStart;
            public int BodyEnd;
            public string Folder = "";
            public bool HasFolderAttribute;

            public bool Contains(int index) => index > BodyStart && index < BodyEnd;
        }

        /// <summary>
        /// Scans all resource field declarations in one <c>.cs</c> file.
        ///
        /// Returns "what the source says" without filtering: whether <c>static</c>, accessibility and the folder attribute meet auto-binding requirements
        /// is recorded as is, and the caller decides what to keep.
        /// </summary>
        public static IReadOnlyList<ResourceFieldDeclaration> Scan(string text)
        {
            var result = new List<ResourceFieldDeclaration>();
            if (string.IsNullOrEmpty(text))
            {
                return result;
            }

            bool[] masked = BuildMask(text);
            List<TypeDecl> types = FindTypeDecls(text, masked);
            if (types.Count == 0)
            {
                return result;
            }

            // Folder attribute → the nearest type declaration after it.
            foreach (Match attr in FolderAttrRegex.Matches(text))
            {
                if (masked[attr.Index] || !TryParseStringLiteral(attr.Groups["lit"].Value, out string folder))
                {
                    continue;
                }

                TypeDecl owner = null;
                foreach (TypeDecl type in types)
                {
                    if (type.DeclIndex > attr.Index && (owner == null || type.DeclIndex < owner.DeclIndex))
                    {
                        owner = type;
                    }
                }
                if (owner != null)
                {
                    owner.Folder = folder;
                    owner.HasFolderAttribute = true;
                }
            }

            foreach (Match field in ResourceFieldRegex.Matches(text))
            {
                if (masked[field.Index])
                {
                    continue;
                }

                if (!TryParseStringLiteral(field.Groups["lit"].Value, out string resourcePath))
                {
                    continue;
                }

                TypeDecl innermost = FindInnermost(types, field.Index);
                if (innermost == null)
                {
                    continue;
                }

                string mods = field.Groups["mods"].Value;
                bool isStatic = HasWord(mods, "static");

                // private/protected fields (including default private with no modifier) are also filled in at runtime,
                // but writing them into generated code fails to compile.
                bool isAccessible = (HasWord(mods, "public") || HasWord(mods, "internal"))
                    && !HasWord(mods, "private") && !HasWord(mods, "protected");

                string chain = BuildTypeChain(types, field.Index);
                string ns = FindNamespace(text, masked, innermost.DeclIndex);
                string shortName = chain + "." + field.Groups["name"].Value;

                result.Add(new ResourceFieldDeclaration(
                    reference: string.IsNullOrEmpty(ns) ? shortName : ns + "." + shortName,
                    displayName: shortName,
                    folder: innermost.Folder,
                    resourcePath: resourcePath,
                    typeName: field.Groups["type"].Value,
                    isStatic: isStatic,
                    isAccessible: isAccessible,
                    hasResourceAttribute: true,
                    declaringTypeHasFolderAttribute: innermost.HasFolderAttribute));
            }

            return result;
        }

        /// <summary>
        /// Scans all concrete class/struct/record declarations that implement an interface (matched by simple name in the base list, allowing a <c>global::</c>/namespace prefix;
        /// for example the interface name <c>"ICuiCustomControl"</c> matches <c>: CradleLoader.UI.ICuiCustomControl</c>)
        /// and returns full references that can be created directly with <c>new()</c> (namespace + nesting chain).
        /// Excludes <c>abstract</c> types and generic declarations with type parameters, since neither can be used as <c>new TypeName()</c>.
        /// </summary>
        public static IReadOnlyList<TypeImplementation> ScanTypesImplementing(string text, string interfaceSimpleName)
        {
            var result = new List<TypeImplementation>();
            if (string.IsNullOrEmpty(text))
            {
                return result;
            }

            bool[] masked = BuildMask(text);
            List<TypeDecl> types = FindTypeDecls(text, masked);
            if (types.Count == 0)
            {
                return result;
            }

            var interfacePattern = new Regex(@"(?<!\w)" + Regex.Escape(interfaceSimpleName) + @"\b", RegexOptions.Compiled);

            foreach (TypeDecl type in types)
            {
                if (HasWord(type.Mods, "abstract") || IsGeneric(text, masked, type.NameEnd))
                {
                    continue;
                }

                string header = ExtractUnmasked(text, masked, type.NameEnd, type.BodyStart);
                int colon = header.IndexOf(':');
                if (colon < 0 || !interfacePattern.IsMatch(header.Substring(colon + 1)))
                {
                    continue;
                }

                int chainIndex = type.BodyStart + 1;
                string chain = BuildTypeChain(types, chainIndex);
                string ns = FindNamespace(text, masked, type.DeclIndex);

                result.Add(new TypeImplementation(
                    string.IsNullOrEmpty(ns) ? chain : ns + "." + chain,
                    chain));
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static bool IsGeneric(string text, bool[] masked, int nameEnd)
        {
            int i = nameEnd;
            while (i < text.Length && (masked[i] || char.IsWhiteSpace(text[i])))
            {
                i++;
            }
            return i < text.Length && text[i] == '<';
        }

        private static string ExtractUnmasked(string text, bool[] masked, int start, int end)
        {
            var sb = new StringBuilder(end - start);
            for (int i = start; i < end; i++)
            {
                if (!masked[i])
                {
                    sb.Append(text[i]);
                }
            }
            return sb.ToString();
        }

        // ---- Private helpers below, moved unchanged from CradleResourceCatalog ----

        private static List<TypeDecl> FindTypeDecls(string text, bool[] masked)
        {
            var types = new List<TypeDecl>();
            foreach (Match m in TypeDeclRegex.Matches(text))
            {
                if (masked[m.Index])
                {
                    continue;
                }

                // The first brace after the declaration header starts the class body; a ';' first means a declaration without a body.
                int bodyStart = -1;
                for (int i = m.Index + m.Length; i < text.Length; i++)
                {
                    if (masked[i]) continue;
                    if (text[i] == '{') { bodyStart = i; break; }
                    if (text[i] == ';') break;
                }
                if (bodyStart < 0)
                {
                    continue;
                }

                int bodyEnd = FindMatchingBrace(text, masked, bodyStart);
                if (bodyEnd < 0)
                {
                    continue;
                }

                types.Add(new TypeDecl
                {
                    Name = m.Groups["name"].Value,
                    Mods = m.Groups["mods"].Value,
                    DeclIndex = m.Index,
                    NameEnd = m.Index + m.Length,
                    BodyStart = bodyStart,
                    BodyEnd = bodyEnd,
                });
            }
            return types;
        }

        private static int FindMatchingBrace(string text, bool[] masked, int openIndex)
        {
            int depth = 0;
            for (int i = openIndex; i < text.Length; i++)
            {
                if (masked[i]) continue;
                if (text[i] == '{') depth++;
                else if (text[i] == '}')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static TypeDecl FindInnermost(List<TypeDecl> types, int index)
        {
            TypeDecl innermost = null;
            foreach (TypeDecl type in types)
            {
                if (!type.Contains(index)) continue;
                if (innermost == null || type.BodyStart > innermost.BodyStart) innermost = type;
            }
            return innermost;
        }

        private static string BuildTypeChain(List<TypeDecl> types, int index)
        {
            var chain = new List<TypeDecl>();
            foreach (TypeDecl type in types)
            {
                if (type.Contains(index))
                {
                    chain.Add(type);
                }
            }
            chain.Sort((a, b) => a.BodyStart.CompareTo(b.BodyStart));

            var sb = new StringBuilder();
            foreach (TypeDecl type in chain)
            {
                if (sb.Length > 0) sb.Append('.');
                sb.Append(type.Name);
            }
            return sb.ToString();
        }

        private static string FindNamespace(string text, bool[] masked, int declIndex)
        {
            string ns = "";
            foreach (Match m in NamespaceRegex.Matches(text))
            {
                if (m.Index >= declIndex || masked[m.Index])
                {
                    continue;
                }
                ns = m.Groups["name"].Value;
            }
            return ns;
        }

        private static bool HasWord(string modifiers, string word)
            => Regex.IsMatch(modifiers, @"\b" + word + @"\b");

        /// <summary>
        /// Marks per character whether "this position is in a comment or string literal, not code". Brace matching and regex matches check
        /// it first, so sample code pasted in comments and <c>"{"</c> inside strings do not pollute the scan.
        /// </summary>
        private static bool[] BuildMask(string text)
        {
            var masked = new bool[text.Length];
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];

                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    while (i < text.Length && text[i] != '\n') masked[i++] = true;
                    continue;
                }

                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    while (i < text.Length && !(text[i] == '*' && i + 1 < text.Length && text[i + 1] == '/')) masked[i++] = true;
                    if (i < text.Length) masked[i++] = true; // '*'
                    if (i < text.Length) masked[i++] = true; // '/'
                    continue;
                }

                // Verbatim string: only "" is an escape, backslash is not.
                if (c == '@' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    masked[i++] = true; // '@'
                    masked[i++] = true; // opening quote
                    while (i < text.Length)
                    {
                        if (text[i] == '"')
                        {
                            if (i + 1 < text.Length && text[i + 1] == '"')
                            {
                                masked[i++] = true;
                                masked[i++] = true;
                                continue;
                            }

                            masked[i++] = true;
                            break;
                        }

                        masked[i++] = true;
                    }
                    continue;
                }

                if (c == '"' || c == '\'')
                {
                    char quote = c;
                    masked[i++] = true;
                    while (i < text.Length)
                    {
                        if (text[i] == '\\' && i + 1 < text.Length)
                        {
                            masked[i++] = true;
                            masked[i++] = true;
                            continue;
                        }

                        bool closing = text[i] == quote;
                        masked[i++] = true;
                        if (closing || text[i - 1] == '\n') break;
                    }
                    continue;
                }

                i++;
            }

            return masked;
        }

        /// <summary>
        /// C# string literal → actual value. Regular literals undo one layer of common escapes; verbatim literals only turn <c>""</c> back into
        /// one quote. Returns false when not recognized (nameof or a constant reference): such forms cannot be evaluated statically,
        /// and skipping is better than guessing wrong.
        /// </summary>
        public static bool TryParseStringLiteral(string literal, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(literal))
            {
                return false;
            }

            if (literal[0] == '@')
            {
                if (literal.Length < 3 || literal[1] != '"' || literal[literal.Length - 1] != '"')
                {
                    return false;
                }

                value = literal.Substring(2, literal.Length - 3).Replace("\"\"", "\"");
                return true;
            }

            if (literal.Length < 2 || literal[0] != '"' || literal[literal.Length - 1] != '"')
            {
                return false;
            }

            var sb = new StringBuilder(literal.Length);
            for (int i = 1; i < literal.Length - 1; i++)
            {
                char c = literal[i];
                if (c != '\\' || i + 1 >= literal.Length - 1)
                {
                    sb.Append(c);
                    continue;
                }

                char next = literal[++i];
                switch (next)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '0': sb.Append('\0'); break;
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case '\'': sb.Append('\''); break;
                    default: sb.Append('\\').Append(next); break;
                }
            }

            value = sb.ToString();
            return true;
        }
    }
}
