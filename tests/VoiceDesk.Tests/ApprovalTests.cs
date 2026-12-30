using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using VoiceDesk.App;
using VoiceDesk.Core.Win;

namespace VoiceDesk.Tests;

/// <summary>A question that is not on any screen. The test answers it.</summary>
internal sealed class FakeQuestion : IQuestionView
{
    public event Action<Verdict>? Answered;
    public ScreenBox? Area { get; private set; }
    public int Closes;
    public Action? OnOpen;

    public void Open()
    {
        Area = new ScreenBox(0, 0, 100, 100);
        OnOpen?.Invoke();
    }

    public void Close()
    {
        Area = null;
        Closes++;
    }

    public void Say(Verdict verdict) => Answered?.Invoke(verdict);
}

/// <summary>The rules of the question, and the wait for its answer.</summary>
public class ApprovalTests
{
    private const long Shown = 10_000;
    private static readonly ScreenBox Allow = new(100, 200, 80, 30);

    private readonly InputWatch _watch = new();
    private readonly FakeQuestion _view = new();
    private long _now = 50_000;

    private static OwnClick Click(int x = 120, int y = 210, long down = Shown + 800, long up = Shown + 880, int? upX = null) =>
        new(x, y, upX ?? x, y, down, up);

    [Fact]
    public void A_click_of_the_person_on_Allow_is_a_yes() =>
        Assert.True(ApprovalRules.IsYes(Click(), Allow, Shown, Shown + 900));

    [Fact]
    public void Without_a_click_of_the_person_nothing_is() =>
        Assert.False(ApprovalRules.IsYes(null, Allow, Shown, Shown + 900));

    [Theory]
    [InlineData(699, false)]
    [InlineData(700, true)]
    public void Allow_is_deaf_at_first(int after, bool yes) =>
        Assert.Equal(yes, ApprovalRules.IsYes(Click(down: Shown + after, up: Shown + 760), Allow, Shown, Shown + 800));

    [Fact]
    public void A_click_that_began_or_ended_elsewhere_or_is_old_is_no_yes()
    {
        Assert.False(ApprovalRules.IsYes(Click(x: 99), Allow, Shown, Shown + 900));
        Assert.False(ApprovalRules.IsYes(Click(upX: 180), Allow, Shown, Shown + 900));
        Assert.False(ApprovalRules.IsYes(Click(), Allow, Shown, Shown + 880 + ApprovalRules.FreshMs + 1));
        Assert.False(ApprovalRules.IsYes(Click(), null, Shown, Shown + 900));
    }

    // ---- The wait ----

    private Approver Build() => new(_watch, work => { work(); return Task.CompletedTask; }, _ => _view, () => _now);

    private static readonly Question Asked = new("Click \"Send\"", "Mail");

    private void Mouse(int message, int x, int y, bool injected = false) => _watch.SawMouse(message, x, y, UIntPtr.Zero, _now, injected);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_answer_comes_back_once_the_question_is_gone(bool allowed)
    {
        Verdict verdict = allowed ? Verdict.Allowed : Verdict.Refused;
        _view.OnOpen = () => _view.Say(verdict);
        Assert.Equal(verdict, await Build().AskAsync(Asked, CancellationToken.None));
        Assert.Equal(1, _view.Closes);
        Assert.Null(_watch.Excused);
    }

