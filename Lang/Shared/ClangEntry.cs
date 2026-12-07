// Plain data model, without nullable annotations.
#nullable disable

using System;
using System.Collections.Generic;

namespace CradleToolkit.Lang
{
    /// <summary>
    /// A <c>.clang</c> entry: a Key + a neutral value (fallback text when no language matches) + optional override text per language code
    /// (<see cref="Values"/>, keyed by language code such as <c>"zh-cn"</c>/<c>"en"</c>).
    /// </summary>
    public sealed class ClangEntry
    {
        public string Key { get; set; }

        public string Comment { get; set; }

        public string NeutralValue { get; set; } = "";

        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ClangEntry() { }

        public ClangEntry(string key, string neutralValue, string comment = null)
        {
            Key = key;
            NeutralValue = neutralValue;
            Comment = comment;
        }
    }
}
