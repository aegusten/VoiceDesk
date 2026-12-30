using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VoiceDesk.Core.Win;

namespace VoiceDesk.Tests;

// Plain run. The Windows classes are tested here through stand-ins: nothing is sent to the real
// desktop, no hook is installed, no window is shown and the real screen is not read.

/// <summary>
/// The sizes and places Windows checks. A struct of the wrong size makes SendInput fail without a
/// word, and a mark in the wrong place makes our own input look like the person's.
/// </summary>
public class NativeLayoutTests
{
    private static readonly bool Wide = IntPtr.Size == 8;

    private static int Place<T>(string field) => (int)Marshal.OffsetOf<T>(field);

    [Fact]
    public void An_input_event_has_the_size_Windows_checks()
    {
        Assert.Equal(Wide ? 40 : 28, Marshal.SizeOf<Native.INPUT>());
        Assert.Equal(Wide ? 40 : 28, Unsafe.SizeOf<Native.INPUT>());
        Assert.Equal(Wide ? 8 : 4, Place<Native.INPUT>(nameof(Native.INPUT.u)));
        Assert.Equal(Wide ? 32 : 24, Marshal.SizeOf<Native.MOUSEINPUT>());
        Assert.Equal(Wide ? 24 : 16, Marshal.SizeOf<Native.KEYBDINPUT>());
    }

    [Fact]
    public void The_mark_sits_where_Windows_reads_and_writes_it()
    {
        Assert.Equal(Wide ? 24 : 20, Place<Native.MOUSEINPUT>(nameof(Native.MOUSEINPUT.dwExtraInfo)));
        Assert.Equal(Wide ? 16 : 12, Place<Native.KEYBDINPUT>(nameof(Native.KEYBDINPUT.dwExtraInfo)));
        Assert.Equal(16, Place<Native.KBDLLHOOKSTRUCT>(nameof(Native.KBDLLHOOKSTRUCT.dwExtraInfo)));
        Assert.Equal(Wide ? 24 : 20, Place<Native.MSLLHOOKSTRUCT>(nameof(Native.MSLLHOOKSTRUCT.dwExtraInfo)));
    }

    [Fact]
    public void The_structs_of_the_watch_have_the_size_Windows_hands_over()
    {
        Assert.Equal(Wide ? 24 : 20, Marshal.SizeOf<Native.KBDLLHOOKSTRUCT>());
        Assert.Equal(Wide ? 32 : 24, Marshal.SizeOf<Native.MSLLHOOKSTRUCT>());
        Assert.Equal(Wide ? 48 : 28, Marshal.SizeOf<Native.MSG>());
        Assert.Equal(8, Marshal.SizeOf<Native.POINT>());
    }

    [Fact]
    public void The_picture_header_has_the_size_Windows_checks()
    {
        Assert.Equal(40, Marshal.SizeOf<Native.BITMAPINFOHEADER>());
        Assert.Equal(44, Marshal.SizeOf<Native.BITMAPINFO>());
        Assert.Equal(14, Place<Native.BITMAPINFOHEADER>(nameof(Native.BITMAPINFOHEADER.biBitCount)));
    }
}

/// <summary>Stands in for the real desktop: keeps what the hands send and moves a pretend pointer.</summary>
internal sealed class FakeDesktop : IDesktop
{
    public List<Native.INPUT> Sent { get; } = new();
    public List<int> Sleeps { get; } = new();

    /// <summary>Where the pretend pointer went, one spot per absolute move.</summary>
    public List<(int X, int Y)> Trail { get; } = new();

    public (int X, int Y) At = (0, 0);
    public ScreenBox All = new(0, 0, 2560, 1440);
    public long Clock = 50_000;

    /// <summary>How often the pointer had to be put in place without a marked event.</summary>
    public int Puts;

    /// <summary>How many of the next sends Windows refuses.</summary>
    public int Refuse;

    /// <summary>Runs inside every sleep, so a test can make something happen in the middle of an action.</summary>
    public Action? InSleep;

    /// <summary>Changes where an absolute move lands, to play a Windows that rounds another way.</summary>
    public Func<(int X, int Y), (int X, int Y)>? Lands;

    public void Send(params Native.INPUT[] events)
    {
        if (Refuse > 0)
        {
            Refuse--;
            throw new InvalidOperationException("Windows did not take the input.");
        }

        foreach (Native.INPUT e in events)
        {
            Sent.Add(e);
            if (e.type != Native.INPUT_MOUSE || (e.u.mi.dwFlags & Native.MOUSEEVENTF_ABSOLUTE) == 0) continue;

            // The way Windows turns the 0 to 65535 scale back into pixels.
            var spot = (All.X + (int)(((long)e.u.mi.dx * All.Width) >> 16), All.Y + (int)(((long)e.u.mi.dy * All.Height) >> 16));
            At = Lands?.Invoke(spot) ?? spot;
            Trail.Add(At);
        }
    }

    public (int X, int Y) Cursor() => At;

    public void PutCursor(int x, int y)
    {
        Puts++;
        At = (x, y);
    }

    public ScreenBox Box() => All;

    /// <summary>Any fixed rule will do: the tests only check that the hands pass the code on.</summary>
    public int ScanCode(int vk) => vk + 0x100;

    public long NowMs() => Clock;

    public void Sleep(int ms)
    {
        Sleeps.Add(ms);
        Clock += ms;
        InSleep?.Invoke();
    }

    /// <summary>What was sent, one short line per event.</summary>
    public string[] Said() => Sent.Select(Line).ToArray();

    /// <summary>The text that the character events spell.</summary>
    public string Typed() => new(Sent
        .Where(e => e.type == Native.INPUT_KEYBOARD && e.u.ki.dwFlags == Native.KEYEVENTF_UNICODE)
        .Select(e => (char)e.u.ki.wScan).ToArray());

    public static UIntPtr MarkOf(Native.INPUT e) => e.type == Native.INPUT_MOUSE ? e.u.mi.dwExtraInfo : e.u.ki.dwExtraInfo;

    public static uint TimeOf(Native.INPUT e) => e.type == Native.INPUT_MOUSE ? e.u.mi.time : e.u.ki.time;

    private static string Line(Native.INPUT e)
    {
        if (e.type == Native.INPUT_MOUSE)
        {
            Native.MOUSEINPUT m = e.u.mi;
            return m.dwFlags switch
            {
                Native.MOUSEEVENTF_LEFTDOWN => "left down",
                Native.MOUSEEVENTF_LEFTUP => "left up",
                Native.MOUSEEVENTF_RIGHTDOWN => "right down",
                Native.MOUSEEVENTF_RIGHTUP => "right up",
                Native.MOUSEEVENTF_MIDDLEDOWN => "middle down",
                Native.MOUSEEVENTF_MIDDLEUP => "middle up",
                Native.MOUSEEVENTF_WHEEL => $"wheel {m.mouseData}",
                Native.MOUSEEVENTF_HWHEEL => $"hwheel {m.mouseData}",
                Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK => "move",
                _ => $"mouse {m.dwFlags:X}",
            };
        }

        Native.KEYBDINPUT k = e.u.ki;
        string way = (k.dwFlags & Native.KEYEVENTF_KEYUP) != 0 ? "up" : "down";
        if ((k.dwFlags & Native.KEYEVENTF_UNICODE) != 0)
        {
            char c = (char)k.wScan;
            return char.IsSurrogate(c) ? $"char U+{k.wScan:X4} {way}" : $"char {c} {way}";
        }
        string extended = (k.dwFlags & Native.KEYEVENTF_EXTENDEDKEY) != 0 ? " extended" : "";
        return $"key {k.wVk:X2}{extended} {way}";
    }
}

