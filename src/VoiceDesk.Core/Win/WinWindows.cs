using System.Runtime.InteropServices;

namespace VoiceDesk.Core.Win;

/// <summary>The windows that are open on the desktop right now.</summary>
public static class WinWindows
{
    /// <summary>
    /// The titles of the windows that can show up in a screen picture: top-level, visible, not
    /// minimized and not cloaked. Windows cloaks what sits on another virtual desktop and store
    /// apps that are put to sleep. A window with no title has nothing to match and is left out.
    /// </summary>
    public static List<string> Titles()
    {
        var titles = new List<string>();
        Native.WNDENUMPROC each = (window, _) =>
        {
            if (!Native.IsWindowVisible(window) || Native.IsIconic(window)) return true;
            if (Native.DwmGetWindowAttribute(window, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;

            int length = Native.GetWindowTextLengthW(window);
            if (length <= 0) return true;
            var text = new char[length + 1];
            int copied = Native.GetWindowTextW(window, text, text.Length);
            if (copied > 0) titles.Add(new string(text, 0, copied));
            return true;
        };

        // A list that could not be read must not pass for "nothing private is open".
        if (!Native.EnumWindows(each, IntPtr.Zero))
            throw new InvalidOperationException($"The open windows could not be listed (error {Marshal.GetLastWin32Error()}).");
        return titles;
    }
}
