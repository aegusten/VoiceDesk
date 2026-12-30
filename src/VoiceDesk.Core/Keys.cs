namespace VoiceDesk.Core;

/// <summary>
/// Turns key names from the brain ("ctrl+s", "Return", "alt+Tab", "Page_Down") into Windows key numbers.
/// The brain writes names the way Linux tools do, so many spellings of one key are known here.
/// </summary>
public static class Keys
{
    public const int Shift = 0x10, Ctrl = 0x11, Alt = 0x12, Win = 0x5B, Enter = 0x0D, Tab = 0x09;

    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        // The left and the right names of a pair (Shift_L, Shift_R) press the same key.
        ["ctrl"] = Ctrl, ["control"] = Ctrl, ["controll"] = Ctrl, ["controlleft"] = Ctrl, ["ctrll"] = Ctrl,
        ["controlr"] = Ctrl, ["controlright"] = Ctrl, ["ctrlr"] = Ctrl,
        ["alt"] = Alt, ["altl"] = Alt, ["altr"] = Alt, ["option"] = Alt,
        ["shift"] = Shift, ["shiftl"] = Shift, ["shiftr"] = Shift,
        ["super"] = Win, ["superl"] = Win, ["superr"] = Win, ["win"] = Win, ["windows"] = Win, ["cmd"] = Win, ["command"] = Win, ["meta"] = Win,

        ["return"] = Enter, ["enter"] = Enter, ["kpenter"] = Enter,
        ["tab"] = Tab, ["escape"] = 0x1B, ["esc"] = 0x1B, ["space"] = 0x20, ["spacebar"] = 0x20,
        ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["prior"] = 0x21, ["pgup"] = 0x21,
        ["pagedown"] = 0x22, ["next"] = 0x22, ["pgdn"] = 0x22,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["capslock"] = 0x14, ["numlock"] = 0x90, ["scrolllock"] = 0x91, ["pause"] = 0x13,
        ["print"] = 0x2C, ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["snapshot"] = 0x2C,
        // Menu is the Linux name of the context menu key. Windows calls Alt "menu", but the brain does not.
        ["apps"] = 0x5D, ["contextmenu"] = 0x5D, ["menu"] = 0x5D,

        ["minus"] = 0xBD, ["hyphen"] = 0xBD, ["plus"] = 0xBB, ["equal"] = 0xBB, ["equals"] = 0xBB,
        ["comma"] = 0xBC, ["period"] = 0xBE, ["dot"] = 0xBE, ["slash"] = 0xBF, ["backslash"] = 0xDC,
        ["semicolon"] = 0xBA, ["apostrophe"] = 0xDE, ["quote"] = 0xDE, ["grave"] = 0xC0, ["backtick"] = 0xC0,
        ["bracketleft"] = 0xDB, ["bracketright"] = 0xDD,

        ["kpadd"] = 0x6B, ["kpsubtract"] = 0x6D, ["kpmultiply"] = 0x6A, ["kpdivide"] = 0x6F, ["kpdecimal"] = 0x6E,
        ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["mute"] = 0xAD, ["volumemute"] = 0xAD,
        ["playpause"] = 0xB3, ["nexttrack"] = 0xB0, ["prevtrack"] = 0xB1,
    };

    // Signs that sit on a key of their own, and the ones that need Shift, on the US layout.
    private const string Plain = "-=,./\\;'`[]";
    private static readonly int[] PlainKeys = { 0xBD, 0xBB, 0xBC, 0xBE, 0xBF, 0xDC, 0xBA, 0xDE, 0xC0, 0xDB, 0xDD };
    private const string Shifted = "!@#$%^&*()_+{}|:\"<>?~";
    private const string ShiftedBase = "1234567890-=[]\\;',./`";

    /// <summary>Keys that Windows wants flagged as "extended" when they are sent.</summary>
    public static bool IsExtended(int vk) => vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28
        or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0x2C;

    public static bool IsModifier(int vk) => vk is Shift or Ctrl or Alt or Win;

    /// <summary>
    /// One or more key presses, each a list of keys held together. "ctrl+a BackSpace" gives two.
    /// Returns null and says why when a name is not known or a combination has a gap in it.
    /// </summary>
    public static List<int[]>? Parse(string? text, out string problem)
    {
        problem = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            problem = "No key was named.";
            return null;
        }

        var presses = new List<int[]>();
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (string press in words)
        {
            string[]? names = Parts(press, alone: words.Length == 1);
            if (names == null)
            {
                problem = $"This is not a key or a combination: {text.Trim()}. Write a combination without spaces, like ctrl+s, and write plus for the plus key.";
                return null;
            }

            var held = new List<int>();
            foreach (string name in names)
            {
                int[]? keys = One(name);
                if (keys == null)
                {
                    problem = $"Unknown key name: {name}. Use names like ctrl+s, Return, Tab, Escape, Page_Down, F5, alt+Tab, super.";
                    return null;
                }
                foreach (int vk in keys)
                    if (!held.Contains(vk)) held.Add(vk);
            }
            presses.Add(held.ToArray());
        }
        return presses;
    }

    /// <summary>
    /// Splits "ctrl+shift+s" at the plus signs. A plus at the very end ("ctrl++") is the plus key itself.
    /// Gives null when a name is missing, as in "ctrl+" or the lone plus of "ctrl + s": pressed in
    /// pieces, that one would type "+s" into the document instead of saving it.
    /// </summary>
    private static string[]? Parts(string press, bool alone)
    {
        if (press == "+") return alone ? new[] { "+" } : null;
        bool plusKey = press.EndsWith("++", StringComparison.Ordinal);
        string[] parts = (plusKey ? press[..^2] : press).Split('+');
        if (parts.Any(part => part.Length == 0)) return null;
        return plusKey ? parts.Append("+").ToArray() : parts;
    }

    private static int[]? One(string name)
    {
        if (name.Length == 1)
        {
            char c = name[0];
            if (c is >= 'a' and <= 'z') return new[] { c - 'a' + 0x41 };
            if (c is >= 'A' and <= 'Z') return new[] { c - 'A' + 0x41 };
            if (c is >= '0' and <= '9') return new[] { (int)c };
            int plain = Plain.IndexOf(c);
            if (plain >= 0) return new[] { PlainKeys[plain] };
            int shifted = Shifted.IndexOf(c);
            if (shifted >= 0) return new[] { Shift, One(ShiftedBase[shifted].ToString())![0] };
            return null;
        }

        string key = name.Replace("_", "").Replace("-", "");
        if (Named.TryGetValue(key, out int vk)) return new[] { vk };

        // F1 to F24
        if (key.Length is 2 or 3 && (key[0] is 'f' or 'F') && int.TryParse(key.AsSpan(1), out int f) && f is >= 1 and <= 24)
            return new[] { 0x70 + f - 1 };

        // KP_0 to KP_9
        if (key.Length == 3 && key.StartsWith("kp", StringComparison.OrdinalIgnoreCase) && char.IsAsciiDigit(key[2]))
            return new[] { 0x60 + key[2] - '0' };

        return null;
    }
}
