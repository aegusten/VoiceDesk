using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VoiceDesk.Core.Win;

/// <summary>A left click the person made with their own hand: where and when it went down and up, in real pixels.</summary>
public sealed record OwnClick(int DownX, int DownY, int UpX, int UpY, long DownMs, long UpMs);

/// <summary>
/// Watches the keyboard and the mouse of the whole desktop through two low-level hooks. It tells
/// the person's input from ours by the mark, keeps the Talk key from Windows and reports the rest.
/// Listeners are called on a thread of the watch, one event at a time, in the order things happened.
/// Nothing is installed before <see cref="Start"/>.
/// </summary>
public sealed class InputWatch : IDisposable
{
    private enum Sort { TalkDown, TalkUp, EscapeTwice, Person }

    private readonly record struct Seen(Sort Sort, PersonInput Kind, int X, int Y, long Tick);

    /// <summary>One stretch from Start to Stop. A new one each time, so nothing of an old stretch lingers.</summary>
    private sealed class Run
    {
        public readonly TalkKey Talk = new();
    }

    // Windows calls these for as long as the hooks live. Held in fields so they are never collected.
    private readonly Native.KeyHookProc _onKey;
    private readonly Native.MouseHookProc _onMouse;

    private readonly ConcurrentQueue<Seen> _queue = new();

    // Never disposed: a listener that hangs can keep a delivery thread alive past Dispose, and that
    // thread must not wake up to a closed handle. Windows frees it with the process.
    private readonly AutoResetEvent _wake = new(false);

    private readonly object _life = new();
    private volatile Run _run = new();
    private volatile int _talkVk = 0x14;
    private Thread? _hooks, _teller;
    private uint _hooksThreadId;
    private bool _disposed;

    public InputWatch()
    {
        _onKey = OnKey;
        _onMouse = OnMouse;
    }

    /// <summary>
    /// The Windows number of the Talk key. Caps Lock unless set. Shift, Ctrl and Alt named without a
    /// side mean either side.
    /// </summary>
    public int TalkVk
    {
        get => _talkVk;
        set => _talkVk = value;
    }

    /// <summary>The Talk key went down. Recording starts here, so the first word is not lost.</summary>
    public event Action? TalkPressed;

    /// <summary>The Talk key was let go after a short press. It means: stop everything.</summary>
    public event Action? TalkTap;

    /// <summary>
    /// Escape was pressed twice within half a second. It means: stop everything. The program in front
    /// still gets both presses. The idea comes from Freefall (MIT).
    /// </summary>
    public event Action? EscapeTwice;

    private const int Escape = 0x1B, EscapeTwiceMs = 500;
    private bool _escapeDown;
    private long _escapeAt = long.MinValue / 2;

    /// <summary>True on the second press. A held key repeats its down, and those are no presses.</summary>
    private bool SecondEscape(bool down, long tickMs)
    {
        if (!down)
        {
            _escapeDown = false;
            return false;
        }
        if (_escapeDown) return false;
        _escapeDown = true;
        bool second = tickMs - _escapeAt <= EscapeTwiceMs;
        _escapeAt = second ? long.MinValue / 2 : tickMs;
        return second;
    }

    /// <summary>The Talk key was let go after a hold of this many ms. The person spoke.</summary>
    public event Action<long>? TalkDone;

    /// <summary>
    /// The person pressed a key or a mouse button, turned the wheel or moved the mouse: the kind, the
    /// spot (mouse only, else 0,0) and the time by <see cref="NowMs"/>. Letting go is not reported.
    /// </summary>
    public event Action<PersonInput, int, int, long>? Person;

    /// <summary>
    /// Input of the person that is meant for a question of ours and is no take-over. Asked on the hook
    /// thread, so it must answer at once. What it says yes to is not reported by <see cref="Person"/>.
    /// </summary>
    public Func<PersonInput, int, int, bool>? Excused
    {
        get => _excused;
        set => _excused = value;
    }

    private volatile Func<PersonInput, int, int, bool>? _excused;

    /// <summary>When the person last touched the mouse or the keyboard, also when it was excused.</summary>
    public long LastTouchMs => Volatile.Read(ref _lastTouch);

    private long _lastTouch;

    // The left button of the person: the press of the moment, and the last whole click.
    private (int X, int Y, long At)? _pressed;
    private OwnClick? _clicked;

    /// <summary>
    /// The last left click the person made with their own hand, once. Null when there was none, when it
    /// was taken already, or when a click that some program made came after it.
    /// </summary>
    public OwnClick? TakeClick() => Interlocked.Exchange(ref _clicked, null);

