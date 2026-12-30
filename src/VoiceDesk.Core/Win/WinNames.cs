using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace VoiceDesk.Core.Win;

/// <summary>
/// Reads through UI Automation what is under a point and what has the keyboard. The question goes to
/// the other program and hangs when that program does, so each one is asked on a thread of its own
/// and given up after a short wait.
/// </summary>
public sealed class WinNames : INames
{
    /// <summary>The longest one question may take.</summary>
    public const int MostMs = 300;

    /// <summary>The most questions that may hang at one time. Beyond that nothing is asked and nothing is known.</summary>
    internal const int MostHanging = 3;

    /// <summary>How far up a control looks for the button it is part of, and for the dialog it is in.</summary>
    private const int ButtonLevels = 5, DialogLevels = 40;

    /// <summary>How often a page without names is looked at, and how far apart.</summary>
    private const int WakeLooks = 5, WakeMs = 40;

    private const int MostWords = 40, MostLines = 6;

    private static readonly HashSet<string> TerminalPrograms = new()
    {
        "windowsterminal", "conhost", "openconsole", "cmd", "powershell", "pwsh", "bash", "wsl", "mintty", "putty", "kitty",
        "alacritty", "wezterm-gui", "hyper", "tabby", "conemu", "conemu64",
    };

    private int _hanging;

    public ScreenPart At(int x, int y) => Within(MostMs, () => ReadAt(x, y), () => Title(RootAt(x, y)));

    public ScreenPart Focus() => Within(MostMs, ReadFocus, () => Title(GetForegroundWindow()));

    public void Wake() => Start(() => _ = AutomationElement.FocusedElement?.Current.Name);

    /// <summary>The answer, or an unread part with the title of the window when it fails or takes too long.</summary>
    internal ScreenPart Within(int ms, Func<ScreenPart> ask, Func<string> window)
    {
        ScreenPart? answer = null;
        // Not disposed: a question that hangs still sets it later.
        var done = new ManualResetEventSlim();
        bool asked = Start(() =>
        {
            try
            {
                Volatile.Write(ref answer, ask());
            }
            finally
            {
                done.Set();
            }
        });
        if (asked && done.Wait(ms) && Volatile.Read(ref answer) is { } part) return part;

        string title = "";
        try { title = window(); }
        catch (Exception) { /* the question is asked without it */ }
        return ScreenPart.Unread(title);
    }

    /// <summary>Runs it on a thread of its own. False when too many still hang.</summary>
    private bool Start(Action ask)
    {
        if (Interlocked.Increment(ref _hanging) > MostHanging)
        {
            Interlocked.Decrement(ref _hanging);
            return false;
        }
        new Thread(() =>
        {
            try
            {
                ask();
            }
            catch (Exception)
            {
                // The other program closed or refused. The caller finds no answer.
            }
            finally
            {
                Interlocked.Decrement(ref _hanging);
            }
        }) { IsBackground = true, Name = "VoiceDesk names" }.Start();
        return true;
    }

    // ---- The rules, without a window ----

    internal static PartKind KindOf(ControlType type, bool canType)
    {
        if (type == ControlType.Button || type == ControlType.SplitButton || type == ControlType.MenuItem) return PartKind.Button;
        if (type == ControlType.Edit || type == ControlType.Document) return canType ? PartKind.TextBox : PartKind.Document;
        return type == ControlType.CheckBox || type == ControlType.RadioButton || type == ControlType.Tab || type == ControlType.TabItem
            || type == ControlType.ScrollBar || type == ControlType.Slider || type == ControlType.Spinner || type == ControlType.Thumb
            || type == ControlType.ComboBox || type == ControlType.Header || type == ControlType.HeaderItem || type == ControlType.ProgressBar
            ? PartKind.Inert
            : PartKind.Other;
    }

    /// <summary>"btnDeleteAll" as "btn Delete All": the only name some buttons have is the one its maker wrote.</summary>
    internal static string Words(string id) =>
        Regex.Replace(id, @"[_\-.]+|(?<=\p{Ll})(?=\p{Lu})", " ").Trim();

    internal static bool IsDialog(string className, string localType, bool modal) =>
        modal || className == "#32770"
        || localType.Contains("dialog", StringComparison.OrdinalIgnoreCase) || localType.Contains("диалог", StringComparison.OrdinalIgnoreCase);

    internal static bool IsWhole(ControlType type) =>
        type == ControlType.Window || type == ControlType.Pane || type == ControlType.Document || type == ControlType.Group
        || type == ControlType.List || type == ControlType.Tree || type == ControlType.Table || type == ControlType.DataGrid;

    internal static bool IsTerminal(string program, string name) =>
        TerminalPrograms.Contains(program) || name.StartsWith("Terminal ", StringComparison.Ordinal); // the terminal inside an editor

