namespace MinShell.Hotkeys;

[Flags]
public enum KeyMods { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

/// <summary>Parses bind strings such as "alt+shift+1" or "win+enter" into modifiers + virtual-key code.</summary>
public static class KeyParser
{
    private static readonly Dictionary<string, int> Names = BuildNames();

    private static Dictionary<string, int> BuildNames()
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["enter"] = 0x0D, ["return"] = 0x0D, ["space"] = 0x20, ["tab"] = 0x09,
            ["esc"] = 0x1B, ["escape"] = 0x1B, ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E,
            ["insert"] = 0x2D, ["ins"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23,
            ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
            ["print"] = 0x2C, ["printscreen"] = 0x2C,
            ["comma"] = 0xBC, ["period"] = 0xBE, ["minus"] = 0xBD, ["plus"] = 0xBB, ["equals"] = 0xBB,
            ["semicolon"] = 0xBA, ["slash"] = 0xBF, ["backslash"] = 0xDC,
            ["bracketleft"] = 0xDB, ["bracketright"] = 0xDD, ["quote"] = 0xDE, ["backtick"] = 0xC0,
            [","] = 0xBC, ["."] = 0xBE, ["-"] = 0xBD, ["="] = 0xBB, [";"] = 0xBA, ["/"] = 0xBF,
            ["\\"] = 0xDC, ["["] = 0xDB, ["]"] = 0xDD, ["'"] = 0xDE, ["`"] = 0xC0,
        };
        for (var c = 'a'; c <= 'z'; c++) d[c.ToString()] = char.ToUpperInvariant(c);
        for (var c = '0'; c <= '9'; c++) { d[c.ToString()] = c; d["numpad" + c] = 0x60 + (c - '0'); }
        for (var i = 1; i <= 24; i++) d["f" + i] = 0x6F + i;
        return d;
    }

    /// <summary>
    /// Win+L (with any other modifiers) locks the workstation inside the OS; swallowing it is unreliable and
    /// would risk a user locked out of their own binds, so it is never bindable.
    /// </summary>
    public static bool IsReserved(KeyMods mods, int vk) => (mods & KeyMods.Win) != 0 && vk == 0x4C;

    public static bool TryParse(string? text, out KeyMods mods, out int vk, out string error)
    {
        mods = KeyMods.None; vk = 0; error = "";
        if (string.IsNullOrWhiteSpace(text)) { error = "empty bind"; return false; }
        var s = text.Trim();
        // "alt++" means alt + the plus key.
        if (s.EndsWith("++")) s = s[..^2] + "+plus";
        var found = false;
        foreach (var raw in s.Split('+'))
        {
            var tok = raw.Trim().ToLowerInvariant();
            if (tok.Length == 0) { error = "empty token"; return false; }
            switch (tok)
            {
                case "ctrl": case "control": case "lctrl": case "rctrl": mods |= KeyMods.Ctrl; continue;
                case "alt": case "lalt": case "ralt": mods |= KeyMods.Alt; continue;
                case "shift": case "lshift": case "rshift": mods |= KeyMods.Shift; continue;
                case "win": case "super": case "meta": case "windows": case "lwin": case "rwin": mods |= KeyMods.Win; continue;
            }
            if (found) { error = $"more than one key ('{tok}')"; return false; }
            if (!Names.TryGetValue(tok, out vk)) { error = $"unknown key '{tok}'"; return false; }
            found = true;
        }
        if (!found) { error = "no key (only modifiers)"; return false; }
        return true;
    }
}