    private void LeftButton(int message, int x, int y, bool own, long tickMs)
    {
        if (message == Native.WM_LBUTTONDOWN)
        {
            Volatile.Write(ref _clicked, null);
            _pressed = own ? (x, y, tickMs) : null;
        }
        else if (message == Native.WM_LBUTTONUP)
        {
            Volatile.Write(ref _clicked, own && _pressed is { } down ? new OwnClick(down.X, down.Y, x, y, down.At, tickMs) : null);
            _pressed = null;
        }
    }

    /// <summary>The clock that stamps every event. Whoever compares with those times must read the same one.</summary>
    public static long NowMs() => Environment.TickCount64;

    /// <summary>Installs the hooks on a thread of their own. Throws when Windows refuses them.</summary>
    public void Start()
    {
        lock (_life)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_hooks != null) return;

            while (_queue.TryDequeue(out _))
            {
            }
            var run = new Run();
            _run = run;

            using var ready = new ManualResetEventSlim();
            Exception? problem = null;
            var hooks = new Thread(() => RunHooks(ready, e => problem = e))
            {
                IsBackground = true,
                Name = "VoiceDesk input hooks",
                // Windows waits for this thread on every key and mouse event of the whole desktop.
                Priority = ThreadPriority.Highest,
            };
            hooks.Start();
            ready.Wait();
            if (problem != null)
            {
                hooks.Join();
                throw problem;
            }