    [Fact]
    public async Task A_stop_takes_the_question_off_the_screen()
    {
        using var stop = new CancellationTokenSource();
        _view.OnOpen = stop.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Build().AskAsync(Asked, stop.Token));
        Assert.Equal(1, _view.Closes);
        Assert.Null(_watch.Excused);
    }

    [Theory]
    [InlineData("key")]
    [InlineData("click elsewhere")]
    [InlineData("injected click on it")]
    public async Task Doing_something_else_ends_the_question_without_a_yes(string what)
    {
        _view.OnOpen = () =>
        {
            _now += 10;
            if (what == "key") _watch.SawKey(0x41, true, UIntPtr.Zero, _now);
            else if (what == "click elsewhere") Mouse(Native.WM_LBUTTONDOWN, 500, 500);
            else Mouse(Native.WM_LBUTTONDOWN, 50, 50, injected: true);
            _watch.Drain();
        };
        Assert.Equal(Verdict.TookOver, await Build().AskAsync(Asked, CancellationToken.None));
    }

    [Fact]
    public async Task What_happened_before_the_question_and_turning_the_wheel_do_not_end_it()
    {
        _watch.SawKey(0x41, true, UIntPtr.Zero, _now);
        _view.OnOpen = () =>
        {
            _now += 10;
            Mouse(Native.WM_MOUSEWHEEL, 500, 500);
            _watch.Drain();
            _view.Say(Verdict.Refused);
        };
        Task<Verdict> asked = Build().AskAsync(Asked, CancellationToken.None);
        _now += 1000;
        Assert.Equal(Verdict.Refused, await asked);
    }

    [Fact]
    public async Task The_answer_waits_until_the_hand_is_still()
    {
        _view.OnOpen = () =>
        {
            Mouse(Native.WM_LBUTTONUP, 50, 50);
            _view.Say(Verdict.Allowed);
        };
        Task<Verdict> asked = Build().AskAsync(Asked, CancellationToken.None);
        await Task.Delay(150);
        Assert.False(asked.IsCompleted);
        Assert.NotNull(_watch.Excused);
        Volatile.Write(ref _now, _now + ApprovalRules.StillMs);
        Assert.Equal(Verdict.Allowed, await asked.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    // ---- The whole way, from the brain's group to the hands ----

    /// <summary>One group of three clicks, the middle one on Delete. The person goes to the question and answers it.</summary>
    private async Task<(FakeHands Hands, FakeBrain Brain)> Group(Action answer)
    {
        var hands = new FakeHands();
        var brain = new FakeBrain();
        var options = new Options();
        var screen = new FakeScreen();
        var names = new FakeNames { Under = (x, _) => x is > 190 and < 210 ? new ScreenPart { Kind = PartKind.Button, Name = "Delete", Id = "d" } : new ScreenPart() };
        var guard = new WinGuard(_watch, new PersonWatch(), options, () => Array.Empty<string>(), () => _now);
        var op = new AskFirst(new Operator(screen, hands, options, sleep: (_, _) => { }), names, Build(),
            () => new View(screen.Bounds, options.LongestSide), hands.Where);
        brain.Turns.Enqueue(FakeBrain.Does(
            FakeBrain.Act("left_click", """{"coordinate": [75, 75]}"""),
            FakeBrain.Act("left_click", """{"coordinate": [150, 150]}"""),
            FakeBrain.Act("left_click", """{"coordinate": [225, 225]}""")));
        _view.OnOpen = () =>
        {
            _now += 100;
            answer();
            _watch.Drain();
            // Nobody touches anything from here on.
            Volatile.Write(ref _now, _now + 5000);
        };
        await new Assistant(brain, op, new FakeVoice(), guard, options).HearAsync("tidy up").WaitAsync(TimeSpan.FromSeconds(20));
        return (hands, brain);
    }

    [Fact]
    public async Task The_persons_way_to_the_question_and_click_on_it_do_not_drop_the_rest_of_the_group()
    {
        (FakeHands hands, _) = await Group(() =>
        {
            Mouse(Native.WM_MOUSEMOVE, 900, 900);
            Mouse(Native.WM_MOUSEMOVE, 50, 50);
            Mouse(Native.WM_LBUTTONDOWN, 50, 50);
            Mouse(Native.WM_LBUTTONUP, 50, 50);
            _view.Say(Verdict.Allowed);
        });
        Assert.Equal(3, hands.Log.Count(line => line == "click Left x1"));
    }

    [Fact]
    public async Task A_no_drops_the_rest_of_the_group()
    {
        (FakeHands hands, FakeBrain brain) = await Group(() => _view.Say(Verdict.Refused));
        Assert.Single(hands.Log, line => line == "click Left x1");
        Assert.Equal(new[] { "OK", AskFirst.Refused, Texts.Halted }, brain.Got[1].Answers.Select(answer => answer.Text));
    }

    [Fact]
    public async Task A_click_elsewhere_during_the_question_is_a_take_over()
    {
        (FakeHands hands, FakeBrain brain) = await Group(() => Mouse(Native.WM_LBUTTONDOWN, 900, 900));
        Assert.Single(hands.Log, line => line == "click Left x1");
        Assert.Equal(new[] { "OK", AskFirst.WentOn, Texts.TookOver }, brain.Got[1].Answers.Select(answer => answer.Text));
    }
}

/// <summary>The question itself, built but never shown.</summary>
[Collection(Sta.OneAtATime)]
public class ApprovalWindowTests
{
    private long _now = 10_000;
    private OwnClick? _click;
    private readonly List<Verdict> _answers = new();

    private void With(Action<ApprovalWindow> body, Question? question = null) => Sta.Run(() =>
    {
        var window = new ApprovalWindow(question ?? new Question("Click \"Send\"", "Mail"),
            () => { OwnClick? taken = _click; _click = null; return taken; }, () => new Rect(500, 900, 100, 40), () => _now)
        {
            AllowBox = () => new ScreenBox(0, 0, 100, 100),
        };
        window.Answered += _answers.Add;
        body(window);
        window.Close();
    });

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject =>
        LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(child => (child is T hit ? new[] { hit } : Array.Empty<T>()).Concat(Find<T>(child)));

    private static Button Named(ApprovalWindow window, string name) => Find<Button>(window).Single(button => (string)button.Content == name);

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Fact]
    public void Allow_takes_the_persons_click_and_only_after_a_moment() => With(window =>
    {
        window.Opened();
        _now += 300;
        _click = new OwnClick(50, 50, 50, 50, _now, _now);
        Press(Named(window, "Allow"));
        Assert.Empty(_answers);

        _now += 700;
        _click = new OwnClick(50, 50, 50, 50, _now, _now);
        Press(Named(window, "Allow"));
        Assert.Equal(new[] { Verdict.Allowed }, _answers);
    });

    [Fact]
    public void Allow_pressed_by_a_program_does_nothing() => With(window =>
    {
        // By an injected click, a sent message or UI Automation: the button is pressed and no hand did it.
        window.Opened();
        _now += 5000;
        Press(Named(window, "Allow"));
        Assert.Empty(_answers);
    });

    [Fact]
    public void A_click_from_before_the_question_is_thrown_away() => With(window =>
    {
        _click = new OwnClick(50, 50, 50, 50, _now, _now);
        window.Opened();
        Assert.Null(_click);
    });

    [Fact]
    public void A_no_is_taken_at_once_and_from_anybody() => With(window =>
    {
        window.Opened();
        Press(Named(window, "Don't allow"));
        Assert.Equal(new[] { Verdict.Refused }, _answers);
    });

    [Fact]
    public void It_never_takes_the_keyboard_and_stays_on_top() => With(window =>
    {
        Assert.False(window.ShowActivated);
        Assert.False(window.Focusable);
        Assert.True(window.Topmost);
        Assert.False(window.ShowInTaskbar);
        Assert.All(Find<Button>(window), button => Assert.False(button.Focusable || button.IsDefault || button.IsCancel));
    });

    [Fact]
    public void It_shows_what_will_happen_and_where_and_the_safe_choice_is_the_plain_one() => With(window =>
    {
        Assert.Equal(new[] { "Click \"Send\"", "in Mail" }, Find<TextBlock>(window).Select(line => line.Text));
        Assert.Equal(255, ((SolidColorBrush)Named(window, "Don't allow").Background).Color.A);
        Assert.Equal(0, ((SolidColorBrush)Named(window, "Allow").Background).Color.A);
        Assert.Null(window.Area);
    });
}
