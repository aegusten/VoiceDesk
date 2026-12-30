using System.Collections.Concurrent;
using System.Diagnostics;
using VoiceDesk.Core.Win;

namespace VoiceDesk.Tests;

/// <summary>
/// Live tests: the real mouse, keyboard, screen and hooks, on the test window. They move the real
/// pointer and press real keys, so they run only when their category is asked for, and with hands
/// off the mouse and the keyboard for as long as they run:
///
///   dotnet test tests\VoiceDesk.Tests --nologo --filter "Category=Desktop"
///
/// Every test gets a fresh test window. Nothing here may run from a static field or from test
/// data: such code runs even when the tests are filtered out.
/// </summary>
[Collection("Desktop")]
[Trait("Category", "Desktop")]
public class DesktopTests : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly WinHands _hands = new();
    private readonly WinScreen _screen = new();
    private readonly TargetApp _app;

    public DesktopTests()
    {
        DesktopNative.SeeRealPixels();
        _app = TargetApp.Start();
    }

    public void Dispose()
    {
        WinHands.Mark = WinHands.OwnMark;
        _hands.LetGo();
        _app.Dispose();
    }

    private void GoTo(string box)
    {
        var (x, y) = _app.State().Middle(box);
        _hands.Move(x, y, 60, None);
    }

    private void ClickOn(string box, MouseButton button = MouseButton.Left, int times = 1)
    {
        GoTo(box);
        _hands.Click(button, times);
    }

    /// <summary>Gives the window time to count what it should not count, then reads its state.</summary>
    private TargetState Settled()
    {
        Thread.Sleep(300);
        return _app.State();
    }

    private static void Until(Func<bool> done, string what, int timeoutMs = 3000)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"Waited {timeoutMs} ms for {what}.");
            Thread.Sleep(20);
        }
    }

    // ---- Mouse buttons ----

    [Fact]
    [Trait("Category", "Desktop")]
    public void A_click_on_Seven_gives_one_click()
    {
        ClickOn("seven");
        _app.WaitFor(state => state.Clicks >= 1, "the click on Seven");

        TargetState after = Settled();
        Assert.Equal((1, 0, 0), (after.Clicks, after.RightClicks, after.DoubleClicks));
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void A_right_click_counts_once_and_is_no_left_click()
    {
        ClickOn("right", MouseButton.Right);
        _app.WaitFor(state => state.RightClicks >= 1, "the right click");

        TargetState after = Settled();
        Assert.Equal((0, 1, 0), (after.Clicks, after.RightClicks, after.DoubleClicks));
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void A_double_click_counts_once()
    {
        ClickOn("double", MouseButton.Left, 2);
        _app.WaitFor(state => state.DoubleClicks >= 1, "the double click");

        TargetState after = Settled();
        Assert.Equal((0, 0, 1), (after.Clicks, after.RightClicks, after.DoubleClicks));
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void The_clicks_of_a_triple_click_come_quickly_enough_to_be_one_run()
    {
        // Windows counts 1, 2, 3 when the clicks follow closely. Too slow, it would count 1, 1, 1 and no double click.
        ClickOn("double", MouseButton.Left, 3);
        _app.WaitFor(state => state.DoubleClicks >= 1, "the triple click");

        Assert.Equal(1, Settled().DoubleClicks);
    }

    // ---- Moving ----

    [Fact]
    [Trait("Category", "Desktop")]
    public void The_pointer_lands_on_the_exact_pixel_by_jump_and_by_glide()
    {
        ScreenBox window = _app.State().Box("window");
        var spots = new[]
        {
            (window.X + 1, window.Y + 1),
            (window.X + 333, window.Y + 217),
            (window.Right - 2, window.Bottom - 2),
            (window.X + 500, window.Y + 99),
        };

        foreach (var (x, y) in spots)
        {
            _hands.Move(x, y, 0, None);
            Assert.Equal((x, y), _hands.Where());
        }

        foreach (var (x, y) in spots)
        {
            var clock = Stopwatch.StartNew();
            _hands.Move(x, y, 90, None);
            Assert.Equal((x, y), _hands.Where());
            Assert.InRange(clock.ElapsedMilliseconds, 60, 500);
        }
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void Dragging_the_slider_moves_its_value_with_the_mouse()
    {
        TargetState before = _app.State();
        Assert.Equal(0, before.Slider);
        var (x, y) = before.Middle("thumb");
        int half = before.Box("slider").Width / 2;

        _hands.Move(x, y, 60, None);
        _hands.Down(MouseButton.Left);
        _hands.Move(x + half, y, 300, None);
        _hands.Up(MouseButton.Left);
        _app.WaitFor(state => state.Slider > 0, "the slider to follow the drag");

        // Half the length of the slider is about half of its range.
        Assert.InRange(Settled().Slider, 35, 65);
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void Turning_the_wheel_scrolls_the_list_and_plus_is_up()
    {
        // The click makes the window the active one, for a Windows that sends the wheel only there.
        ClickOn("list");
        Assert.Equal(1, Settled().FirstRow);

        _hands.Wheel(-3, false);
        TargetState down = _app.WaitFor(state => state.FirstRow > 1, "the list to scroll down");

        _hands.Wheel(3, false);
        _app.WaitFor(state => state.FirstRow < down.FirstRow, "the list to scroll back up");
    }

    // ---- Keyboard ----

    [Fact]
    [Trait("Category", "Desktop")]
    public void A_password_box_is_known_only_while_it_has_the_focus()
    {
        ClickOn("text");
        Until(() => !WinFocus.PasswordBoxHasFocus(), "the plain text box to count as no password box");

        ClickOn("password");
        Until(WinFocus.PasswordBoxHasFocus, "the password box to be seen");

        ClickOn("text");
        Until(() => !WinFocus.PasswordBoxHasFocus(), "the focus to be seen leaving the password box");
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void Typed_text_lands_in_the_text_box_exactly()
    {
        ClickOn("text");
        _hands.Type("Hello, мир", None);

        _app.WaitFor(state => state.Text == "Hello, мир", "the typed text");
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void Ctrl_A_and_new_text_replace_what_was_there()
    {
        ClickOn("text");
        _hands.Type("first", None);
        _app.WaitFor(state => state.Text == "first", "the first text");

        _hands.KeyDown(Keys.Ctrl);
        _hands.KeyDown(0x41);
        _hands.KeyUp(0x41);
        _hands.KeyUp(Keys.Ctrl);
        _app.WaitFor(state => state.LastKeys == "ctrl+a", "ctrl+a to reach the window");

        _hands.Type("second", None);
        _app.WaitFor(state => state.Text == "second", "the new text to stand alone");
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void LetGo_releases_a_Shift_that_was_held()
    {
        ClickOn("text");
        _hands.KeyDown(Keys.Shift);
        _app.WaitFor(state => state.Held == "shift", "the window to see Shift go down");
        Assert.True(DesktopNative.IsDown(Keys.Shift), "Windows does not see Shift as down");

        _hands.LetGo();

        _app.WaitFor(state => state.Held == "", "the window to see Shift let go");
        Assert.False(DesktopNative.IsDown(Keys.Shift), "Windows still sees Shift as down");
    }

    // ---- The screen ----

    [Fact]
    [Trait("Category", "Desktop")]
    public void A_picture_has_the_size_asked_for_and_shows_what_is_on_the_screen()
    {
        TargetState state = _app.State();
        ScreenBox window = state.Box("window");
        Thread.Sleep(700); // Windows fades a new window in. Wait until it is fully there.

        Frame same = _screen.Grab(window, window.Width, window.Height);
        Assert.Equal((window.Width, window.Height), (same.Width, same.Height));
        Assert.True(HasMoreThanOneColor(same), "the picture is one flat color");
        // The two colored areas are where the window says they are, in their own colors.
        AssertColor((255, 160, 122), same, state.Box("right").X - window.X + 12, state.Box("right").Y - window.Y + 12);
        AssertColor((144, 238, 144), same, state.Box("double").X - window.X + 12, state.Box("double").Y - window.Y + 12);

        Frame half = _screen.Grab(window, window.Width / 2, window.Height / 2);
        Assert.Equal((window.Width / 2, window.Height / 2), (half.Width, half.Height));
        Assert.True(HasMoreThanOneColor(half), "the scaled picture is one flat color");
        AssertColor((255, 160, 122), half, (state.Box("right").X - window.X + 12) / 2, (state.Box("right").Y - window.Y + 12) / 2);

        ScreenBox all = _screen.Bounds;
        Assert.True(all.Width > 0 && all.Height > 0, $"the screen is {all.Width} x {all.Height}");
        var view = new View(all, 1920);
        Frame whole = _screen.Grab(all, view.Width, view.Height);
        Assert.Equal((view.Width, view.Height), (whole.Width, whole.Height));
        Assert.True(HasMoreThanOneColor(whole), "the picture of the whole screen is one flat color");
    }

    private static bool HasMoreThanOneColor(Frame frame)
    {
        for (int i = 4; i < frame.Bgra.Length; i += 4)
            if (frame.Bgra[i] != frame.Bgra[0] || frame.Bgra[i + 1] != frame.Bgra[1] || frame.Bgra[i + 2] != frame.Bgra[2])
                return true;
        return false;
    }

    private static void AssertColor((int R, int G, int B) wanted, Frame frame, int x, int y)
    {
        int i = (y * frame.Width + x) * 4;
        var found = (R: (int)frame.Bgra[i + 2], G: (int)frame.Bgra[i + 1], B: (int)frame.Bgra[i]);
        bool close = Math.Abs(found.R - wanted.R) <= 10 && Math.Abs(found.G - wanted.G) <= 10 && Math.Abs(found.B - wanted.B) <= 10;
        Assert.True(close, $"at {x},{y} the picture shows {found}, not {wanted}");
    }

    // ---- Open windows and the never-look list ----

    [Fact]
    [Trait("Category", "Desktop")]
    public void The_test_window_is_among_the_open_titles_until_it_is_minimized()
    {
        // The titles are never printed: they are the windows of whoever runs this.
        Assert.True(WinWindows.Titles().Contains(TargetApp.Title), "the test window is not listed");

        _app.Minimize();
        Until(() => !WinWindows.Titles().Contains(TargetApp.Title), "the minimized window to leave the list");

        _app.Restore();
        Until(() => WinWindows.Titles().Contains(TargetApp.Title), "the restored window to be listed again");
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void The_guard_finds_the_test_window_by_a_never_look_word()
    {
        using var watch = new InputWatch(); // not started: this check needs the titles only
        var options = new Options { NeverLook = new List<string> { "desk TEST win" } };
        var guard = new WinGuard(watch, new PersonWatch(), options);

        Assert.Equal("desk TEST win", guard.PrivateWindow());

        options.NeverLook = new List<string> { $"no window carries {Guid.NewGuid():N}" };
        Assert.Null(guard.PrivateWindow());
    }

    // ---- The watch ----

    [Fact]
    [Trait("Category", "Desktop")]
    public void The_watch_is_blind_to_our_input_and_takes_it_for_the_persons_once_the_mark_is_gone()
    {
        using var watch = new InputWatch();
        var seen = new ConcurrentQueue<string>();
        watch.Person += (kind, _, _, _) => seen.Enqueue(kind.ToString());
        watch.TalkPressed += () => seen.Enqueue("Talk");
        watch.Start();
        try
        {
            ClickOn("text");
            _hands.Type("ab", None);
            _hands.KeyDown(0x43);
            _hands.KeyUp(0x43);
            GoTo("list");
            _hands.Wheel(-1, false);
            Thread.Sleep(300);
            Assert.True(seen.IsEmpty, "the watch took our own input for the person's: " + string.Join(", ", seen));

            WinHands.Mark = UIntPtr.Zero;
            GoTo("seven");
            _hands.Click(MouseButton.Left, 1);
            _hands.KeyDown(0x43);
            _hands.KeyUp(0x43);
            _hands.Wheel(-1, false);
            WinHands.Mark = WinHands.OwnMark;

            foreach (string kind in new[] { "Move", "Button", "Key", "Wheel" })
                Until(() => seen.Contains(kind), $"the watch to report {kind}");
            Assert.DoesNotContain("Talk", seen);
        }
        finally
        {
            WinHands.Mark = WinHands.OwnMark;
            watch.Stop();
        }
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public void A_Caps_Lock_tap_and_a_hold_raise_tap_and_done_and_leave_the_light_as_it_was()
    {
        using var watch = new InputWatch();
        var heard = new ConcurrentQueue<string>();
        watch.TalkPressed += () => heard.Enqueue("pressed");
        watch.TalkTap += () => heard.Enqueue("tap");
        watch.TalkDone += heldMs => heard.Enqueue($"done {heldMs}");
        bool before = DesktopNative.CapsLockOn();
        watch.Start();
        try
        {
            WinHands.Mark = UIntPtr.Zero;

            _hands.KeyDown(DesktopNative.VK_CAPITAL);
            Thread.Sleep(80);
            _hands.KeyUp(DesktopNative.VK_CAPITAL);
            Until(() => heard.Count >= 2, "the tap to be told");
            Assert.Equal(new[] { "pressed", "tap" }, heard.ToArray());
            // Checked after each press: two presses that got through would switch the light on and off again.
            Assert.Equal(before, DesktopNative.CapsLockOn());

            _hands.KeyDown(DesktopNative.VK_CAPITAL);
            Thread.Sleep(600);
            _hands.KeyUp(DesktopNative.VK_CAPITAL);
            Until(() => heard.Count >= 4, "the hold to be told");
            string[] all = heard.ToArray();
            Assert.Equal("pressed", all[2]);
            Assert.StartsWith("done ", all[3]);
            Assert.InRange(long.Parse(all[3]["done ".Length..]), 550, 1500);
            Assert.Equal(before, DesktopNative.CapsLockOn());
        }
        finally
        {
            WinHands.Mark = WinHands.OwnMark;
            watch.Stop();

            // If a press got through after all, put the light back the way it was found.
            if (DesktopNative.CapsLockOn() != before)
            {
                _hands.KeyDown(DesktopNative.VK_CAPITAL);
                _hands.KeyUp(DesktopNative.VK_CAPITAL);
            }
        }
    }

    [Fact]
    [Trait("Category", "Desktop")]
    public async Task The_guard_sees_the_person_take_over_and_waits_until_they_are_still()
    {
        using var watch = new InputWatch();
        var guard = new WinGuard(watch, new PersonWatch(), new Options());
        watch.Start();
        try
        {
            guard.Arm();
            ClickOn("seven");
            Thread.Sleep(200);
            Assert.False(guard.PersonActive, "our own click counted as the person's");

            WinHands.Mark = UIntPtr.Zero;
            _hands.KeyDown(0x43);
            _hands.KeyUp(0x43);
            WinHands.Mark = WinHands.OwnMark;
            Until(() => guard.PersonActive, "the guard to see the key press");

            var clock = Stopwatch.StartNew();
            await guard.WaitStillAsync(500, None);
            Assert.InRange(clock.ElapsedMilliseconds, 200, 3000);

            guard.Arm();
            Assert.False(guard.PersonActive, "Arm did not forget the key press");
        }
        finally
        {
            WinHands.Mark = WinHands.OwnMark;
            watch.Stop();
        }
    }
}