// The classes that set WinHands.Mark share one collection, so they never run side by side.
[Collection("Own mark")]
public class WinHandsTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly FakeDesktop _desk = new();
    private readonly WinHands _hands;

    public WinHandsTests() => _hands = new WinHands(_desk);

    // ---- The mark ----

    [Fact]
    public void The_mark_is_the_agreed_number()
    {
        Assert.Equal((UIntPtr)0x564F4943, WinHands.OwnMark);
        Assert.Equal(WinHands.OwnMark, WinHands.Mark);
    }

    [Fact]
    public void Every_event_of_every_action_carries_the_own_mark()
    {
        _desk.At = (10, 10);
        _hands.Move(500, 300, 50, None);
        _hands.Click(MouseButton.Left, 2);
        _hands.Down(MouseButton.Right);
        _hands.Up(MouseButton.Right);
        _hands.Wheel(2, false);
        _hands.Wheel(-1, true);
        _hands.Type("a\n\tя", None);
        _hands.KeyDown(Keys.Shift);
        _hands.KeyDown(0x25);
        _hands.KeyUp(0x25);
        _hands.Down(MouseButton.Middle);
        _hands.LetGo();

        Assert.True(_desk.Sent.Count > 25, $"only {_desk.Sent.Count} events");
        Assert.All(_desk.Sent, e => Assert.Equal(WinHands.OwnMark, FakeDesktop.MarkOf(e)));
    }

    [Fact]
    public void With_the_mark_set_to_zero_the_same_input_looks_like_the_persons()
    {
        try
        {
            WinHands.Mark = UIntPtr.Zero;
            _hands.Click(MouseButton.Left, 1);
            _hands.KeyDown(0x41);
            _hands.Type("a", None);
            Assert.All(_desk.Sent, e => Assert.Equal(UIntPtr.Zero, FakeDesktop.MarkOf(e)));
        }
        finally
        {
            WinHands.Mark = WinHands.OwnMark;
        }
    }

    [Fact]
    public void Windows_stamps_the_time_itself()
    {
        _hands.Move(40, 40, 0, None);
        _hands.Click(MouseButton.Left, 1);
        _hands.Type("a", None);
        _hands.KeyDown(0x41);
        Assert.All(_desk.Sent, e => Assert.Equal(0u, FakeDesktop.TimeOf(e)));
    }

    // ---- Moving ----

    [Fact]
    public void Where_reads_the_pointer()
    {
        _desk.At = (7, 9);
        Assert.Equal((7, 9), _hands.Where());
    }

    [Fact]
    public void A_jump_is_one_absolute_move_over_all_screens_with_no_wait()
    {
        _hands.Move(1280, 720, 0, None);

        Assert.Equal(new[] { "move" }, _desk.Said());
        Assert.Equal((1280, 720), _desk.At);
        Assert.Empty(_desk.Sleeps);
        Assert.Equal(0, _desk.Puts);
    }

    [Fact]
    public void Every_pixel_along_a_row_and_a_column_is_hit_exactly_with_one_event()
    {
        for (int x = 0; x < 2560; x++)
        {
            _hands.Move(x, 700, 0, None);
            Assert.Equal((x, 700), _desk.At);
        }
        for (int y = 0; y < 1440; y++)
        {
            _hands.Move(1300, y, 0, None);
            Assert.Equal((1300, y), _desk.At);
        }
        Assert.Equal(2560 + 1440, _desk.Sent.Count);
        Assert.Equal(0, _desk.Puts);
    }

    [Theory]
    [InlineData(-1920, -200)]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(-960, 500)]
    [InlineData(2559, 1439)]
    public void Screens_to_the_left_and_above_the_main_one_are_reached_too(int x, int y)
    {
        _desk.All = new ScreenBox(-1920, -200, 4480, 1640);
        _hands.Move(x, y, 0, None);
        Assert.Equal((x, y), _desk.At);
        Assert.Equal(0, _desk.Puts);
    }

    [Fact]
    public void A_glide_passes_spots_on_the_way_and_lands_on_the_exact_pixel()
    {
        _desk.At = (100, 100);
        _hands.Move(1100, 600, 90, None);

        Assert.True(_desk.Trail.Count >= 6, $"only {_desk.Trail.Count} steps");
        Assert.Equal((1100, 600), _desk.Trail[^1]);
        var before = (X: 100, Y: 100);
        foreach (var spot in _desk.Trail)
        {
            Assert.InRange(spot.X, before.X, 1100);
            Assert.InRange(spot.Y, before.Y, 600);
            before = spot;
        }
        Assert.Equal(90, _desk.Sleeps.Sum());
        Assert.All(_desk.Sleeps, ms => Assert.InRange(ms, 1, 10));
        Assert.Equal(0, _desk.Puts);
    }

    [Fact]
    public void A_glide_starts_and_ends_slowly()
    {
        _desk.At = (0, 500);
        _hands.Move(1000, 500, 100, None);

        var xs = new[] { 0 }.Concat(_desk.Trail.Select(spot => spot.X)).ToArray();
        int first = xs[1] - xs[0], middle = xs[xs.Length / 2] - xs[xs.Length / 2 - 1], last = xs[^1] - xs[^2];
        Assert.True(first * 3 < middle, $"first step {first}, middle step {middle}");
        Assert.True(last * 3 < middle, $"last step {last}, middle step {middle}");
    }

    [Fact]
    public void A_glide_that_ends_between_two_steps_still_takes_its_time_and_no_more()
    {
        _desk.At = (0, 0);
        _hands.Move(400, 0, 25, None);
        Assert.Equal(new[] { 10, 10, 5 }, _desk.Sleeps);
        Assert.Equal((400, 0), _desk.At);
    }

    [Fact]
    public void A_glide_to_the_spot_the_pointer_is_on_does_not_wait()
    {
        _desk.At = (300, 300);
        _hands.Move(300, 300, 90, None);
        Assert.Empty(_desk.Sleeps);
        Assert.Equal((300, 300), _desk.At);
    }

    [Fact]
    public void A_stop_in_the_middle_of_a_glide_ends_it_there()
    {
        using var stop = new CancellationTokenSource();
        _desk.InSleep = () =>
        {
            if (_desk.Sleeps.Count == 3) stop.Cancel();
        };

        Assert.Throws<OperationCanceledException>(() => _hands.Move(2000, 1000, 200, stop.Token));

        Assert.Equal(2, _desk.Sent.Count);
        Assert.NotEqual((2000, 1000), _desk.At);
    }

    [Fact]
    public void A_move_that_is_stopped_before_it_starts_sends_nothing()
    {
        Assert.Throws<OperationCanceledException>(() => _hands.Move(5, 5, 0, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => _hands.Move(5, 5, 90, new CancellationToken(true)));
        Assert.Empty(_desk.Sent);
    }

    [Fact]
    public void A_pixel_missed_by_one_is_fixed_with_a_marked_move_so_the_watch_stays_blind_to_it()
    {
        _desk.Lands = spot => (spot.X - 1, spot.Y + 1);
        _hands.Move(800, 400, 0, None);

        Assert.Equal((800, 400), _desk.At);
        Assert.Equal(new[] { "move", "move" }, _desk.Said());
        Assert.Equal(0, _desk.Puts);
    }

    [Fact]
    public void When_marked_moves_cannot_reach_the_pixel_the_pointer_is_put_there()
    {
        _desk.Lands = spot => (spot.X & ~1, spot.Y); // a Windows that only reaches even pixels
        _hands.Move(801, 400, 0, None);

        Assert.Equal((801, 400), _desk.At);
        Assert.Equal(1, _desk.Puts);
    }

    [Fact]
    public void A_far_miss_is_not_chased_with_guesses()
    {
        _desk.Lands = _ => (10, 10); // the pointer did not follow at all
        _hands.Move(800, 400, 0, None);

        Assert.Equal(new[] { "move" }, _desk.Said());
        Assert.Equal(1, _desk.Puts);
        Assert.Equal((800, 400), _desk.At);
    }

    // ---- Buttons and the wheel ----

    [Theory]
    [InlineData(MouseButton.Left, "left down", "left up")]
    [InlineData(MouseButton.Right, "right down", "right up")]
    [InlineData(MouseButton.Middle, "middle down", "middle up")]
    public void A_click_is_a_down_a_short_press_and_an_up(MouseButton button, string down, string up)
    {
        _hands.Click(button, 1);
        Assert.Equal(new[] { down, up }, _desk.Said());
        Assert.Equal(new[] { 30 }, _desk.Sleeps);
    }

    [Fact]
    public void A_double_and_a_triple_click_pause_between_their_clicks()
    {
        _hands.Click(MouseButton.Left, 2);
        Assert.Equal(new[] { "left down", "left up", "left down", "left up" }, _desk.Said());
        Assert.Equal(new[] { 30, 60, 30 }, _desk.Sleeps);

        _desk.Sent.Clear();
        _desk.Sleeps.Clear();
        _hands.Click(MouseButton.Left, 3);
        Assert.Equal(6, _desk.Sent.Count);
        Assert.Equal(new[] { 30, 60, 30, 60, 30 }, _desk.Sleeps);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_click_of_zero_times_or_fewer_does_nothing(int times)
    {
        _hands.Click(MouseButton.Left, times);
        Assert.Empty(_desk.Sent);
    }

    [Fact]
    public void A_button_can_be_held_and_let_go_on_its_own()
    {
        _hands.Down(MouseButton.Left);
        _hands.Up(MouseButton.Left);
        Assert.Equal(new[] { "left down", "left up" }, _desk.Said());
        Assert.Empty(_desk.Sleeps);
    }

    [Fact]
    public void The_wheel_turns_one_notch_at_a_time_and_plus_is_up()
    {
        _hands.Wheel(3, false);
        Assert.Equal(new[] { "wheel 120", "wheel 120", "wheel 120" }, _desk.Said());
        Assert.Equal(2, _desk.Sleeps.Count);
        Assert.All(_desk.Sleeps, ms => Assert.InRange(ms, 1, 20));

        _desk.Sent.Clear();
        _hands.Wheel(-2, false);
        Assert.Equal(new[] { "wheel -120", "wheel -120" }, _desk.Said());
    }

    [Fact]
    public void Sideways_turns_the_other_wheel_and_plus_is_right()
    {
        _hands.Wheel(2, true);
        _hands.Wheel(-1, true);
        Assert.Equal(new[] { "hwheel 120", "hwheel 120", "hwheel -120" }, _desk.Said());
    }

    [Fact]
    public void A_wheel_turn_of_nothing_sends_nothing()
    {
        _hands.Wheel(0, false);
        _hands.Wheel(0, true);
        Assert.Empty(_desk.Sent);
    }

    // ---- Typing ----

    [Fact]
    public void Text_goes_out_character_by_character_whatever_the_keyboard_language()
    {
        _hands.Type("Hello, мир", None);

        Assert.Equal("Hello, мир", _desk.Typed());
        Assert.Equal(20, _desk.Sent.Count);
        for (int i = 0; i < _desk.Sent.Count; i += 2)
        {
            Native.KEYBDINPUT down = _desk.Sent[i].u.ki, up = _desk.Sent[i + 1].u.ki;
            Assert.Equal((0, Native.KEYEVENTF_UNICODE), (down.wVk, down.dwFlags));
            Assert.Equal((0, Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP), (up.wVk, up.dwFlags));
            Assert.Equal(down.wScan, up.wScan);
        }
    }

    [Fact]
    public void A_newline_presses_Enter_a_tab_presses_Tab_and_a_carriage_return_is_skipped()
    {
        _hands.Type("a\r\n\tb", None);
        Assert.Equal(new[]
        {
            "char a down", "char a up",
            "key 0D down", "key 0D up",
            "key 09 down", "key 09 up",
            "char b down", "char b up",
        }, _desk.Said());

        // Enter and Tab are real keys, so they carry a scan code like any pressed key.
        Assert.Equal(0x0D + 0x100, _desk.Sent[2].u.ki.wScan);
        Assert.Equal(0x09 + 0x100, _desk.Sent[4].u.ki.wScan);
    }

    [Fact]
    public void A_sign_made_of_two_halves_goes_out_as_both_in_order_with_one_pause()
    {
        _hands.Type("\U0001F600", None);
        Assert.Equal(new[] { "char U+D83D down", "char U+D83D up", "char U+DE00 down", "char U+DE00 up" }, _desk.Said());
        Assert.Equal(new[] { 5 }, _desk.Sleeps);
    }

    [Fact]
    public void Typing_pauses_about_5_ms_after_each_character()
    {
        _hands.Type("abc", None);
        Assert.Equal(new[] { 5, 5, 5 }, _desk.Sleeps);
    }

    [Fact]
    public void A_stop_in_the_middle_of_typing_ends_it_between_two_characters()
    {
        using var stop = new CancellationTokenSource();
        _desk.InSleep = () =>
        {
            if (_desk.Sleeps.Count == 2) stop.Cancel();
        };

        Assert.Throws<OperationCanceledException>(() => _hands.Type("abcdef", stop.Token));

        Assert.Equal("ab", _desk.Typed());
        Assert.Equal(4, _desk.Sent.Count);
    }

    [Fact]
    public void Typing_that_is_stopped_before_it_starts_sends_nothing()
    {
        Assert.Throws<OperationCanceledException>(() => _hands.Type("abc", new CancellationToken(true)));
        Assert.Empty(_desk.Sent);
    }

    [Fact]
    public void An_empty_text_types_nothing_and_a_missing_one_is_refused()
    {
        _hands.Type("", None);
        Assert.Empty(_desk.Sent);
        Assert.Throws<ArgumentNullException>(() => _hands.Type(null!, None));
    }

    [Fact]
    public void A_long_text_goes_out_whole()
    {
        string text = string.Concat(Enumerable.Repeat("The quick brown fox. Съешь ещё этих булок. ", 250));
        _hands.Type(text, None);
        Assert.Equal(text, _desk.Typed());
    }

    // ---- Keys ----

    [Fact]
    public void A_key_goes_out_by_its_number_with_its_scan_code()
    {
        _hands.KeyDown(0x41);
        _hands.KeyUp(0x41);

        Native.KEYBDINPUT down = _desk.Sent[0].u.ki, up = _desk.Sent[1].u.ki;
        Assert.Equal((0x41, 0x141, 0u), (down.wVk, down.wScan, down.dwFlags));
        Assert.Equal((0x41, 0x141, Native.KEYEVENTF_KEYUP), (up.wVk, up.wScan, up.dwFlags));
    }

    [Theory]
    [InlineData(0x25, true)] // Left
    [InlineData(0x2E, true)] // Delete
    [InlineData(0x5B, true)] // Win
    [InlineData(0x41, false)] // A
    [InlineData(0x0D, false)] // Enter
    [InlineData(0x10, false)] // Shift
    public void Keys_that_Windows_wants_flagged_as_extended_get_the_flag_on_down_and_up(int vk, bool extended)
    {
        _hands.KeyDown(vk);
        _hands.KeyUp(vk);
        string mark = extended ? " extended" : "";
        Assert.Equal(new[] { $"key {vk:X2}{mark} down", $"key {vk:X2}{mark} up" }, _desk.Said());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(int.MaxValue)]
    public void A_number_that_is_no_key_is_refused(int vk)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _hands.KeyDown(vk));
        Assert.Throws<ArgumentOutOfRangeException>(() => _hands.KeyUp(vk));
        Assert.Empty(_desk.Sent);
    }

    // ---- Letting go ----

    [Fact]
    public void LetGo_releases_what_these_hands_hold_last_pressed_first()
    {
        _hands.KeyDown(Keys.Ctrl);
        _hands.KeyDown(Keys.Shift);
        _hands.Down(MouseButton.Left);
        _desk.Sent.Clear();

        _hands.LetGo();

        Assert.Equal(new[] { "left up", "key 10 up", "key 11 up" }, _desk.Said());
    }

    [Fact]
    public void LetGo_a_second_time_sends_nothing()
    {
        _hands.KeyDown(Keys.Shift);
        _hands.LetGo();
        _desk.Sent.Clear();

        _hands.LetGo();

        Assert.Empty(_desk.Sent);
    }

    [Fact]
    public void What_was_already_released_is_not_released_again()
    {
        _hands.KeyDown(Keys.Shift);
        _hands.KeyUp(Keys.Shift);
        _hands.Down(MouseButton.Right);
        _hands.Up(MouseButton.Right);
        _desk.Sent.Clear();

        _hands.LetGo();

        Assert.Empty(_desk.Sent);
    }

    [Fact]
    public void Keys_and_buttons_these_hands_never_pressed_are_left_alone()
    {
        // The person may be holding Shift or a mouse button of their own.
        _hands.LetGo();
        Assert.Empty(_desk.Sent);
    }

    [Fact]
    public void A_key_pressed_twice_is_released_once()
    {
        _hands.KeyDown(Keys.Shift);
        _hands.KeyDown(Keys.Shift);
        _desk.Sent.Clear();

        _hands.LetGo();

        Assert.Equal(new[] { "key 10 up" }, _desk.Said());
    }

    [Fact]
    public void Clicks_and_typed_text_leave_nothing_held()
    {
        _hands.Click(MouseButton.Left, 2);
        _hands.Type("a\n\t", None);
        _desk.Sent.Clear();

        _hands.LetGo();

        Assert.Empty(_desk.Sent);
    }

    [Fact]
    public void LetGo_in_the_middle_of_a_double_click_ends_the_click()
    {
        _desk.InSleep = () =>
        {
            if (_desk.Sleeps.Count == 1) _hands.LetGo(); // the button is down right now
        };

        _hands.Click(MouseButton.Left, 2);

        Assert.Equal(new[] { "left down", "left up" }, _desk.Said());
    }

    [Fact]
    public void LetGo_in_the_middle_of_a_long_wheel_run_ends_it()
    {
        _desk.InSleep = () =>
        {
            if (_desk.Sleeps.Count == 3) _hands.LetGo();
        };

        _hands.Wheel(50, false);

        Assert.Equal(3, _desk.Sent.Count);
    }

    // ---- When Windows says no ----

    [Fact]
    public void When_Windows_takes_no_input_the_action_fails_and_nothing_counts_as_held()
    {
        _desk.Refuse = 2;
        Assert.Throws<InvalidOperationException>(() => _hands.KeyDown(Keys.Shift));
        Assert.Throws<InvalidOperationException>(() => _hands.Down(MouseButton.Left));

        _hands.LetGo();

        Assert.Empty(_desk.Sent);
    }

    [Fact]
    public void LetGo_goes_on_when_one_release_is_refused_and_tries_that_one_again_next_time()
    {
        _hands.KeyDown(Keys.Ctrl);
        _hands.Down(MouseButton.Left);
        _desk.Sent.Clear();
        _desk.Refuse = 1;

        _hands.LetGo();
        Assert.Equal(new[] { "key 11 up" }, _desk.Said());

        _desk.Sent.Clear();
        _hands.LetGo();
        Assert.Equal(new[] { "left up" }, _desk.Said());
    }
}

