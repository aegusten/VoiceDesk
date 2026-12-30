using VoiceDesk.Core.Win;

namespace VoiceDesk.Tests;

/// <summary>Which clicks count as the person's own, and which of their input is no take-over.</summary>
public class OwnClickTests
{
    private const int Down = Native.WM_LBUTTONDOWN, Up = Native.WM_LBUTTONUP, Move = Native.WM_MOUSEMOVE;
    private static readonly UIntPtr Nobody = UIntPtr.Zero;

    private readonly InputWatch _watch = new();
    private readonly PersonWatch _person = new();
    private readonly WinGuard _guard;
    private long _now = 1000;

    public OwnClickTests()
    {
        _guard = new WinGuard(_watch, _person, new Options(), () => Array.Empty<string>(), () => _now);
        _guard.Arm();
    }

    private void Mouse(int message, int x, int y, long at, UIntPtr? mark = null, bool injected = false) =>
        _watch.SawMouse(message, x, y, mark ?? Nobody, at, injected);

    [Fact]
    public void A_press_and_release_of_the_person_is_a_click_and_counts_once()
    {
        Mouse(Down, 10, 20, 1100);
        Assert.Null(_watch.TakeClick());
        Mouse(Up, 11, 21, 1180);
        Assert.Equal(new OwnClick(10, 20, 11, 21, 1100, 1180), _watch.TakeClick());
        Assert.Null(_watch.TakeClick());
    }

    [Fact]
    public void A_click_with_our_mark_is_not_the_persons()
    {
        Mouse(Down, 10, 20, 1100, WinHands.OwnMark);
        Mouse(Up, 10, 20, 1150, WinHands.OwnMark);
        Assert.Null(_watch.TakeClick());
    }

    [Fact]
    public void An_injected_click_without_a_mark_is_not_the_persons()
    {
        Mouse(Down, 10, 20, 1100, injected: true);
        Mouse(Up, 10, 20, 1150, injected: true);
        Assert.Null(_watch.TakeClick());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Half_a_click_of_the_person_is_none(bool downInjected, bool upInjected)
    {
        Mouse(Down, 10, 20, 1100, injected: downInjected);
        Mouse(Up, 10, 20, 1150, injected: upInjected);
        Assert.Null(_watch.TakeClick());
    }

    [Fact]
    public void An_injected_press_after_a_real_click_wipes_it()
    {
        Mouse(Down, 10, 20, 1100);
        Mouse(Up, 10, 20, 1150);
        Mouse(Down, 10, 20, 1160, injected: true);
        Assert.Null(_watch.TakeClick());
    }

    // ---- What is no take-over ----

    [Fact]
    public void Going_to_the_question_and_clicking_on_it_is_no_take_over()
    {
        _watch.Excused = (kind, x, _) => kind == PersonInput.Move || (kind == PersonInput.Button && x < 100);
        Mouse(Move, 900, 900, 1100);
        Mouse(Move, 50, 50, 1200);
        Mouse(Down, 50, 50, 1300);
        Mouse(Up, 50, 50, 1350);
        _watch.Drain();
        Assert.False(_guard.PersonActive);
        Assert.Equal(1350, _watch.LastTouchMs);
    }

    [Fact]
    public void A_click_elsewhere_a_key_and_the_wheel_still_are()
    {
        _watch.Excused = (kind, x, _) => kind == PersonInput.Move || (kind == PersonInput.Button && x < 100);
        Mouse(Down, 500, 50, 1300);
        _watch.Drain();
        Assert.True(_guard.PersonActive);

        _now = 2000;
        _guard.Arm();
        _watch.SawKey(0x41, true, Nobody, 2100);
        _watch.Drain();
        Assert.True(_guard.PersonActive);

        _now = 3000;
        _guard.Arm();
        Mouse(Native.WM_MOUSEWHEEL, 50, 50, 3100);
        _watch.Drain();
        Assert.True(_guard.PersonActive);
    }

    [Fact]
    public void An_injected_click_on_the_question_is_not_excused()
    {
        _watch.Excused = (_, _, _) => true;
        Mouse(Down, 50, 50, 1300, injected: true);
        _watch.Drain();
        Assert.True(_guard.PersonActive);
    }

    [Fact]
    public void Once_the_question_is_gone_the_same_moves_are_a_take_over_again()
    {
        _watch.Excused = (_, _, _) => true;
        Mouse(Move, 900, 900, 1100);
        _watch.Excused = null;
        Mouse(Move, 100, 100, 1200);
        Mouse(Move, 200, 200, 1250);
        _watch.Drain();
        Assert.True(_guard.PersonActive);
    }

    [Fact]
    public void Our_own_input_is_no_touch_of_the_person()
    {
        long before = _watch.LastTouchMs;
        Mouse(Move, 5, 5, 9000, WinHands.OwnMark);
        Assert.Equal(before, _watch.LastTouchMs);
    }
}
