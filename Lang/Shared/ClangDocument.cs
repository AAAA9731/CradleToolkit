// Plain data model, without nullable annotations.
#nullable disable

using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;

namespace CradleToolkit.Lang
{
    /// <summary>A language a <c>.clang</c> supports: code, display name for the editor, and whether it is enabled.</summary>
    public sealed class ClangLanguage
    {
        /// <summary>Language code, ideally matching <c>CLAPI.Game.Localization.CurrentLocale</c> (<c>"zh-cn"</c>/<c>"en"</c>/<c>"ko-kr"</c>...); <c>CradleLoader.Localization.ClangRuntime</c> matches the current game language by it.</summary>
        public string Code { get; set; }

        /// <summary>Name shown in the editor (e.g. "English"); not used for runtime matching.</summary>
        public string DisplayName { get; set; }

        /// <summary>Whether it is enabled: only enabled languages appear in the editor table and are generated/registered; disabling only hides and skips generation, no data is lost.</summary>
        public bool Enabled { get; set; } = true;
    }

    /// <summary>
    /// In-memory representation of a <c>.clang</c> file + reading and writing; schema (Version 2, multilingual):
    /// <code>
    /// &lt;CradleLoader.Lang Version="2"&gt;
    ///   &lt;Languages&gt;
    ///     &lt;Language Code="zh-cn" Name="Chinese (Simplified)" Enabled="true" /&gt;
    ///     &lt;Language Code="en" Name="English" Enabled="true" /&gt;
    ///   &lt;/Languages&gt;
    ///   &lt;Entry Key="mymod_btn_ok" Comment="Continue button on the title screen"&gt;
    ///     &lt;Neutral&gt;&lt;![CDATA[OK]]&gt;&lt;/Neutral&gt;
    ///     &lt;Value Lang="zh-cn"&gt;&lt;![CDATA[...]]&gt;&lt;/Value&gt;
    ///     &lt;Value Lang="en"&gt;&lt;![CDATA[OK]]&gt;&lt;/Value&gt;
    ///   &lt;/Entry&gt;
    /// &lt;/CradleLoader.Lang&gt;
    /// </code>
    /// Backward compatible with Version 1 (the old format is read into <see cref="ClangEntry.NeutralValue"/>; always written as v2);
    /// text is always stored as CDATA child nodes. The .clang editor, <see cref="CradleLangGenerator"/> and the CUI preview all use this.
    /// </summary>
    public sealed class ClangDocument
    {
        public const int CurrentVersion = 2;

        public List<ClangLanguage> Languages { get; } = new();

        public List<ClangEntry> Entries { get; } = new();

        public static ClangDocument Load(string path)
        {
            return Parse(File.ReadAllText(path));
        }

        public static ClangDocument Parse(string xml)
        {
            var doc = new ClangDocument();
            if (string.IsNullOrWhiteSpace(xml))
            {
                return doc;
            }

            XElement root = XElement.Parse(xml);
            bool isVersion2 = ((int?)root.Attribute("Version") ?? 1) >= 2;

            if (isVersion2)
            {
                ParseLanguages(root, doc.Languages);
            }

            foreach (XElement el in root.Elements("Entry"))
            {
                string key = (string)el.Attribute("Key");
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                doc.Entries.Add(isVersion2 ? ParseEntryV2(el, key) : ParseEntryV1(el, key));
            }

            return doc;
        }

        static void ParseLanguages(XElement root, List<ClangLanguage> languages)
        {
            XElement languagesEl = root.Element("Languages");
            if (languagesEl == null)
            {
                return;
            }

            foreach (XElement el in languagesEl.Elements("Language"))
            {
                string code = (string)el.Attribute("Code");
                if (string.IsNullOrEmpty(code))
                {
                    continue;
                }

                languages.Add(new ClangLanguage
                {
                    Code = code,
                    DisplayName = (string)el.Attribute("Name") ?? code,
                    Enabled = (bool?)el.Attribute("Enabled") ?? true,
                });
            }
        }

        static ClangEntry ParseEntryV2(XElement el, string key)
        {
            var entry = new ClangEntry(key, el.Element("Neutral")?.Value ?? "", (string)el.Attribute("Comment"));

            foreach (XElement valueEl in el.Elements("Value"))
            {
                string lang = (string)valueEl.Attribute("Lang");
                if (string.IsNullOrEmpty(lang))
                {
                    continue;
                }

                entry.Values[lang] = valueEl.Value;
            }

            return entry;
        }

        // Version 1: Type="Short" (default) text is in the Value attribute, Type="Long" in a child node; Type only decides where the value is read from and is not in the in-memory model.
        static ClangEntry ParseEntryV1(XElement el, string key)
        {
            bool isLong = (string)el.Attribute("Type") == "Long";
            string value = isLong ? el.Value : ((string)el.Attribute("Value") ?? "");

            return new ClangEntry(key, value, (string)el.Attribute("Comment"));
        }

        public string ToXmlString()
        {
            var root = new XElement("CradleLoader.Lang", new XAttribute("Version", CurrentVersion));

            if (Languages.Count > 0)
            {
                var languagesEl = new XElement("Languages");
                foreach (ClangLanguage lang in Languages)
                {
                    languagesEl.Add(new XElement("Language",
                        new XAttribute("Code", lang.Code ?? ""),
                        new XAttribute("Name", lang.DisplayName ?? lang.Code ?? ""),
                        new XAttribute("Enabled", lang.Enabled)));
                }
                root.Add(languagesEl);
            }

            foreach (ClangEntry entry in Entries)
            {
                var el = new XElement("Entry", new XAttribute("Key", entry.Key ?? ""));

                if (!string.IsNullOrEmpty(entry.Comment))
                {
                    el.Add(new XAttribute("Comment", entry.Comment));
                }

                el.Add(new XElement("Neutral", new XCData(entry.NeutralValue ?? "")));

                foreach (KeyValuePair<string, string> kv in entry.Values)
                {
                    el.Add(new XElement("Value", new XAttribute("Lang", kv.Key), new XCData(kv.Value ?? "")));
                }

                root.Add(el);
            }

            return new XDocument(root).ToString();
        }

        public void Save(string path)
        {
            SafeFile.WriteAllText(path, ToXmlString());
        }
    }
}
