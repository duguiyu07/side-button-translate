using System.Windows.Input;

namespace SideButtonTranslate.Models;

public static class HotkeyBinding
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    public const uint DefaultModifiers = ModControl | ModAlt;
    public const uint DefaultKey = 0x54; // T

    public const uint VkEscape = 0x1B;

    public static bool IsModifierVk(uint vkCode) => vkCode is
        0x10 or // VK_SHIFT
        0x11 or // VK_CONTROL
        0x12 or // VK_MENU
        0x5B or // VK_LWIN
        0x5C or // VK_RWIN
        0xA0 or // VK_LSHIFT
        0xA1 or // VK_RSHIFT
        0xA2 or // VK_LCONTROL
        0xA3 or // VK_RCONTROL
        0xA4 or // VK_LMENU
        0xA5;   // VK_RMENU

    public static bool IsFunctionVk(uint vkCode) => vkCode is >= 0x70 and <= 0x87; // F1 - F24

    public static bool IsValid(uint modifiers, uint vkCode)
    {
        if (vkCode == 0 || vkCode == VkEscape || IsModifierVk(vkCode))
            return false;

        return modifiers != 0 || IsFunctionVk(vkCode);
    }

    public static string FormatDisplay(uint modifiers, uint vkCode)
    {
        var parts = new List<string>(5);
        if ((modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((modifiers & ModShift) != 0) parts.Add("Shift");
        if ((modifiers & ModWin) != 0) parts.Add("Win");

        if (vkCode != 0)
            parts.Add(FormatKeyName(vkCode));

        return parts.Count > 0 ? string.Join(" + ", parts) : string.Empty;
    }

    private static string FormatKeyName(uint vkCode)
    {
        if (vkCode is >= 0x41 and <= 0x5A) // A-Z
            return ((char)vkCode).ToString();

        if (vkCode is >= 0x30 and <= 0x39) // 0-9
            return ((char)vkCode).ToString();

        if (vkCode is >= 0x70 and <= 0x87) // F1-F24
            return $"F{vkCode - 0x6F}";

        if (vkCode is >= 0x60 and <= 0x69) // Numpad 0-9
            return $"Num{vkCode - 0x60}";

        return vkCode switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrintScreen",
            0x2D => "Insert",
            0x2E => "Delete",
            0x6A => "Num*",
            0x6B => "Num+",
            0x6D => "Num-",
            0x6E => "Num.",
            0x6F => "Num/",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => KeyInterop.KeyFromVirtualKey((int)vkCode) is Key k && k != Key.None
                ? k.ToString()
                : $"0x{vkCode:X2}"
        };
    }
}