/// <summary>Windows calls only the tests need.</summary>
internal static class TestNative
{
    public const uint GR_GDIOBJECTS = 0;

    /// <summary>Sets one pixel. The color is 0x00BBGGRR and y counts from the top.</summary>
    [DllImport("gdi32.dll")]
    public static extern uint SetPixel(IntPtr hdc, int x, int y, uint color);

    [DllImport("user32.dll")]
    public static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();
}

/// <summary>
/// The copying of pixels, tried on a small picture that lives in memory only. The real screen is
/// never read here.
/// </summary>
public class WinScreenTests
{
    /// <summary>A picture in memory that the copy reads from, the way it reads the screen.</summary>
    private sealed class Canvas : IDisposable
    {
        private readonly IntPtr _bitmap, _before;

        public IntPtr Dc { get; }

        /// <summary>Painted pixel by pixel through Windows itself, so the test does not lean on the byte order it checks.</summary>
        public Canvas(int width, int height, Func<int, int, (byte R, byte G, byte B)> color)
        {
            Dc = Native.CreateCompatibleDC(IntPtr.Zero);
            var info = new Native.BITMAPINFO
            {
                bmiHeader = new Native.BITMAPINFOHEADER
                {
                    biSize = 40, biWidth = width, biHeight = height, biPlanes = 1, biBitCount = 32, biCompression = Native.BI_RGB,
                },
            };
            _bitmap = Native.CreateDIBSection(Dc, ref info, Native.DIB_RGB_COLORS, out _, IntPtr.Zero, 0);
            Assert.NotEqual(IntPtr.Zero, _bitmap);
            _before = Native.SelectObject(Dc, _bitmap);

            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var (r, g, b) = color(x, y);
                    TestNative.SetPixel(Dc, x, y, (uint)(r | g << 8 | b << 16));
                }
        }

