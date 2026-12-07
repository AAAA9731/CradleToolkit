using System.Globalization;
using System.Windows.Input;
using CradleLoader.Addons.Authoring;

namespace CradleToolkit.Addons.DefinitionEditor;

/// <summary>
/// Converts keys into key names from <see cref="AddonSkillKeys.All"/> (Input System notation) while recording a trigger key.
/// </summary>
internal static class AddonKeyRecorder
{
    /// <summary>Converts a Win32 virtual key code to a key name; returns null if not recognized. <paramref name="lParam"/> distinguishes left/right and numpad Enter.</summary>
    public static string? FromVirtualKey(int vk, long lParam)
    {
        // Bit 24 of lParam is the extended-key flag; right Shift is identified by scan code 0x36.
        bool extended = ((lParam >> 24) & 1) != 0;
        int scan = (int)((lParam >> 16) & 0xFF);
        if (vk is >= 0x41 and <= 0x5A)
        {
            return ((char)vk).ToString();
        }

        if (vk is >= 0x30 and <= 0x39)
        {
            return "Digit" + (char)vk;
        }

        if (vk is >= 0x70 and <= 0x7B)
        {
            return "F" + (vk - 0x6F).ToString(CultureInfo.InvariantCulture);
        }

        if (vk is >= 0x60 and <= 0x69)
        {
            return "Numpad" + (vk - 0x60).ToString(CultureInfo.InvariantCulture);
        }

        return vk switch
        {
            0x6A => "NumpadMultiply",
            0x6B => "NumpadPlus",
            0x6D => "NumpadMinus",
            0x6E => "NumpadPeriod",
            0x6F => "NumpadDivide",
            0x0D => extended ? "NumpadEnter" : "Enter",
            0x20 => "Space",
            0x09 => "Tab",
            0x08 => "Backspace",
            0x2D => "Insert",
            0x2E => "Delete",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x25 => "LeftArrow",
            0x26 => "UpArrow",
            0x27 => "RightArrow",
            0x28 => "DownArrow",
            0xC0 => "Backquote",
            0xBD => "Minus",
            0xBB => "Equals",
            0xDB => "LeftBracket",
            0xDD => "RightBracket",
            0xDC => "Backslash",
            0xBA => "Semicolon",
            0xDE => "Quote",
            0xBC => "Comma",
            0xBE => "Period",
            0xBF => "Slash",
            0x10 => scan == 0x36 ? "RightShift" : "LeftShift",
            0xA0 => "LeftShift",
            0xA1 => "RightShift",
            0x11 => extended ? "RightCtrl" : "LeftCtrl",
            0xA2 => "LeftCtrl",
            0xA3 => "RightCtrl",
            0x12 => extended ? "RightAlt" : "LeftAlt",
            0xA4 => "LeftAlt",
            0xA5 => "RightAlt",
            0x1B => "Escape",
            0x14 => "CapsLock",
            0x5B => "LeftMeta",
            0x5C => "RightMeta",
            _ => null,
        };
    }

    /// <summary>Converts a WPF <see cref="Key"/> to a key name; WPF reports left and right modifiers separately (mapped to 0xA0–0xA5). Returns null for <see cref="Key.None"/>.</summary>
    public static string? FromWpfKey(Key key) => key == Key.None ? null : FromVirtualKey(KeyInterop.VirtualKeyFromKey(key), 0);

    /// <summary>Key name shown while recording: left and right Ctrl and Alt are merged; Shift keeps left and right.</summary>
    public static string Label(string name) => name switch
    {
        "LeftCtrl" or "RightCtrl" => "Ctrl",
        "LeftShift" => "LShift",
        "RightShift" => "RShift",
        "LeftAlt" or "RightAlt" => "Alt",
        _ => AddonSkillKeys.KeyLabel(name),
    };
}
