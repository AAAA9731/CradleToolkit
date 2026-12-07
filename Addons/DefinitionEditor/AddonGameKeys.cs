using System.Collections.Generic;
using System.Linq;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.DefinitionEditor;

/// <summary>
/// Keys the game uses during play, used to warn when a skill trigger key clashes with the game. Action names and skill combinations come from the game's English text (Keyconfig_name_* in en_tx_config; Skill_title_* and Skill_manipulate_* in en_tx_skill); default bindings are in the game's XX.KEY class.
/// </summary>
internal static class AddonGameKeys
{
    /// <summary>What each game button does during play. Of the arrow keys only up is listed: in XX.KEY jump (JUMP) is also bound to upArrow by default.</summary>
    private static readonly (string Button, string Action)[] ButtonActions =
    {
        ("ta", Strings.Addons_Jump),
        ("z", Strings.Addons_Attack),
        ("x", Strings.Addons_Magic),
        ("c", Strings.Addons_ChangeTargetCheckTalk),
        ("a", Strings.Addons_Map),
        ("s", Strings.Addons_Other),
        ("d", Strings.Addons_Item),
        ("lsh", Strings.Addons_Dodge),
    };

    /// <summary>What each keyboard key does during play; keys that map to game buttons by default (Z, arrow keys and so on) are not here, see <see cref="ButtonActions"/>.</summary>
    private static readonly (string Key, string Action)[] KeyActions =
    {
        ("Space", Strings.Addons_Run),
        ("F1", Strings.Addons_BasicSpell),
        ("F2", Strings.Addons_Spell),
        ("F3", Strings.Addons_Spell2),
        ("F4", Strings.Addons_Spell3),
        ("F5", Strings.Addons_Spell4),
        ("Backquote", Strings.Addons_TheCradleLoaderConsoleItsDefaultKey),
    };

    /// <summary>
    /// Key combinations of the game's built-in skills. In each slot, holding any of the keys separated by <c>|</c> counts. Only skills with two or more slots are listed; a single slot is one key and is covered by the key action list in Overlaps.
    /// </summary>
    private static readonly (string Name, string Note, string[] Slots)[] Skills =
    {
        ("Sliding", "", new[] { "ba", "z" }),
        ("Dodge", "", new[] { "lsh", "la|ra" }),
        ("Shield Bash", "", new[] { "lsh", "z" }),
        ("Orbital Shield", "", new[] { "lsh", "la|ra", "z" }),
        ("Burst", Strings.Addons_Hold, new[] { "x", "z" }),
        ("Cyclone Slash", Strings.Addons_InMidAir, new[] { "z", "la|ra" }),
        ("Comet Dive", Strings.Addons_InMidAir, new[] { "z", "ba" }),
        ("Feline Reflexes", "", new[] { "lsh", "la|ra" }),
        ("Dancing Slash", "", new[] { "la|ra", "z" }),
    };

    /// <summary>
    /// Warning when the trigger key clashes with the game, such as <c>⚠ Same keys as the game's Attack (Z), ...</c>; empty when there is no clash or the notation is wrong.
    /// </summary>
    public static string Overlaps(string spec)
    {
        if (!AddonSkillKeys.TryParse(spec, out string[] gameButtons, out AddonKeyModifiers modifiers, out string[] keys))
        {
            return string.Empty;
        }

        // Map keyboard keys to game buttons by the default bindings (Z to z, arrow keys to ta/ba/la/ra); Shift counts as lsh.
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

        // A clash only when every slot has one of its keys in the trigger key.
        foreach ((string name, string note, string[] slots) in Skills)
        {
            if (!slots.All(slot => slot.Split('|').Any(button => pressed.Contains(button))))
            {
                continue;
            }

            string label = string.Join(" + ", slots.Select(slot => string.Join(" / ", slot.Split('|').Select(AddonSkillKeys.ButtonLabel))));
            items.Add(name + " (" + label + (note.Length > 0 ? ", " + note : string.Empty) + ")");
        }

        // List game button actions in GameButtons order.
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

        // Keys mapped to game buttons were listed above; only other keys here.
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

        return Strings.Addons_SameKeysAsTheGameS + string.Join(Strings.Addons_Symbol3, items) + Strings.Addons_TheGameStillDoesThoseToo;
    }
}
