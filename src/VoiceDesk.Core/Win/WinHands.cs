using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VoiceDesk.Core.Win;

/// <summary>
/// The few Windows calls the hands need, behind one seam. The plain tests put a recorder in its
/// place, so the rules of the hands are tested without anything reaching the real desktop.
/// </summary>
internal interface IDesktop
{
    /// <summary>Hands the events to Windows in one go. Throws InvalidOperationException when Windows does not take them all.</summary>
    void Send(params Native.INPUT[] events);

    (int X, int Y) Cursor();

    /// <summary>Sets the pointer with no input event of ours, so without the mark.</summary>
    void PutCursor(int x, int y);

    /// <summary>All screens together, in real pixels.</summary>
    ScreenBox Box();

    int ScanCode(int vk);
    long NowMs();
    void Sleep(int ms);
}

/// <summary>The real desktop.</summary>
internal sealed class WinDesktop : IDesktop
{
    private static readonly int InputSize = Marshal.SizeOf<Native.INPUT>();

    public void Send(params Native.INPUT[] events)
    {
        uint taken = Native.SendInput((uint)events.Length, events, InputSize);
        if (taken != events.Length)
            throw new InvalidOperationException($"Windows took {taken} of {events.Length} input events (error {Marshal.GetLastWin32Error()}).");
    }

    public (int X, int Y) Cursor()
    {
        if (!Native.GetCursorPos(out Native.POINT at))
            throw new InvalidOperationException($"The mouse position could not be read (error {Marshal.GetLastWin32Error()}).");
        return (at.x, at.y);
    }

    public void PutCursor(int x, int y) => Native.SetCursorPos(x, y);

    public ScreenBox Box() => new(
        Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
        Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));

    public int ScanCode(int vk) => (int)Native.MapVirtualKeyW((uint)vk, Native.MAPVK_VK_TO_VSC);

    // Finer than the system tick, which moves in steps of about 16 ms and would make a glide jerky.
    public long NowMs() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    public void Sleep(int ms) => Thread.Sleep(ms);
}

/// <summary>
/// The real mouse and keyboard, through SendInput. One thread acts at a time, and LetGo may come
/// from any other thread in the middle of an action.
/// </summary>
public sealed class WinHands : IHands
{
    /// <summary>
    /// Every event these hands send carries this number ("VOIC"), so the watch can tell our input
    /// from the person's.
    /// </summary>
    public const nuint OwnMark = 0x564F4943;

    /// <summary>The mark that is sent. Tests set it to zero to play the person.</summary>
    internal static UIntPtr Mark = OwnMark;

    private const int StepMs = 10, PressMs = 30, BetweenClicksMs = 60, NotchGapMs = 10, TypeMs = 5;

    /// <summary>A landing this close to the target is a rounding slip and gets one more marked try.</summary>
    private const int NearMiss = 2;

    private readonly IDesktop _desk;
    private readonly object _gate = new();

    // What these hands hold right now, in the order it was pressed.
    private readonly List<Held> _held = new();

    // Goes up with every LetGo, so a click or a wheel run that is still going sees it and ends.
    private volatile int _letGoes;

    private readonly record struct Held(bool IsButton, int Code);

    public WinHands() : this(new WinDesktop())
    {
    }

    internal WinHands(IDesktop desk) => _desk = desk;

    public (int X, int Y) Where() => _desk.Cursor();

    public void Move(int x, int y, int glideMs, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();

        var from = _desk.Cursor();
        if (glideMs > 0 && from != (x, y))
        {
            // The spot follows the clock, not a count of steps: a sleep often takes longer than asked.
            long start = _desk.NowMs();
            while (true)
            {
                long left = glideMs - (_desk.NowMs() - start);
                if (left <= 0) break;
                _desk.Sleep((int)Math.Min(StepMs, left));
                stop.ThrowIfCancellationRequested();

                long passed = _desk.NowMs() - start;
                if (passed >= glideMs) break;
                double part = Ease((double)passed / glideMs);
                MoveTo(from.X + (int)Math.Round((x - from.X) * part), from.Y + (int)Math.Round((y - from.Y) * part));
            }
        }
        Land(x, y);
    }

    public void Down(MouseButton button)
    {
        Native.INPUT down = Mouse(Flag(button, down: true));
        lock (_gate)
        {
            _desk.Send(down);
            Hold(new Held(true, (int)button));
        }
    }

    public void Up(MouseButton button)
    {
        Native.INPUT up = Mouse(Flag(button, down: false));
        lock (_gate)
        {
            _desk.Send(up);
            _held.Remove(new Held(true, (int)button));
        }
    }

    public void Click(MouseButton button, int times)
    {
        int letGoes = _letGoes;
        for (int i = 0; i < times; i++)
        {
            if (i > 0)
            {
                _desk.Sleep(BetweenClicksMs);
                if (_letGoes != letGoes) return;
            }
            Down(button);
            _desk.Sleep(PressMs);
            if (_letGoes != letGoes) return; // LetGo has released the button already
            Up(button);
        }
    }

    public void Wheel(int notches, bool sideways)
    {
        int letGoes = _letGoes;
        uint wheel = sideways ? Native.MOUSEEVENTF_HWHEEL : Native.MOUSEEVENTF_WHEEL;
        int turn = notches > 0 ? Native.WHEEL_DELTA : -Native.WHEEL_DELTA;
        long count = Math.Abs((long)notches);
        for (long i = 0; i < count; i++)
        {
            if (i > 0)
            {
                _desk.Sleep(NotchGapMs);
                if (_letGoes != letGoes) return;
            }
            _desk.Send(Mouse(wheel, data: turn));
        }
    }

