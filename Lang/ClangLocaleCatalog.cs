using System.Collections.Generic;

namespace CradleToolkit.Lang
{
    /// <summary>An entry in the "Add language" list: language code + display name + the game's own two-letter abbreviation (drawn as a badge in the list).</summary>
    internal sealed class ClangLocaleInfo
    {
        public ClangLocaleInfo(string code, string badge, string displayName, string note = null)
        {
            Code = code;
            Badge = badge;
            DisplayName = displayName;
            Note = note;
        }

        /// <summary>Language code, equal to a value of <c>CLAPI.Game.Localization.CurrentLocale</c> (the game's family key).</summary>
        public string Code { get; }

        /// <summary>Two-letter abbreviation in the game's language packs (JP/EN/CN/TC/KR/TH), used as a badge.</summary>
        public string Badge { get; }

        public string DisplayName { get; }

        /// <summary>Extra note, e.g. on the default language.</summary>
        public string Note { get; }
    }

    /// <summary>
    /// The game's built-in localization families; these are the options in the "Add language" dialog, far more reliable than having users type
    /// <c>zh-tc</c> or <c>zh-tw</c> from memory.
    /// <para>
    /// Data comes from the first line of each <c>AliceInCradle_Data/StreamingAssets/localization/___family_*.txt</c> in the game folder
    /// (column 1 = family key, column 2 = two-letter abbreviation, column 3 = full name shown in the options),
    /// matching <c>CLAPI.Game.Localization.CurrentLocale</c> (passes through <c>XX.TX.getCurrentFamily().key</c>).
    /// </para>
    /// <para>
    /// The family set in the game is not a fixed enum but built dynamically by scanning the localization folder; players who install third-party
    /// language packs get other keys, so the dialog also has a "custom code" entry besides this list; this list just makes
    /// the common ones a single click.
    /// </para>
    /// </summary>
    internal static class ClangLocaleCatalog
    {
        public static IReadOnlyList<ClangLocaleInfo> BuiltIn { get; } = new[]
        {
            new ClangLocaleInfo("_", "JP", "Japanese", "The game's default language; the family key really is a single underscore"),
            new ClangLocaleInfo("en", "EN", "English", "Used as the fallback when no system language matches"),
            new ClangLocaleInfo("zh-cn", "CN", "Chinese (Simplified)"),
            new ClangLocaleInfo("zh-tc", "TC", "Chinese (Traditional)", "Note it is zh-tc, not zh-tw"),
            new ClangLocaleInfo("ko-kr", "KR", "Korean"),
            new ClangLocaleInfo("th", "TH", "Thai"),
        };

        /// <summary>Display names of known codes, filled in when the user types a known code in the custom box.</summary>
        public static string DisplayNameFor(string code)
        {
            foreach (ClangLocaleInfo info in BuiltIn)
            {
                if (string.Equals(info.Code, code, System.StringComparison.OrdinalIgnoreCase))
                    return info.DisplayName;
            }

            return null;
        }
    }
}