        public void Dispose()
        {
            Native.SelectObject(Dc, _before);
            Native.DeleteObject(_bitmap);
            Native.DeleteDC(Dc);
        }
    }

    private static (byte R, byte G, byte B) Shade(int x, int y) => ((byte)(x * 30), (byte)(y * 40), (byte)(200 - x * 10 - y * 10));

    private static (byte R, byte G, byte B) At(Frame frame, int x, int y)
    {
        int i = (y * frame.Width + x) * 4;
        return (frame.Bgra[i + 2], frame.Bgra[i + 1], frame.Bgra[i]);
    }

    [Fact]
    public void A_copy_of_the_same_size_keeps_every_pixel_top_row_first_as_blue_green_red()
    {
        using var canvas = new Canvas(8, 6, Shade);

        Frame frame = WinScreen.Copy(canvas.Dc, new ScreenBox(0, 0, 8, 6), 8, 6);

        Assert.Equal((8, 6, 8 * 6 * 4), (frame.Width, frame.Height, frame.Bgra.Length));
        for (int y = 0; y < 6; y++)
            for (int x = 0; x < 8; x++)
                Assert.Equal(Shade(x, y), At(frame, x, y));
    }

    [Fact]
    public void Only_the_area_asked_for_is_copied()
    {
        using var canvas = new Canvas(8, 6, Shade);

        Frame frame = WinScreen.Copy(canvas.Dc, new ScreenBox(2, 1, 4, 3), 4, 3);

        Assert.Equal((4, 3), (frame.Width, frame.Height));
        Assert.Equal(Shade(2, 1), At(frame, 0, 0));
        Assert.Equal(Shade(5, 3), At(frame, 3, 2));
    }

    [Fact]
    public void A_smaller_picture_shows_the_whole_area_scaled_down()
    {
        using var canvas = new Canvas(8, 8, (x, _) => x < 4 ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255));

        Frame frame = WinScreen.Copy(canvas.Dc, new ScreenBox(0, 0, 8, 8), 4, 4);

        Assert.Equal((4, 4, 4 * 4 * 4), (frame.Width, frame.Height, frame.Bgra.Length));
        for (int y = 0; y < 4; y++)
        {
            var left = At(frame, 0, y);
            var right = At(frame, 3, y);
            Assert.True(left.R > 200 && left.B < 60, $"left is {left}");
            Assert.True(right.B > 200 && right.R < 60, $"right is {right}");
        }
    }

    [Fact]
    public void Scaling_down_blends_pixels_so_thin_lines_and_small_text_do_not_vanish()
    {
        // Black and white pixels in turn. Halved, each new pixel covers two of each and must come out gray.
        using var canvas = new Canvas(8, 8, (x, y) => (x + y) % 2 == 0 ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));

        Frame frame = WinScreen.Copy(canvas.Dc, new ScreenBox(0, 0, 8, 8), 4, 4);

        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
            {
                var gray = At(frame, x, y);
                Assert.InRange(gray.R, 90, 170);
                Assert.InRange(gray.G, 90, 170);
                Assert.InRange(gray.B, 90, 170);
            }
    }

    [Theory]
    [InlineData(0, 6, 8, 6)]
    [InlineData(8, -1, 8, 6)]
    [InlineData(8, 6, 0, 6)]
    [InlineData(8, 6, 8, -2)]
    [InlineData(8, 6, 40_000, 40_000)]
    public void A_size_that_makes_no_picture_is_refused(int areaWidth, int areaHeight, int width, int height)
    {
        using var canvas = new Canvas(8, 6, Shade);
        Assert.Throws<ArgumentException>(() => WinScreen.Copy(canvas.Dc, new ScreenBox(0, 0, areaWidth, areaHeight), width, height));
    }

    [Fact]
    public void A_source_that_cannot_be_read_fails_loudly()
    {
        Assert.Throws<InvalidOperationException>(() => WinScreen.Copy(new IntPtr(0x7FFF_0001), new ScreenBox(0, 0, 8, 6), 8, 6));
    }

    [Fact]
    public void No_handle_is_left_behind_whether_the_copy_works_or_fails()
    {
        using var canvas = new Canvas(64, 64, Shade);
        uint Handles() => TestNative.GetGuiResources(TestNative.GetCurrentProcess(), TestNative.GR_GDIOBJECTS);
        WinScreen.Copy(canvas.Dc, new ScreenBox(0, 0, 64, 64), 64, 64);
        uint before = Handles();

        for (int i = 0; i < 200; i++)
        {
            WinScreen.Copy(canvas.Dc, new ScreenBox(0, 0, 64, 64), 64, 64);
            WinScreen.Copy(canvas.Dc, new ScreenBox(0, 0, 64, 64), 32, 32);
            Assert.Throws<InvalidOperationException>(() => WinScreen.Copy(new IntPtr(0x7FFF_0001), new ScreenBox(0, 0, 8, 6), 8, 6));
        }

        // Each copy makes two handles. 600 copies that kept theirs would add 1200.
        long grown = (long)Handles() - before;
        Assert.True(grown < 50, $"{grown} handles more than before");
    }
}

