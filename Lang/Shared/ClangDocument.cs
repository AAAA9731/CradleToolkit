// 纯数据模型，不做 nullable 标注。
#nullable disable

using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;

namespace CradleToolkit.Lang
{
    /// <summary>一个 <c>.clang</c> 支持的语言：代码、给编辑器看的显示名，以及是否启用。</summary>
    public sealed class ClangLanguage
    {
        /// <summary>语言代码，建议跟 <c>CLAPI.Game.Localization.CurrentLocale</c>（<c>"zh-cn"</c>/<c>"en"</c>/<c>"ko-kr"</c>...）对齐，<c>CradleLoader.Localization.ClangRuntime</c> 按这个匹配当前游戏语言。</summary>
        public string Code { get; set; }

        /// <summary>编辑器里展示用的名字（如"简体中文"），不参与运行时匹配。</summary>
        public string DisplayName { get; set; }

        /// <summary>是否启用：只有启用的语言会出现在编辑器表格并被生成/注册；关闭只是隐藏+跳过生成，不丢数据。</summary>
        public bool Enabled { get; set; } = true;
    }

    /// <summary>
    /// 一个 <c>.clang</c> 文件的内存表示 + 读写，schema（Version 2，多语言）：
    /// <code>
    /// &lt;CradleLoader.Lang Version="2"&gt;
    ///   &lt;Languages&gt;
    ///     &lt;Language Code="zh-cn" Name="简体中文" Enabled="true" /&gt;
    ///     &lt;Language Code="en" Name="English" Enabled="true" /&gt;
    ///   &lt;/Languages&gt;
    ///   &lt;Entry Key="mymod_btn_ok" Comment="标题界面继续按钮"&gt;
    ///     &lt;Neutral&gt;&lt;![CDATA[确定]]&gt;&lt;/Neutral&gt;
    ///     &lt;Value Lang="zh-cn"&gt;&lt;![CDATA[确定]]&gt;&lt;/Value&gt;
    ///     &lt;Value Lang="en"&gt;&lt;![CDATA[OK]]&gt;&lt;/Value&gt;
    ///   &lt;/Entry&gt;
    /// &lt;/CradleLoader.Lang&gt;
    /// </code>
    /// 向后兼容 Version 1（旧格式读入 <see cref="ClangEntry.NeutralValue"/>，写出一律按 v2）；
    /// 文案一律存成 CDATA 子节点。.clang 编辑器、<see cref="CradleLangGenerator"/> 和 CUI 预览都用这一份。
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

        // Version 1：Type="Short"（默认）的文案在 Value 属性里，Type="Long" 走子节点；Type 只决定取值位置，不进内存模型。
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
