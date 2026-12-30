using System.Windows;
using System.Windows.Threading;
using VoiceDesk.App;
using VoiceDesk.Core.Win;
using Xunit.Abstractions;

namespace VoiceDesk.Tests;

/// <summary>
/// The name reader and the question on the real desktop. They show windows and move the real mouse,
/// so they run only when their category is asked for.
/// </summary>
[Collection("Desktop")]
[Trait("Category", "Desktop")]
public class ApprovalLiveTests(ITestOutputHelper log)
{
    /// <summary>
    /// The whole way with the real mouse: the menu of something, its Delete, the question and a click
    /// on Allow. The click is made by our hands and passed off as the person's, since no person is here.
    /// </summary>
    [Theory]
    [InlineData("list")]
    [InlineData("double")]
    public void Delete_in_a_context_menu_can_be_allowed(string box) => Sta.Run(() =>
    {
        DesktopNative.SeeRealPixels();
        using TargetApp app = TargetApp.Start();
        using var watch = new InputWatch(); // not started: nobody is watched here
        Dispatcher windows = Dispatcher.CurrentDispatcher;
        var hands = new WinHands();
        var screen = new WinScreen();
        var names = new WinNames();
        var options = new Options();
        View view = new(screen.Bounds, options.LongestSide);
        var asked = new List<string>();

        IQuestionView Make(Question question)
        {
            asked.Add(question.What);
            (int X, int Y) allow = default;
            var window = new ApprovalWindow(question,
                () => new OwnClick(allow.X, allow.Y, allow.X, allow.Y, InputWatch.NowMs(), InputWatch.NowMs()), () => new Rect(1300, 500, 100, 40));
            Task.Run(async () =>
            {
                await Task.Delay(ApprovalRules.DeafMs + 500);
                ScreenBox at = windows.Invoke(() => window.AllowBox()!.Value);
                allow = (at.X + at.Width / 2, at.Y + at.Height / 2);
                hands.Move(allow.X, allow.Y, 60, CancellationToken.None);
                hands.Click(MouseButton.Left, 1);
            });
            return window;
        }

        var op = new AskFirst(new Operator(screen, hands, options), names,
            new Approver(watch, work => windows.InvokeAsync(work).Task, Make), () => view, hands.Where);

        ActionResult At(string action, int x, int y)
        {
            (int px, int py) = view.ToPicture(x, y);
            return op.Do(action, Json.In($$"""{"coordinate": [{{px}}, {{py}}]}"""), CancellationToken.None);
        }

        ActionResult Choose()
        {
            ScreenBox place = app.State().Box(box);
            (int x, int y) = box == "double" ? app.State().Middle(box) : (place.X + 40, place.Y + 30);
            Assert.False(At("right_click", x, y).Failed);
            Thread.Sleep(400);
            for (int down = 4; down < 160; down += 8)
                if (names.At(x + 20, y + down) is { Name: "Delete" }) return At("left_click", x + 20, y + down);
            throw new InvalidOperationException("The menu showed no Delete.");
        }

        Task work = Task.Run(() =>
        {
            ActionResult first = Choose();
            log.WriteLine($"{box}: {(first.Failed ? first.Text : "the menu stayed open")}");
            if (first.Failed)
            {
                Assert.Equal(AskFirst.MenuClosed, first.Text);
                ActionResult second = Choose();
                Assert.False(second.Failed, second.Text);
            }
            app.WaitFor(state => state.LastKeys == "menu delete", "the item to be chosen");
            log.WriteLine(Assert.Single(asked));
        });
        while (!work.IsCompleted) Wait(50);
        work.GetAwaiter().GetResult();
    });

    [Fact]
    public void The_name_of_a_real_button_and_its_window_are_read()
    {
        DesktopNative.SeeRealPixels();
        using TargetApp app = TargetApp.Start();
        (int x, int y) = app.State().Middle("seven");
        var names = new WinNames();
        names.Wake();
        ScreenPart part = names.At(x, y);
        if (!part.Read) part = names.At(x, y);
        Assert.Equal((true, PartKind.Button, TargetApp.Title), (part.Read, part.Kind, part.Window));
        Assert.Contains("Seven", part.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_click_a_program_made_on_Allow_does_not_allow(bool marked) => Sta.Run(() =>
    {
        DesktopNative.SeeRealPixels();
        using var watch = new InputWatch();
        watch.Start();
        var answers = new List<Verdict>();
        var window = new ApprovalWindow(new Question("Click \"Send\"", "a test"), watch.TakeClick, () => new Rect(600, 600, 100, 40));
        window.Answered += answers.Add;
        IntPtr front = WindowNative.GetForegroundWindow();
        try
        {
            window.Open();
            Wait(ApprovalRules.DeafMs + 300);
            Assert.True(window.LeftOutOfScreenPictures);
            Assert.Equal(front, WindowNative.GetForegroundWindow());

            ScreenBox allow = window.AllowBox()!.Value;
            if (!marked) WinHands.Mark = UIntPtr.Zero;
            var hands = new WinHands();
            hands.Move(allow.X + allow.Width / 2, allow.Y + allow.Height / 2, 60, CancellationToken.None);
            hands.Click(MouseButton.Left, 1);
            Wait(300);
            Assert.Empty(answers);
            Assert.Equal(front, WindowNative.GetForegroundWindow());
        }
        finally
        {
            WinHands.Mark = WinHands.OwnMark;
            window.Close();
        }
    });

    /// <summary>Lets the window work for that long.</summary>
    private static void Wait(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