/// <summary>The watch is fed by hand here, the way its hooks feed it. No hook is installed.</summary>
[Collection("Own mark")]
public class InputWatchTests
{
    private const int CapsLock = 0x14;

    /// <summary>What real input of the person carries in the place of our mark.</summary>
    private static readonly UIntPtr Theirs = UIntPtr.Zero;

    private readonly InputWatch _watch = new();
    private readonly List<string> _heard = new();

    public InputWatchTests()
    {
        _watch.TalkPressed += () => _heard.Add("pressed");
        _watch.TalkTap += () => _heard.Add("tap");
        _watch.TalkDone += held => _heard.Add($"done {held}");
        _watch.Person += (kind, x, y, tick) => _heard.Add($"{kind} {x},{y} @{tick}");
    }

    // ---- The person's input ----

    [Fact]
    public void A_key_the_person_presses_is_reported_and_goes_on_to_Windows()
    {
        Assert.False(_watch.SawKey(0x41, down: true, Theirs, 1000));
        _watch.Drain();
        Assert.Equal(new[] { "Key 0,0 @1000" }, _heard);
    }

    [Fact]
    public void A_key_going_up_is_not_reported()
    {
        // Letting go of Enter after a typed command must not look like a take-over.
        Assert.False(_watch.SawKey(0x0D, down: false, Theirs, 1000));
        _watch.Drain();
        Assert.Empty(_heard);
    }

    [Theory]
    [InlineData(Native.WM_MOUSEMOVE, "Move")]
    [InlineData(Native.WM_LBUTTONDOWN, "Button")]
    [InlineData(Native.WM_RBUTTONDOWN, "Button")]
    [InlineData(Native.WM_MBUTTONDOWN, "Button")]
    [InlineData(Native.WM_XBUTTONDOWN, "Button")]
    [InlineData(Native.WM_MOUSEWHEEL, "Wheel")]
    [InlineData(Native.WM_MOUSEHWHEEL, "Wheel")]
    public void What_the_person_does_with_the_mouse_is_reported_with_its_spot(int message, string kind)
    {
        _watch.SawMouse(message, 640, -20, Theirs, 1000);
        _watch.Drain();
        Assert.Equal(new[] { $"{kind} 640,-20 @1000" }, _heard);
    }

