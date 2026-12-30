using System.Runtime.InteropServices;
using VoiceDesk.Core;

namespace VoiceDesk.App;

/// <summary>
/// The few Windows calls the bar and the drawing layer need and WPF does not offer. All of them
/// want a window handle, so none runs before a window is really shown.
/// </summary>
internal static class WindowNative
{
    public const int OnTop = 0x8;                 // WS_EX_TOPMOST: above the windows that are not
    public const int Transparent = 0x20;          // WS_EX_TRANSPARENT: mouse input falls through to what is below
    public const int ToolWindow = 0x80;           // WS_EX_TOOLWINDOW: not in the taskbar, not in Alt+Tab
    public const int Layered = 0x80000;           // WS_EX_LAYERED: see-through
    public const int NoActivate = 0x08000000;     // WS_EX_NOACTIVATE: a click does not give it the keyboard

    private const int ExStyle = -20;              // GWL_EXSTYLE
    private const uint LeaveOutOfPictures = 0x11; // WDA_EXCLUDEFROMCAPTURE
    private const int CornerPreference = 33;      // DWMWA_WINDOW_CORNER_PREFERENCE
    private const int Round = 2;                  // DWMWCP_ROUND
    private const uint KeepKeyboard = 0x10;       // SWP_NOACTIVATE
    private static readonly IntPtr AboveAll = new(-1); // HWND_TOPMOST

    [StructLayout(LayoutKind.Sequential)]
    private struct Edges
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Spot
    {
        public int X, Y;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Edges edges);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Spot spot);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr window);

    /// <summary>The desktop itself. It can always take the keyboard when no other window is left to give it to.</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetShellWindow();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static int Styles(IntPtr window) => GetWindowLong(window, ExStyle);

    public static void AddStyles(IntPtr window, int styles) => SetWindowLong(window, ExStyle, Styles(window) | styles);

    public static void DropStyles(IntPtr window, int styles) => SetWindowLong(window, ExStyle, Styles(window) & ~styles);

    /// <summary>
    /// Keeps the window out of screen pictures, so the brain never sees our own windows and never
    /// tries to click them. False when Windows says no.
    /// </summary>
    public static bool LeaveOutOfScreenPictures(IntPtr window) => SetWindowDisplayAffinity(window, LeaveOutOfPictures);

    public static bool IsLeftOutOfScreenPictures(IntPtr window) =>
        GetWindowDisplayAffinity(window, out uint affinity) && affinity == LeaveOutOfPictures;

    /// <summary>Rounded corners as Windows 11 draws them. Older Windows says no and keeps the corners square.</summary>
    public static void RoundCorners(IntPtr window)
    {
        int round = Round;
        DwmSetWindowAttribute(window, CornerPreference, ref round, sizeof(int));
    }

    /// <summary>Where the window is on the screen, in real pixels. Null when Windows does not know the window.</summary>
    public static ScreenBox? Place(IntPtr window) =>
        GetWindowRect(window, out Edges e) ? new ScreenBox(e.Left, e.Top, e.Right - e.Left, e.Bottom - e.Top) : null;

    /// <summary>
    /// Lays the window exactly over a part of the screen, in real pixels, above the other windows
    /// and without giving it the keyboard. False when Windows says no.
    /// </summary>
    public static bool Cover(IntPtr window, ScreenBox area) =>
        SetWindowPos(window, AboveAll, area.X, area.Y, area.Width, area.Height, KeepKeyboard);

    /// <summary>The window a click at this real screen point would go to. A window that lets clicks through is never the answer.</summary>
    public static IntPtr At(int x, int y) => WindowFromPoint(new Spot { X = x, Y = y });
}