    public void Type(string text, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (char unit in text)
        {
            stop.ThrowIfCancellationRequested();
            switch (unit)
            {
                case '\r':
                    continue;
                case '\n':
                    Press(Keys.Enter);
                    break;
                case '\t':
                    Press(Keys.Tab);
                    break;
                default:
                    _desk.Send(Sign(unit, up: false), Sign(unit, up: true));
                    break;
            }

            // The first half of a two-part sign is no character yet: the pause comes after the second half.
            if (!char.IsHighSurrogate(unit)) _desk.Sleep(TypeMs);
        }
    }

    public void KeyDown(int vk)
    {
        Native.INPUT down = Key(vk, up: false);
        lock (_gate)
        {
            _desk.Send(down);
            Hold(new Held(false, vk));
        }
    }

    public void KeyUp(int vk)
    {
        Native.INPUT up = Key(vk, up: true);
        lock (_gate)
        {
            _desk.Send(up);
            _held.Remove(new Held(false, vk));
        }
    }

    /// <summary>
    /// Releases what these hands pressed, last pressed first, and ends a click or wheel run that is
    /// still going. Keys and buttons the person holds are not on the list and are left alone.
    /// </summary>
    public void LetGo()
    {
        lock (_gate)
        {
            _letGoes++;
            for (int i = _held.Count - 1; i >= 0; i--)
            {
                Held held = _held[i];
                try
                {
                    _desk.Send(held.IsButton ? Mouse(Flag((MouseButton)held.Code, down: false)) : Key(held.Code, up: true));
                    _held.RemoveAt(i);
                }
                catch (InvalidOperationException)
                {
                    // Windows refused this one. It stays on the list, so the next LetGo tries it again.
                }
            }
        }
    }

    private void Hold(Held held)
    {
        if (!_held.Contains(held)) _held.Add(held);
    }

    private void Press(int vk) => _desk.Send(Key(vk, up: false), Key(vk, up: true));

    /// <summary>
    /// Ends a move on the exact pixel. Windows takes the spot on a scale of 0 to 65535 and may round
    /// it a pixel off. A second marked move aims off by that miss, so the watch does not take the
    /// fix for the person's hand. SetCursorPos carries no mark and is the last way out.
    /// </summary>
    private void Land(int x, int y)
    {
        MoveTo(x, y);
        var at = _desk.Cursor();
        if (at == (x, y)) return;

        if (Math.Abs(at.X - x) <= NearMiss && Math.Abs(at.Y - y) <= NearMiss)
        {
            MoveTo(x + (x - at.X), y + (y - at.Y));
            if (_desk.Cursor() == (x, y)) return;
        }
        _desk.PutCursor(x, y);
    }

    private void MoveTo(int x, int y)
    {
        ScreenBox all = _desk.Box();
        _desk.Send(Mouse(Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK,
            Scaled(x - all.X, all.Width), Scaled(y - all.Y, all.Height)));
    }

    /// <summary>
    /// A pixel on the scale of 0 to 65535 that Windows wants for absolute moves. It aims at the
    /// middle of the pixel, so rounding on the way back cannot slip to the pixel next to it.
    /// </summary>
    private static int Scaled(int pixel, int size)
    {
        if (size <= 0) return 0;
        return (int)Math.Clamp(((long)pixel * 65536 + 32768) / size, 0, 65535);
    }

    /// <summary>Slow at both ends, quick in the middle, so the eye can follow the pointer.</summary>
    private static double Ease(double part) => part * part * (3 - 2 * part);

    private static uint Flag(MouseButton button, bool down) => button switch
    {
        MouseButton.Left => down ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_LEFTUP,
        MouseButton.Right => down ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_RIGHTUP,
        MouseButton.Middle => down ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_MIDDLEUP,
        _ => throw new ArgumentOutOfRangeException(nameof(button), button, "Not a mouse button."),
    };

    private static Native.INPUT Mouse(uint flags, int dx = 0, int dy = 0, int data = 0) => new()
    {
        type = Native.INPUT_MOUSE,
        u = new Native.INPUTUNION
        {
            mi = new Native.MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Mark },
        },
    };

    /// <summary>A key by its Windows number, with the scan code programs may read instead of the number.</summary>
    private Native.INPUT Key(int vk, bool up)
    {
        if (vk is < 1 or > 0xFE) throw new ArgumentOutOfRangeException(nameof(vk), vk, "Not a Windows key number.");
        uint flags = (Keys.IsExtended(vk) ? Native.KEYEVENTF_EXTENDEDKEY : 0) | (up ? Native.KEYEVENTF_KEYUP : 0);
        return new Native.INPUT
        {
            type = Native.INPUT_KEYBOARD,
            u = new Native.INPUTUNION
            {
                ki = new Native.KEYBDINPUT { wVk = (ushort)vk, wScan = (ushort)_desk.ScanCode(vk), dwFlags = flags, dwExtraInfo = Mark },
            },
        };
    }

    /// <summary>One unit of text as a key event that names the sign itself, so the keyboard language does not matter.</summary>
    private static Native.INPUT Sign(char unit, bool up) => new()
    {
        type = Native.INPUT_KEYBOARD,
        u = new Native.INPUTUNION
        {
            ki = new Native.KEYBDINPUT
            {
                wScan = unit,
                dwFlags = Native.KEYEVENTF_UNICODE | (up ? Native.KEYEVENTF_KEYUP : 0),
                dwExtraInfo = Mark,
            },
        },
    };
}