    [Theory]
    [InlineData(Native.WM_LBUTTONUP)]
    [InlineData(Native.WM_RBUTTONUP)]
    [InlineData(Native.WM_MBUTTONUP)]
    [InlineData(Native.WM_XBUTTONUP)]
    [InlineData(0)]
    public void A_button_going_up_or_an_unknown_message_is_not_reported(int message)
    {
        _watch.SawMouse(message, 640, 20, Theirs, 1000);
        _watch.Drain();
        Assert.Empty(_heard);
    }

    // ---- Our own input ----

    [Fact]
    public void Our_own_input_is_not_reported_and_never_held_back()
    {
        Assert.False(_watch.SawKey(0x41, true, WinHands.OwnMark, 1000));
        Assert.False(_watch.SawKey(CapsLock, true, WinHands.OwnMark, 1010));
        Assert.False(_watch.SawKey(CapsLock, false, WinHands.OwnMark, 1020));
        _watch.SawMouse(Native.WM_MOUSEMOVE, 5, 5, WinHands.OwnMark, 1030);
        _watch.SawMouse(Native.WM_LBUTTONDOWN, 5, 5, WinHands.OwnMark, 1040);
        _watch.SawMouse(Native.WM_MOUSEWHEEL, 5, 5, WinHands.OwnMark, 1050);
        _watch.Drain();
        Assert.Empty(_heard);
    }

    [Fact]
    public void Our_input_is_known_by_the_fixed_mark_not_by_the_one_a_test_can_change()
    {
        // With the sent mark at zero, input that carries zero is the person's and must still be seen.
        try
        {
            WinHands.Mark = UIntPtr.Zero;
            Assert.False(_watch.SawKey(0x41, true, Theirs, 1000));
            Assert.True(_watch.SawKey(CapsLock, true, Theirs, 1010));
            Assert.False(_watch.SawKey(0x42, true, WinHands.OwnMark, 1020));
            _watch.Drain();
            Assert.Equal(new[] { "Key 0,0 @1000", "pressed" }, _heard);
        }
        finally
        {
            WinHands.Mark = WinHands.OwnMark;
        }
    }

    // ---- The Talk key ----

    [Fact]
    public void The_talk_key_is_kept_from_Windows_on_down_on_repeat_and_on_up()
    {
        Assert.True(_watch.SawKey(CapsLock, true, Theirs, 1000));
        Assert.True(_watch.SawKey(CapsLock, true, Theirs, 1250));
        Assert.True(_watch.SawKey(CapsLock, false, Theirs, 1300));
        _watch.Drain();
        Assert.DoesNotContain(_heard, line => line.StartsWith("Key"));
    }

    [Fact]
    public void A_short_press_of_the_talk_key_raises_pressed_then_tap()
    {
        _watch.SawKey(CapsLock, true, Theirs, 1000);
        _watch.SawKey(CapsLock, false, Theirs, 1100);
        _watch.Drain();
        Assert.Equal(new[] { "pressed", "tap" }, _heard);
    }

    [Fact]
    public void A_hold_raises_pressed_at_once_and_done_with_the_time_held()
    {
        _watch.SawKey(CapsLock, true, Theirs, 1000);
        _watch.Drain();
        Assert.Equal(new[] { "pressed" }, _heard); // the recording can start while the key is still down

        _watch.SawKey(CapsLock, true, Theirs, 1250);
        _watch.SawKey(CapsLock, true, Theirs, 1280);
        _watch.SawKey(CapsLock, false, Theirs, 1600);
        _watch.Drain();
        Assert.Equal(new[] { "pressed", "done 600" }, _heard);
    }

    [Fact]
    public void An_up_of_the_talk_key_with_no_down_is_held_back_and_raises_nothing()
    {
        Assert.True(_watch.SawKey(CapsLock, false, Theirs, 1000));
        _watch.Drain();
        Assert.Empty(_heard);
    }

    [Fact]
    public void Another_key_can_be_the_talk_key()
    {
        _watch.TalkVk = 0x7B; // F12
        Assert.True(_watch.SawKey(0x7B, true, Theirs, 1000));
        Assert.True(_watch.SawKey(0x7B, false, Theirs, 1050));
        Assert.False(_watch.SawKey(CapsLock, true, Theirs, 2000));
        _watch.Drain();
        Assert.Equal(new[] { "pressed", "tap", "Key 0,0 @2000" }, _heard);
    }

    [Theory]
    [InlineData(0x10, 0xA0)]
    [InlineData(0x10, 0xA1)]
    [InlineData(0x11, 0xA2)]
    [InlineData(0x11, 0xA3)]
    [InlineData(0x12, 0xA4)]
    [InlineData(0x12, 0xA5)]
    public void A_talk_key_named_without_a_side_is_known_by_either_side(int talkVk, int seenVk)
    {
        // Windows tells the watch which Shift, Ctrl or Alt it was, never just "Shift".
        _watch.TalkVk = talkVk;
        Assert.True(_watch.SawKey(seenVk, true, Theirs, 1000));
        Assert.True(_watch.SawKey(seenVk, false, Theirs, 1050));
        _watch.Drain();
        Assert.Equal(new[] { "pressed", "tap" }, _heard);
    }

    [Fact]
    public void A_talk_key_named_with_a_side_is_only_that_side()
    {
        _watch.TalkVk = 0xA3; // right Ctrl
        Assert.False(_watch.SawKey(0xA2, true, Theirs, 1000));
        Assert.True(_watch.SawKey(0xA3, true, Theirs, 1010));
    }

    // ---- Order and trouble ----

    [Fact]
    public void Events_reach_the_listeners_in_the_order_they_were_seen()
    {
        _watch.SawMouse(Native.WM_MOUSEMOVE, 1, 1, Theirs, 1000);
        _watch.SawKey(CapsLock, true, Theirs, 1010);
        _watch.SawKey(0x41, true, Theirs, 1020);
        _watch.SawKey(CapsLock, false, Theirs, 1500);
        _watch.SawMouse(Native.WM_MOUSEWHEEL, 2, 2, Theirs, 1510);
        _watch.Drain();
        Assert.Equal(new[] { "Move 1,1 @1000", "pressed", "Key 0,0 @1020", "done 490", "Wheel 2,2 @1510" }, _heard);
    }

    [Fact]
    public void Nothing_is_raised_before_the_queue_is_emptied()
    {
        // The hooks only put events in a queue. The listeners run later, on another thread.
        _watch.SawKey(0x41, true, Theirs, 1000);
        _watch.SawKey(CapsLock, true, Theirs, 1010);
        Assert.Empty(_heard);
    }

