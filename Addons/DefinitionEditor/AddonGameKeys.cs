using System.Collections.Generic;
using System.Linq;
using CradleLoader.Addons.Authoring;

namespace CradleToolkit.Addons.DefinitionEditor;

/// <summary>
/// 游戏在游玩中占用的按键，用来提示技能触发键和游戏重复。动作名和技能组合取自游戏英文文本（en_tx_config 的 Keyconfig_name_*，en_tx_skill 的 Skill_title_*、Skill_manipulate_*），默认键位见游戏的 XX.KEY 类。
/// </summary>
internal static class AddonGameKeys
{
    /// <summary>游戏按键在游玩中的作用。方向键只列上：XX.KEY 里跳（JUMP）默认也绑在 upArrow。</summary>
    private static readonly (string Button, string Action)[] ButtonActions =
    {
        ("ta", "Jump"),
        ("z", "Attack"),
        ("x", "Magic"),
        ("c", "Change target, Check/Talk"),
        ("a", "Map"),
        ("s", "Other"),
        ("d", "Item"),
        ("lsh", "Dodge"),
    };

    /// <summary>键盘键在游玩中的作用；默认对应游戏按键的键（Z、方向键等）不在这里，见 <see cref="ButtonActions"/>。</summary>
    private static readonly (string Key, string Action)[] KeyActions =
    {
        ("Space", "Run"),
        ("F1", "Basic Spell"),
        ("F2", "Spell ←"),
        ("F3", "Spell ↓"),
        ("F4", "Spell ↑"),
        ("F5", "Spell →"),
        ("F9", "CradleLoader's .ceffect debugging, when a mod enables it"),
        ("Backquote", "the CradleLoader console (its default key)"),
    };

    /// <summary>
    /// 游戏自带技能的按键组合。每个槽位里 <c>|</c> 分隔的任一按键按住即可。只列两个槽位以上的；单槽位的就是一个按键，由 Overlaps 的按键作用列表覆盖。
    /// </summary>
    private static readonly (string Name, string Note, string[] Slots)[] Skills =
    {
        ("Sliding", "", new[] { "ba", "z" }),
        ("Dodge", "", new[] { "lsh", "la|ra" }),
        ("Shield Bash", "", new[] { "lsh", "z" }),
        ("Orbital Shield", "", new[] { "lsh", "la|ra", "z" }),
        ("Burst", "hold", new[] { "x", "z" }),
        ("Cyclone Slash", "in mid-air", new[] { "z", "la|ra" }),
        ("Comet Dive", "in mid-air", new[] { "z", "ba" }),
        ("Feline Reflexes", "", new[] { "lsh", "la|ra" }),
        ("Dancing Slash", "", new[] { "la|ra", "z" }),
    };

    /// <summary>
    /// 触发键和游戏重复的提示，如 <c>⚠ Same keys as the game's Attack (Z), ...</c>；不重复或写法不对时返回空串。
    /// </summary>
    public static string Overlaps(string spec)
    {
        if (!AddonSkillKeys.TryParse(spec, out string[] gameButtons, out AddonKeyModifiers modifiers, out string[] keys))
        {
            return string.Empty;
        }

        // 键盘键按默认键位换成游戏按键（Z 到 z，方向键到 ta/ba/la/ra），Shift 算 lsh。
        var pressed = new HashSet<string>(gameButtons);
        foreach (string key in keys)
        {
            string button = AddonSkillKeys.DefaultGameButton(key);
            if (button.Length > 0)
            {
                pressed.Add(button);
            }
        }

        if ((modifiers & AddonKeyModifiers.Shift) != 0)
        {
            pressed.Add("lsh");
        }

        var items = new List<string>();

        // 每个槽位都有一个键在触发键里，才算重复。
        foreach ((string name, string note, string[] slots) in Skills)
        {
            if (!slots.All(slot => slot.Split('|').Any(button => pressed.Contains(button))))
            {
                continue;
            }

            string label = string.Join(" + ", slots.Select(slot => string.Join(" / ", slot.Split('|').Select(AddonSkillKeys.ButtonLabel))));
            items.Add(name + " (" + label + (note.Length > 0 ? ", " + note : string.Empty) + ")");
        }

        // 按 GameButtons 的顺序列出游戏按键的作用。
        foreach (string button in AddonSkillKeys.GameButtons)
        {
            if (!pressed.Contains(button))
            {
                continue;
            }

            foreach ((string entryButton, string action) in ButtonActions)
            {
                if (entryButton == button)
                {
                    items.Add(action + " (" + AddonSkillKeys.ButtonLabel(button) + ")");
                }
            }
        }

        // 已映射到游戏按键的键在上面列过，这里只列其它键。
        foreach (string key in keys)
        {
            if (AddonSkillKeys.DefaultGameButton(key).Length > 0)
            {
                continue;
            }

            foreach ((string entryKey, string action) in KeyActions)
            {
                if (entryKey == key)
                {
                    items.Add(action + " (" + AddonSkillKeys.KeyLabel(key) + ")");
                }
            }
        }

        if (items.Count == 0)
        {
            return string.Empty;
        }

        return "⚠ Same keys as the game's " + string.Join(", ", items) + ". The game still does those too.";
    }
}