    /// <summary>
    /// True for a page of a browser with nothing in it: its names are not built yet. That is not the
    /// same as an empty spot of a page, so it must not pass for one.
    /// </summary>
    internal static bool IsAsleep(string framework, string className, ControlType type, Func<bool> holdsAnything)
    {
        bool page = type == ControlType.Document && (framework is "Chrome" or "Gecko");
        bool frame = type == ControlType.Pane
            && (className.StartsWith("Chrome_RenderWidget", StringComparison.Ordinal) || className == "MozillaWindowClass");
        return (page || frame) && !holdsAnything();
    }

    // ---- Reading ----

    private static ScreenPart ReadAt(int x, int y)
    {
        AutomationElement hit = AutomationElement.FromPoint(new System.Windows.Point(x, y));
        // Being asked is what wakes a page, so it gets a few more looks within the time there is.
        for (int look = 1; Sleeps(hit); look++)
        {
            if (look == WakeLooks) return ScreenPart.Unread(Title(RootAt(x, y)));
            Thread.Sleep(WakeMs);
            hit = AutomationElement.FromPoint(new System.Windows.Point(x, y));
        }

        (AutomationElement part, PartKind kind) = Acting(hit);
        ScreenPart read = Describe(part, kind, hit, RootAt(x, y));
        // Only a yes needs the dialog around it, and climbing up to it takes time.
        return read.Kind == PartKind.Button && Risk.LetsGoAhead(read.Name) ? read with { Dialog = DialogOf(part) } : read;
    }

    private static bool Sleeps(AutomationElement hit)
    {
        AutomationElement.AutomationElementInformation spot = hit.Current;
        return IsAsleep(spot.FrameworkId, spot.ClassName, spot.ControlType, () => TreeWalker.ControlViewWalker.GetFirstChild(hit) != null);
    }

    private static ScreenPart ReadFocus()
    {
        IntPtr front = GetForegroundWindow();
        AutomationElement? focus = AutomationElement.FocusedElement;
        if (focus == null) return new ScreenPart { Window = Title(front) };

        ScreenPart read = Describe(focus, Kind(focus), focus, front);
        if (!read.Read) return read;
        if (read.Kind != PartKind.Button && IsTerminal(read.Program, read.Name)) return read with { Terminal = true, Lines = LinesOf(focus) };
        return read with { Dialog = DialogOf(focus), DefaultButton = read.Kind == PartKind.Button ? null : DefaultOf(front) };
    }

    /// <summary>The words or the picture on a button are parts of their own. The button around them is what gets clicked.</summary>
    private static (AutomationElement, PartKind) Acting(AutomationElement hit)
    {
        PartKind own = Kind(hit);
        if (own != PartKind.Other) return (hit, own);

        AutomationElement? up = hit;
        for (int level = 0; level < ButtonLevels; level++)
        {
            up = TreeWalker.ControlViewWalker.GetParent(up);
            if (up == null) break;
            ControlType type = up.Current.ControlType;
            if (type == ControlType.Window || type == ControlType.Document || type == ControlType.List || type == ControlType.Tree) break;
            PartKind kind = Kind(up);
            if (kind is PartKind.Button or PartKind.Inert) return (up, kind);
            if (type == ControlType.Hyperlink) return (up, PartKind.Other);
        }
        return (hit, own);
    }

    private static ScreenPart Describe(AutomationElement part, PartKind kind, AutomationElement hit, IntPtr window)
    {
        AutomationElement.AutomationElementInformation about = part.Current;
        string title = Title(window);
        // Our own windows let the click through to something that cannot be seen from here.
        if (about.ProcessId == Environment.ProcessId) return ScreenPart.Unread(title);

        string name = about.Name;
        if (string.IsNullOrWhiteSpace(name)) name = about.HelpText;
        if (string.IsNullOrWhiteSpace(name) && !ReferenceEquals(part, hit)) name = hit.Current.Name;
        if (string.IsNullOrWhiteSpace(name) && kind == PartKind.Button)
        {
            name = Words(about.AutomationId);
            // The arrows of a scroll bar, a list box or a tree are buttons without names, and harmless.
            if (name.Length == 0 && TreeWalker.ControlViewWalker.GetParent(part) is { } around
                && (Kind(around) == PartKind.Inert || around.Current.ControlType == ControlType.TreeItem)) kind = PartKind.Inert;
        }

        // A menu has no title of its own. The window it belongs to is the one in front.
        if (title.Length == 0) title = Title(GetForegroundWindow());
        return new ScreenPart
        {
            Kind = kind,
            Whole = IsWhole(about.ControlType),
            Name = name ?? "",
            Window = title,
            Program = Behind(ProgramOf(about.ProcessId), () =>
            {
                GetWindowThreadProcessId(window, out uint owner);
                return ProgramOf((int)owner);
            }),
            Id = string.Join('.', part.GetRuntimeId() ?? Array.Empty<int>()),
        };
    }