    [Fact]
    public void A_listener_that_throws_stops_neither_the_other_listeners_nor_what_comes_after()
    {
        var watch = new InputWatch();
        var heard = new List<string>();
        watch.Person += (_, _, _, _) => throw new InvalidOperationException("a listener broke");
        watch.Person += (kind, _, _, tick) => heard.Add($"{kind} @{tick}");
        watch.TalkTap += () => throw new InvalidOperationException("a listener broke");
        watch.TalkTap += () => heard.Add("tap");

        watch.SawKey(0x41, true, Theirs, 1000);
        watch.SawKey(CapsLock, true, Theirs, 1010);
        watch.SawKey(CapsLock, false, Theirs, 1020);
        watch.SawKey(0x42, true, Theirs, 1030);
        watch.Drain();

        Assert.Equal(new[] { "Key @1000", "tap", "Key @1030" }, heard);
    }

    [Fact]
    public void Ten_thousand_events_come_out_whole_and_in_order()
    {
        var ticks = new List<long>();
        var watch = new InputWatch();
        watch.Person += (_, _, _, tick) => ticks.Add(tick);
        for (int i = 0; i < 10_000; i++) watch.SawMouse(Native.WM_MOUSEMOVE, i, i, Theirs, i);
        watch.Drain();
        Assert.Equal(Enumerable.Range(0, 10_000).Select(i => (long)i), ticks);
    }

    [Fact]
    public void Stop_and_Dispose_do_no_harm_on_a_watch_that_never_started()
    {
        var watch = new InputWatch();
        watch.Stop();
        watch.Dispose();
        watch.Dispose();
    }
}

/// <summary>
/// The guard with a watch that is fed by hand, a clock the test sets and made-up window titles. The
/// real titles are never read here: they belong to the owner of this PC.
/// </summary>
public class WinGuardTests
{
    private static readonly UIntPtr Theirs = UIntPtr.Zero;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    private readonly InputWatch _watch = new();
    private readonly PersonWatch _person = new();
    private readonly Options _options = new() { NeverLook = { "Payroll", "Bank" } };
    private readonly WinGuard _guard;
    private List<string> _titles = new() { "Notepad", "Inbox - Outlook" };
    private long _clock = 10_000;

    public WinGuardTests() => _guard = new WinGuard(_watch, _person, _options, () => _titles, () => Interlocked.Read(ref _clock));

    private void SetClock(long ms) => Interlocked.Exchange(ref _clock, ms);

    private void ThePersonPressesAKey(long tick)
    {
        _watch.SawKey(0x41, true, Theirs, tick);
        _watch.Drain();
    }

    // ---- Take-over ----

    [Fact]
    public void What_the_watch_reports_makes_the_person_active()
    {
        _guard.Arm();
        Assert.False(_guard.PersonActive);

        ThePersonPressesAKey(10_050);

        Assert.True(_guard.PersonActive);
    }

    [Fact]
    public void Our_own_input_never_makes_the_person_active()
    {
        _guard.Arm();

        _watch.SawKey(0x41, true, WinHands.OwnMark, 10_050);
        _watch.SawMouse(Native.WM_LBUTTONDOWN, 5, 5, WinHands.OwnMark, 10_060);
        _watch.SawMouse(Native.WM_MOUSEMOVE, 900, 900, WinHands.OwnMark, 10_070);
        _watch.Drain();

        Assert.False(_guard.PersonActive);
    }

    [Fact]
    public void A_bumped_mouse_does_not_make_the_person_active_but_a_moved_one_does()
    {
        _guard.Arm();

        _watch.SawMouse(Native.WM_MOUSEMOVE, 500, 500, Theirs, 10_050);
        _watch.SawMouse(Native.WM_MOUSEMOVE, 504, 502, Theirs, 10_060);
        _watch.Drain();
        Assert.False(_guard.PersonActive);

        _watch.SawMouse(Native.WM_MOUSEMOVE, 560, 500, Theirs, 10_090);
        _watch.Drain();
        Assert.True(_guard.PersonActive);
    }

    [Fact]
    public void Arm_forgets_what_the_person_did_before()
    {
        ThePersonPressesAKey(9_900);
        Assert.True(_guard.PersonActive);

        _guard.Arm();

        Assert.False(_guard.PersonActive);
    }

    [Fact]
    public void Arm_reads_the_clock_so_input_from_before_it_cannot_arrive_late_and_count()
    {
        _guard.Arm(); // at 10 000
        ThePersonPressesAKey(9_990);
        Assert.False(_guard.PersonActive);

        ThePersonPressesAKey(10_020);
        Assert.True(_guard.PersonActive);
    }

    // ---- Waiting until the person is still ----

    [Fact]
    public async Task The_wait_ends_at_once_when_the_person_has_been_still_long_enough()
    {
        ThePersonPressesAKey(8_000);
        await _guard.WaitStillAsync(1500, CancellationToken.None).WaitAsync(Soon);
    }

    [Fact]
    public async Task The_wait_ends_at_once_when_the_person_never_touched_anything()
    {
        await _guard.WaitStillAsync(1500, CancellationToken.None).WaitAsync(Soon);
    }

    [Fact]
    public async Task The_wait_goes_on_while_the_person_keeps_touching_and_ends_once_they_are_still()
    {
        ThePersonPressesAKey(9_900);
        Task wait = _guard.WaitStillAsync(300, CancellationToken.None);

        await Task.Delay(250);
        Assert.False(wait.IsCompleted, "the clock did not move, so only 100 ms of quiet have passed");

        ThePersonPressesAKey(10_100);
        SetClock(10_350);
        await Task.Delay(250);
        Assert.False(wait.IsCompleted, "a new touch restarts the quiet time");

        SetClock(10_400);
        await wait.WaitAsync(Soon);
    }

    [Fact]
    public async Task Arming_does_not_cut_the_wait_short()
    {
        ThePersonPressesAKey(9_990);
        _guard.Arm();
        Task wait = _guard.WaitStillAsync(300, CancellationToken.None);

        await Task.Delay(250);
        Assert.False(wait.IsCompleted);

        SetClock(10_290);
        await wait.WaitAsync(Soon);
    }