            _hooks = hooks;
            _teller = new Thread(() => Deliver(run)) { IsBackground = true, Name = "VoiceDesk input events" };
            _teller.Start();
        }
    }

    /// <summary>Removes the hooks and ends the threads. What still waited in the queue is dropped.</summary>
    public void Stop()
    {
        lock (_life)
        {
            if (_hooks == null) return;

            // The hook thread runs none of the listeners, so it ends as soon as it reads the message.
            Native.PostThreadMessageW(_hooksThreadId, Native.WM_QUIT, UIntPtr.Zero, IntPtr.Zero);
            _hooks.Join(HooksEndMs);
            _hooks = null;

            _run = new Run();
            _wake.Set();

            // A listener may be the one that calls Stop, or may be waiting for the thread that does.
            // So the wait has an end: no deadlock on the way out.
            if (_teller != null && _teller != Thread.CurrentThread) _teller.Join(ListenerEndMs);
            _teller = null;

            while (_queue.TryDequeue(out _))
            {
            }
        }
    }

    public void Dispose()
    {
        Stop();
        lock (_life) _disposed = true;
    }

    private const int HooksEndMs = 2000, ListenerEndMs = 500;

    // ---- The hook thread ----

    private void RunHooks(ManualResetEventSlim ready, Action<Exception> failed)
    {
        IntPtr keys = IntPtr.Zero, mouse = IntPtr.Zero;
        try
        {
            // Asking for a message gives this thread its message queue, which Stop posts to.
            Native.PeekMessageW(out _, IntPtr.Zero, 0, 0, 0);
            _hooksThreadId = Native.GetCurrentThreadId();

            IntPtr module = Native.GetModuleHandleW(null);
            keys = Native.SetWindowsHookExW(Native.WH_KEYBOARD_LL, _onKey, module, 0);
            if (keys == IntPtr.Zero)
                throw new InvalidOperationException($"The keyboard could not be watched (error {Marshal.GetLastWin32Error()}).");
            mouse = Native.SetWindowsHookExW(Native.WH_MOUSE_LL, _onMouse, module, 0);
            if (mouse == IntPtr.Zero)
                throw new InvalidOperationException($"The mouse could not be watched (error {Marshal.GetLastWin32Error()}).");
        }
        catch (Exception problem)
        {
            if (keys != IntPtr.Zero) Native.UnhookWindowsHookEx(keys);
            failed(problem);
            ready.Set();
            return;
        }

        ready.Set();
        try
        {
            // Windows calls the hooks from inside GetMessage. It gives 0 when Stop posts WM_QUIT.
            while (Native.GetMessageW(out _, IntPtr.Zero, 0, 0) > 0)
            {
            }
        }
        finally
        {
            Native.UnhookWindowsHookEx(mouse);
            Native.UnhookWindowsHookEx(keys);
        }
    }

    // The two hook procedures do no work: they read a few fields, put one small item in the queue
    // and return. Windows drops a hook that answers too slowly, without telling anyone.

    private IntPtr OnKey(int code, IntPtr wParam, ref Native.KBDLLHOOKSTRUCT key)
    {
        if (code == Native.HC_ACTION)
        {
            int message = (int)wParam;
            bool down = message is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN;
            if (SawKey((int)key.vkCode, down, key.dwExtraInfo, NowMs())) return 1;
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, ref key);
    }

    /// <summary>LLMHF_INJECTED and LLMHF_LOWER_IL_INJECTED: a program made this event, no hand did.</summary>
    private const uint Injected = 0x1 | 0x2;

    private IntPtr OnMouse(int code, IntPtr wParam, ref Native.MSLLHOOKSTRUCT mouse)
    {
        if (code == Native.HC_ACTION) SawMouse((int)wParam, mouse.pt.x, mouse.pt.y, mouse.dwExtraInfo, NowMs(), (mouse.flags & Injected) != 0);
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, ref mouse);
    }

    /// <summary>
    /// One key event, as the keyboard hook hands it over. True when the key must be kept from
    /// Windows. The tests call this in place of the hook.
    /// </summary>
    internal bool SawKey(int vk, bool down, UIntPtr mark, long tickMs)
    {
        // Compared with the fixed mark. WinHands.Mark is what gets sent, and a test may set it to zero.
        if (mark == WinHands.OwnMark) return false;

        if (IsTalk(vk, _talkVk))
        {
            // Kept from Windows on down, on repeat and on up, so Caps Lock no longer switches capitals.
            Add(new Seen(down ? Sort.TalkDown : Sort.TalkUp, default, 0, 0, tickMs));
            return true;
        }

        if (vk == Escape && SecondEscape(down, tickMs)) Add(new Seen(Sort.EscapeTwice, default, 0, 0, tickMs));

        Volatile.Write(ref _lastTouch, tickMs);

        // Only the press is a touch. Letting go of the key that started a task must not read as a take-over.
        if (down) Add(new Seen(Sort.Person, PersonInput.Key, 0, 0, tickMs));
        return false;
    }

    /// <summary>One mouse event, as the mouse hook hands it over. The tests call this in place of the hook.</summary>
    /// <param name="injected">Windows says that a program made the event. It may still be a take-over, by remote control, but never a yes.</param>
    internal void SawMouse(int message, int x, int y, UIntPtr mark, long tickMs, bool injected = false)
    {
        LeftButton(message, x, y, mark != WinHands.OwnMark && !injected, tickMs);
        if (mark == WinHands.OwnMark) return;
        Volatile.Write(ref _lastTouch, tickMs);

        PersonInput? kind = message switch
        {
            Native.WM_MOUSEMOVE => PersonInput.Move,
            Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN or Native.WM_XBUTTONDOWN => PersonInput.Button,
            Native.WM_MOUSEWHEEL or Native.WM_MOUSEHWHEEL => PersonInput.Wheel,
            _ => null, // a button going up ends a press, it is no new touch
        };
        if (kind is PersonInput seen && (injected || _excused?.Invoke(seen, x, y) != true)) Add(new Seen(Sort.Person, seen, x, y, tickMs));
    }

    /// <summary>Windows names the side of Shift, Ctrl and Alt to a hook. A Talk key set without a side means both.</summary>
    private static bool IsTalk(int seen, int talk) => seen == talk || talk switch
    {
        Keys.Shift => seen is 0xA0 or 0xA1,
        Keys.Ctrl => seen is 0xA2 or 0xA3,
        Keys.Alt => seen is 0xA4 or 0xA5,
        _ => false,
    };

    private void Add(Seen seen)
    {
        _queue.Enqueue(seen);
        _wake.Set();
    }

    // ---- The delivery thread ----

    private void Deliver(Run run)
    {
        while (_run == run)
        {
            _wake.WaitOne();
            if (_run != run)
            {
                _wake.Set(); // the signal may be meant for a newer run: pass it on
                return;
            }
            Drain(run);
        }
    }

    /// <summary>Raises the events for all that is queued, oldest first. The tests call this in place of the delivery thread.</summary>
    internal void Drain() => Drain(_run);

    private void Drain(Run run)
    {
        while (_run == run && _queue.TryDequeue(out Seen seen)) Raise(run, seen);
    }

    private void Raise(Run run, Seen seen)
    {
        switch (seen.Sort)
        {
            case Sort.TalkDown:
                if (run.Talk.Down(seen.Tick)) Call(TalkPressed, listener => listener());
                break;

            case Sort.TalkUp:
                switch (run.Talk.Up(seen.Tick, out long heldMs))
                {
                    case TalkEnd.Tap:
                        Call(TalkTap, listener => listener());
                        break;
                    case TalkEnd.Talked:
                        Call(TalkDone, listener => listener(heldMs));
                        break;
                }
                break;

            case Sort.EscapeTwice:
                Call(EscapeTwice, listener => listener());
                break;

            default:
                Call(Person, listener => listener(seen.Kind, seen.X, seen.Y, seen.Tick));
                break;
        }
    }

    /// <summary>
    /// Calls every listener on its own. One that throws must not cost the others their event, and
    /// must not end the thread: the tap that stops everything comes through here.
    /// </summary>
    private static void Call<T>(T? listeners, Action<T> call) where T : Delegate
    {
        if (listeners == null) return;
        foreach (Delegate listener in listeners.GetInvocationList())
        {
            try
            {
                call((T)listener);
            }
            catch (Exception problem)
            {
                Trace.TraceError($"A listener of the input watch failed: {problem}");
            }
        }
    }
}