    /// <summary>Some programs draw themselves with a browser inside. What counts is the program the window belongs to.</summary>
    internal static string Behind(string program, Func<string> ofWindow) => program == "msedgewebview2" ? ofWindow() : program;

    private static string ProgramOf(int id)
    {
        using Process program = Process.GetProcessById(id);
        return program.ProcessName.ToLowerInvariant();
    }

    private static PartKind Kind(AutomationElement part)
    {
        ControlType type = part.Current.ControlType;
        return KindOf(type, (type == ControlType.Edit || type == ControlType.Document) && CanType(part, type));
    }

    private static bool CanType(AutomationElement part, ControlType type)
    {
        if (part.TryGetCurrentPattern(ValuePattern.Pattern, out object value)) return !((ValuePattern)value).Current.IsReadOnly;
        if (type == ControlType.Edit) return true;
        // A page in a browser is a document as well, and there Delete may throw a mail away.
        return part.Current.FrameworkId is not ("Chrome" or "Gecko") && part.TryGetCurrentPattern(TextPattern.Pattern, out _);
    }

    /// <summary>The title and the words of the dialog this is in, or null.</summary>
    private static string? DialogOf(AutomationElement part)
    {
        // All that is wanted comes along with each step up. Asked one by one, a deep page would take too long.
        var wanted = new CacheRequest();
        wanted.Add(AutomationElement.NameProperty);
        wanted.Add(AutomationElement.ClassNameProperty);
        wanted.Add(AutomationElement.ControlTypeProperty);
        wanted.Add(AutomationElement.LocalizedControlTypeProperty);
        wanted.Add(WindowPattern.IsModalProperty);

        AutomationElement? up = part.GetUpdatedCache(wanted);
        for (int level = 0; up != null && level < DialogLevels; level++)
        {
            AutomationElement.AutomationElementInformation about = up.Cached;
            bool modal = up.GetCachedPropertyValue(WindowPattern.IsModalProperty) is true;
            if (IsDialog(about.ClassName, about.LocalizedControlType, modal))
            {
                var words = new StringBuilder(about.Name);
                using (wanted.Activate())
                {
                    AutomationElementCollection texts = up.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
                    for (int i = 0; i < texts.Count && i < MostWords; i++) words.Append(' ').Append(texts[i].Cached.Name);
                }
                return words.ToString();
            }
            if (about.ControlType == ControlType.Window) return null;
            up = TreeWalker.ControlViewWalker.GetParent(up, wanted);
        }
        return null;
    }

    /// <summary>The name of the button Return presses in a classic dialog. Other windows do not tell.</summary>
    private static string? DefaultOf(IntPtr dialog)
    {
        if (ClassOf(dialog) != "#32770") return null;
        if (SendMessageTimeoutW(dialog, DM_GETDEFID, UIntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 100, out UIntPtr answer) == IntPtr.Zero) return null;
        uint found = (uint)answer;
        if (found >> 16 != DC_HASDEFID) return null;
        IntPtr button = GetDlgItem(dialog, (int)(found & 0xFFFF));
        return button == IntPtr.Zero ? null : AutomationElement.FromHandle(button).Current.Name;
    }

    private static IReadOnlyList<string> LinesOf(AutomationElement terminal)
    {
        if (!terminal.TryGetCurrentPattern(TextPattern.Pattern, out object pattern))
        {
            AutomationElement? inside = terminal.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.IsTextPatternAvailableProperty, true));
            if (inside == null || !inside.TryGetCurrentPattern(TextPattern.Pattern, out pattern)) return Array.Empty<string>();
        }
        return ((TextPattern)pattern).GetVisibleRanges()
            .SelectMany(range => range.GetText(-1).Split('\n'))
            .Select(line => line.TrimEnd()).Where(line => line.Length > 0)
            .TakeLast(MostLines).ToArray();
    }

    // ---- Windows ----

    private const uint GA_ROOT = 2, DM_GETDEFID = 0x0400, SMTO_ABORTIFHUNG = 2, DC_HASDEFID = 0x534B;

    private static IntPtr RootAt(int x, int y) => GetAncestor(WindowFromPoint(new Native.POINT { x = x, y = y }), GA_ROOT);

    private static string Title(IntPtr window)
    {
        var text = new char[512];
        int length = window == IntPtr.Zero ? 0 : Native.GetWindowTextW(window, text, text.Length);
        return new string(text, 0, length);
    }

    private static string ClassOf(IntPtr window)
    {
        var text = new char[256];
        return new string(text, 0, GetClassNameW(window, text, text.Length));
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Native.POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint which);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr window, [Out] char[] name, int most);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDlgItem(IntPtr dialog, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam, uint flags, uint ms, out UIntPtr answer);
}
