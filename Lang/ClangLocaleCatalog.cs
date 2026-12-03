using System.Collections.Generic;

namespace CradleToolkit.Lang
{
    /// <summary>「添加语言」列表里的一项：语言代码 + 显示名 + 游戏自己用的两字母简称（列表里当徽标画）。</summary>
    internal sealed class ClangLocaleInfo
    {
        public ClangLocaleInfo(string code, string badge, string displayName, string note = null)
        {
            Code = code;
            Badge = badge;
            DisplayName = displayName;
            Note = note;
        }

        /// <summary>语言代码，等于 <c>CLAPI.Game.Localization.CurrentLocale</c>（游戏的 family key）的取值。</summary>
        public string Code { get; }

        /// <summary>游戏语言包里写的两字母简称（JP/EN/CN/TC/KR/TH），当徽标用。</summary>
        public string Badge { get; }

        public string DisplayName { get; }

        /// <summary>额外说明，比如默认语言那条。</summary>
        public string Note { get; }
    }

    /// <summary>
    /// 游戏自带的本地化 family 清单，「添加语言」对话框的选项就是这一份——比让用户凭记忆手打
    /// <c>zh-tc</c> 还是 <c>zh-tw</c> 靠谱得多。
    /// <para>
    /// 数据来自游戏目录 <c>AliceInCradle_Data/StreamingAssets/localization/___family_*.txt</c>
    /// 每个文件的首行（第 1 列 = family key，第 2 列 = 两字母简称，第 3 列 = 选项里显示的全名），
    /// 和 <c>CLAPI.Game.Localization.CurrentLocale</c>（直通 <c>XX.TX.getCurrentFamily().key</c>）对得上。
    /// </para>
    /// <para>
    /// family 集合在游戏里不是固定枚举，而是扫 localization 目录动态建出来的，玩家装了第三方
    /// 语言包就会多出别的 key——所以对话框里除了这份清单还留了"自定义代码"的入口，这里只是把
    /// 常用的那几个变成点一下就行。
    /// </para>
    /// </summary>
    internal static class ClangLocaleCatalog
    {
        public static IReadOnlyList<ClangLocaleInfo> BuiltIn { get; } = new[]
        {
            new ClangLocaleInfo("_", "JP", "日本語", "The game's default language; the family key really is a single underscore"),
            new ClangLocaleInfo("en", "EN", "English", "Used as the fallback when no system language matches"),
            new ClangLocaleInfo("zh-cn", "CN", "简体中文"),
            new ClangLocaleInfo("zh-tc", "TC", "繁體中文", "Note it is zh-tc, not zh-tw"),
            new ClangLocaleInfo("ko-kr", "KR", "한국어"),
            new ClangLocaleInfo("th", "TH", "ไทย"),
        };

        /// <summary>已知代码的显示名，用户在自定义框里手打了个已知代码时顺手把名字补上。</summary>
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