    [Fact]
    public async Task A_stop_ends_the_wait()
    {
        ThePersonPressesAKey(9_990);
        using var stop = new CancellationTokenSource();
        Task wait = _guard.WaitStillAsync(60_000, stop.Token);

        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WaitAsync(Soon));
    }

    [Fact]
    public async Task A_stop_that_came_before_the_wait_wins_even_when_the_person_is_still()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _guard.WaitStillAsync(0, new CancellationToken(true)));
    }

    // ---- The never-look list ----

    [Fact]
    public void No_private_window_gives_null()
    {
        Assert.Null(_guard.PrivateWindow());
    }

    [Fact]
    public void A_never_look_word_in_an_open_title_is_found()
    {
        _titles = new() { "Notepad", "Payroll 5 - Company A" };
        Assert.Equal("Payroll", _guard.PrivateWindow());
    }

    [Fact]
    public void The_titles_are_read_anew_each_time()
    {
        Assert.Null(_guard.PrivateWindow());

        _titles = new() { "bank recon.xlsx - Excel" };
        Assert.Equal("Bank", _guard.PrivateWindow());

        _titles = new();
        Assert.Null(_guard.PrivateWindow());
    }

    [Fact]
    public void The_words_are_the_ones_in_the_options_right_now()
    {
        _titles = new() { "Salaries.xlsx - Excel" };
        Assert.Null(_guard.PrivateWindow());

        _options.NeverLook = new() { "salaries" };
        Assert.Equal("salaries", _guard.PrivateWindow());
    }

    [Fact]
    public void When_the_titles_cannot_be_read_no_answer_is_made_up()
    {
        var guard = new WinGuard(_watch, _person, _options, () => throw new InvalidOperationException("no titles"), () => 0);
        Assert.Throws<InvalidOperationException>(() => guard.PrivateWindow());
    }

    [Fact]
    public void A_never_look_list_that_is_missing_is_refused_not_taken_as_empty()
    {
        _options.NeverLook = null!;
        Assert.Throws<ArgumentNullException>(() => _guard.PrivateWindow());
    }

    [Fact]
    public void A_guard_cannot_be_built_without_its_parts()
    {
        Assert.Throws<ArgumentNullException>(() => new WinGuard(null!, _person, _options, () => _titles, () => 0));
        Assert.Throws<ArgumentNullException>(() => new WinGuard(_watch, null!, _options, () => _titles, () => 0));
        Assert.Throws<ArgumentNullException>(() => new WinGuard(_watch, _person, null!, () => _titles, () => 0));
    }
}

/// <summary>
/// The test window and the tests meet only in the live run. These checks make sure they will find
/// each other: the program is where the tests look, and the file it writes is the file they read.
/// The window itself is not shown here.
/// </summary>
[Collection(Sta.OneAtATime)]
public class TestWindowFileTests
{
    /// <summary>Calls the test window's own writer straight from its file. No window is made.</summary>
    private static TargetState Written(string? error = null)
    {
        Assembly program = Assembly.LoadFrom(Path.ChangeExtension(TargetApp.ExePath(), ".dll"));
        MethodInfo write = program.GetType("VoiceDesk.TestTarget.StateFile", throwOnError: true)!
            .GetMethod("Json", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        var boxes = new Dictionary<string, int[]> { ["seven"] = new[] { 208, 181, 280, 104 }, ["thumb"] = new[] { -40, 700, 11, 22 } };

        var json = (string)write.Invoke(null, new object?[] { 42L, true, 1, 2, 3, "Hello, \"мир\"\n", 17, 62.5, "ctrl+a", "shift", boxes, error })!;
        return TargetState.Parse(json);
    }

    [Fact]
    public void The_test_window_is_built_where_the_tests_look_for_it()
    {
        Assert.True(File.Exists(TargetApp.ExePath()), TargetApp.ExePath());
    }

    [Fact]
    public void The_state_the_test_window_writes_is_the_state_the_tests_read()
    {
        TargetState state = Written();

        Assert.Equal((42L, true, 1, 2, 3), (state.Seq, state.Ready, state.Clicks, state.RightClicks, state.DoubleClicks));
        Assert.Equal(("Hello, \"мир\"\n", 17, 62.5, "ctrl+a", "shift"), (state.Text, state.FirstRow, state.Slider, state.LastKeys, state.Held));
        Assert.Equal(new ScreenBox(208, 181, 280, 104), state.Box("seven"));
        Assert.Equal((348, 233), state.Middle("seven"));
        Assert.Equal((-35, 711), state.Middle("thumb"));
        Assert.Null(state.Error);
    }

    [Fact]
    public void A_failure_of_the_test_window_reaches_the_tests()
    {
        Assert.Equal("it broke", Written("it broke").Error);
    }

    [Fact]
    public void A_box_the_window_does_not_name_is_refused_by_name()
    {
        var problem = Assert.Throws<KeyNotFoundException>(() => Written().Box("nowhere"));
        Assert.Contains("nowhere", problem.Message);
    }

    [Fact]
    public void The_test_window_is_built_as_agreed_and_writes_what_is_done_to_it()
    {
        // Built and laid out in memory only. It is never shown, so nothing of it reaches the screen.
        string stateFile = Path.Combine(Path.GetTempPath(), $"voicedesk-unshown-window-{Guid.NewGuid():N}.json");
        Exception? problem = null;
        var builder = new Thread(() =>
        {
            try
            {
                Assembly program = Assembly.LoadFrom(Path.ChangeExtension(TargetApp.ExePath(), ".dll"));
                Type type = program.GetType("VoiceDesk.TestTarget.TargetWindow", throwOnError: true)!;
                var window = (System.Windows.Window)Activator.CreateInstance(
                    type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object?[] { stateFile }, null)!;

                Assert.Equal(TargetApp.Title, window.Title);
                Assert.Equal((200.0, 150.0, 900.0, 620.0), (window.Left, window.Top, window.Width, window.Height));
                Assert.True(window.Topmost);

                var content = (System.Windows.FrameworkElement)window.Content;
                content.Measure(new System.Windows.Size(884, 581));
                content.Arrange(new System.Windows.Rect(0, 0, 884, 581));

                var parts = Parts(content).ToList();
                var seven = parts.OfType<System.Windows.Controls.Button>().Single();
                var text = parts.OfType<System.Windows.Controls.TextBox>().Single();
                var list = parts.OfType<System.Windows.Controls.ListBox>().Single();
                var slider = parts.OfType<System.Windows.Controls.Slider>().Single();
                var areas = parts.OfType<System.Windows.Controls.Border>().ToList();
                Assert.Equal("Seven", seven.Content);
                Assert.Equal(300, list.Items.Count);
                Assert.Equal(("Row 1", "Row 300"), (list.Items[0], list.Items[299]));
                Assert.Equal(2, areas.Count);

                seven.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                seven.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                areas[0].RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Right)
                {
                    RoutedEvent = System.Windows.UIElement.MouseRightButtonUpEvent,
                });
                text.Text = "Hello, мир";
                slider.Value = 40;

                Assert.False(window.IsVisible);
            }
            catch (Exception e)
            {
                problem = e;
            }
            finally
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        builder.SetApartmentState(ApartmentState.STA);
        // A builder that got stuck must fail this test, and must not keep the test run alive after it.
        builder.IsBackground = true;
        builder.Start();

        try
        {
            Assert.True(builder.Join(TimeSpan.FromSeconds(60)), "The thread that builds the test window did not end within 60 seconds.");
            Assert.True(problem == null, problem?.ToString());
            TargetState state = TargetState.Parse(File.ReadAllText(stateFile));
            Assert.Equal((2, 1, 0), (state.Clicks, state.RightClicks, state.DoubleClicks));
            Assert.Equal(("Hello, мир", 40.0, 1), (state.Text, state.Slider, state.FirstRow));
            Assert.False(state.Ready, "a window that was never shown must not say it is ready");
            Assert.Empty(state.Boxes);
        }
        finally
        {
            File.Delete(stateFile);
            File.Delete(stateFile + ".new");
        }
    }

    /// <summary>A control and everything inside it.</summary>
    private static IEnumerable<object> Parts(object part)
    {
        yield return part;
        if (part is not System.Windows.DependencyObject holder) yield break;
        foreach (object child in System.Windows.LogicalTreeHelper.GetChildren(holder))
            foreach (object inner in Parts(child))
                yield return inner;
    }
}
