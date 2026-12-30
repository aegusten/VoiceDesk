using System.Net.Http;
using System.Text;
using System.Windows.Interop;
using VoiceDesk.App;
using VoiceDesk.Claude;

namespace VoiceDesk.Tests;

/// <summary>Keeps what is drawn now, and every call in order.</summary>
internal sealed class FakeOverlay : IOverlay
{
    private readonly object _gate = new();
    private readonly List<string> _log = new();

    public IReadOnlyList<Shape> Now { get; private set; } = Array.Empty<Shape>();
    public View? On { get; private set; }

    /// <summary>Runs while a drawing is being shown, before it counts as shown.</summary>
    public Action? OnShow;

    public string[] Log
    {
        get { lock (_gate) return _log.ToArray(); }
    }

    public void Show(IReadOnlyList<Shape> shapes, View view)
    {
        OnShow?.Invoke();
        lock (_gate) _log.Add("show");
        (Now, On) = (shapes, view);
    }

    public void Clear()
    {
        lock (_gate) _log.Add("clear");
        Now = Array.Empty<Shape>();
    }
}

/// <summary>Waits that end only when the test says so.</summary>
internal sealed class HandWaits
{
    private readonly object _gate = new();
    private readonly List<(int Ms, TaskCompletionSource Done, CancellationToken Off)> _all = new();

    public Task Wait(int ms, CancellationToken off)
    {
        // What follows runs inside Pass, so nothing is left to happen later.
        var done = new TaskCompletionSource();
        lock (_gate) _all.Add((ms, done, off));
        return done.Task;
    }

    /// <summary>The lengths of the waits that are still running and still wanted.</summary>
    public int[] Open
    {
        get { lock (_gate) return _all.Where(wait => !wait.Done.Task.IsCompleted && !wait.Off.IsCancellationRequested).Select(wait => wait.Ms).ToArray(); }
    }

    /// <summary>Ends every wait of that length, also those that were called off in the meantime.</summary>
    public void Pass(int ms)
    {
        (int Ms, TaskCompletionSource Done, CancellationToken Off)[] ends;
        lock (_gate) ends = _all.Where(wait => wait.Ms == ms && !wait.Done.Task.IsCompleted).ToArray();

        // With a context of the test runner in place, what follows would move to another thread and the
        // test would look too early.
        SynchronizationContext? before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            foreach (var wait in ends) wait.Done.SetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }
}

public class DrawingTests
{
    private const string BoxAndNote = """{"shapes":[{"kind":"box","region":[100,50,300,150]},{"kind":"note","at":[310,60],"text":"Click here"}]}""";
    private const string OneArrow = """{"shapes":[{"kind":"arrow","from":[10,10],"to":[90,90],"color":"blue"}]}""";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private static readonly View Whole = new(new ScreenBox(0, 0, 2560, 1440), 1920);

    private readonly FakeBrain _brain = new();
    private readonly FakeOperator _op = new();
    private readonly FakeVoice _voice = new();
    private readonly FakeGuard _guard = new();
    private readonly FakeOverlay _overlay = new();
    private readonly HandWaits _waits = new();
    private readonly List<Note> _notes = new();
    private readonly Drawing _drawing;
    private readonly Assistant _assistant;
    private bool _speaking;

    /// <summary>Runs when a drawing asks for the screen of now: the last moment before it is shown.</summary>
    private Action? _onView;

    public DrawingTests()
    {
        _drawing = new Drawing(_overlay, () => { _onView?.Invoke(); return Whole; }, () => _speaking, _waits.Wait);
        _assistant = Build(_drawing);
    }

    private Assistant Build(Drawing? drawing) =>
        new(_brain, _op, _voice, _guard, new Options(), note => { lock (_notes) _notes.Add(note); }, drawing: drawing);

    private Task Hear(string words, bool open = false) => _assistant.HearAsync(words, open).WaitAsync(Patience);

    private static BrainCall Draw(string json = BoxAndNote) => FakeBrain.Tool("draw", json);

    private static BrainCall Wipe() => FakeBrain.Tool("clear");

    /// <summary>A command that leaves a drawing on the screen.</summary>
    private async Task Shown(string answer = "It is here.")
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Draw()));
        _brain.Turns.Enqueue(FakeBrain.Says(answer));
        await Hear("where is the save button?");
        Assert.Equal(2, _overlay.Now.Count);
    }

    // ---- The tools

    [Fact]
    public async Task A_drawing_is_shown_on_the_view_of_now_and_answered_once()
    {
        BrainCall call = Draw();
        _brain.Turns.Enqueue(FakeBrain.Does(call));
        _brain.Turns.Enqueue(FakeBrain.Says("It is here."));

        await Hear("where is the save button?");

        Assert.Equal(new Shape[] { new Box(100, 50, 300, 150, "red"), new Label(310, 60, "Click here", "red") }, _overlay.Now);
        Assert.Same(Whole, _overlay.On);
        Assert.Equal(new CallAnswer(call.Id, false, "Drawn.", null, false), Assert.Single(_brain.Got[1].Answers));
        Assert.Null(_brain.Got[1].Screen);
        Assert.Empty(_op.Done);
        Assert.Equal(new[] { "It is here." }, _voice.Said);
    }

    [Theory]
    [InlineData("{}", "shapes")]
    [InlineData("""{"shapes":[]}""", "empty")]
    [InlineData("""{"shapes":"a box"}""", "list")]
    [InlineData("""{"shapes":[{"kind":"circle"}]}""", "circle")]
    [InlineData("""{"shapes":[{"kind":"note","at":[5000,5],"text":"x"}]}""", "outside the picture")]
    public async Task A_wrong_drawing_is_refused_with_the_reason_and_the_drawing_before_it_stays(string input, string reason)
    {
        BrainCall wrong = Draw(input);
        _brain.Turns.Enqueue(FakeBrain.Does(Draw()));
        _brain.Turns.Enqueue(FakeBrain.Does(wrong));

        await Hear("where is the save button?");

        CallAnswer answer = Assert.Single(_brain.Got[2].Answers);
        Assert.Equal((wrong.Id, false, true), (answer.Id, answer.OnComputer, answer.Failed));
        Assert.StartsWith("Nothing was drawn. ", answer.Text);
        Assert.Contains(reason, answer.Text);
        Assert.Equal(2, _overlay.Now.Count);
    }

    [Fact]
    public async Task The_brain_can_wipe_its_drawing()
    {
        BrainCall wipe = Wipe();
        _brain.Turns.Enqueue(FakeBrain.Does(Draw()));
        _brain.Turns.Enqueue(FakeBrain.Does(wipe));

        await Hear("show me and take it away");

        Assert.Empty(_overlay.Now);
        Assert.Equal(new CallAnswer(wipe.Id, false, "Cleared.", null, false), Assert.Single(_brain.Got[2].Answers));
    }

    [Theory]
    [InlineData("draw")]
    [InlineData("clear")]
    public async Task Without_a_drawing_layer_the_brain_is_told_that_there_is_none(string tool)
    {
        _brain.Turns.Enqueue(FakeBrain.Does(FakeBrain.Tool(tool, BoxAndNote)));

        await Build(null).HearAsync("where is it?").WaitAsync(Patience);

        CallAnswer answer = Assert.Single(_brain.Got[1].Answers);
        Assert.True(answer.Failed);
        Assert.Contains("cannot draw", answer.Text);
    }

    // ---- Words of the open microphone

    [Fact]
    public async Task Nothing_is_drawn_before_the_screen_was_seen_and_the_refusal_brings_the_picture()
    {
        BrainCall early = Draw();
        _brain.Turns.Enqueue(FakeBrain.Does(early));
        _brain.OnAsk = (_, _) =>
        {
            if (_brain.Got.Count == 2) Assert.Empty(_overlay.Log.Where(line => line == "show"));
            return Task.CompletedTask;
        };
        _brain.Turns.Enqueue(FakeBrain.Does(Draw()));

        await Hear("where is the save button?", open: true);

        Assert.Null(_brain.Got[0].Screen);
        Assert.Equal(new CallAnswer(early.Id, false, Texts.LookFirst, null, true), Assert.Single(_brain.Got[1].Answers));
        Assert.NotNull(_brain.Got[1].Screen);
        Assert.Equal("Drawn.", Assert.Single(_brain.Got[2].Answers).Text);
        Assert.Equal(2, _overlay.Now.Count);
    }

    [Fact]
    public async Task After_a_look_the_open_microphone_may_draw()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(FakeBrain.Act("screenshot")));
        _brain.Turns.Enqueue(FakeBrain.Does(Draw()));

        await Hear("where is the save button?", open: true);

        Assert.Equal("Drawn.", Assert.Single(_brain.Got[2].Answers).Text);
        Assert.Equal(2, _overlay.Now.Count);
    }

    [Fact]
    public async Task Wiping_needs_no_look_first()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Wipe()));

        await Hear("take the arrows away", open: true);

        Assert.Equal("Cleared.", Assert.Single(_brain.Got[1].Answers).Text);
        Assert.Equal(0, _op.Looks);
    }

    [Fact]
    public async Task Talk_in_the_room_leaves_the_drawing_and_its_time_alone()
    {
        await Shown();
        _brain.Turns.Enqueue(FakeBrain.Says(Texts.NotForMe));

        await Hear("did you feed the cat", open: true);

        Assert.Equal(2, _overlay.Now.Count);
        Assert.Equal(new[] { Drawing.StaysMs }, _waits.Open);
    }

    [Fact]
    public async Task Words_of_the_open_microphone_that_were_for_VoiceDesk_wipe_the_drawing()
    {
        await Shown();
        _brain.Turns.Enqueue(FakeBrain.Says("It is nine."));

        await Hear("what time is it", open: true);

        Assert.Empty(_overlay.Now);
    }

    // ---- When it goes

    [Theory]
    [InlineData("open the editor")]
    [InlineData("scroll down")]
    [InlineData("new task")]
    public async Task A_new_command_wipes_the_drawing(string words)
    {
        await Shown();

        await Hear(words);

        Assert.Empty(_overlay.Now);
        Assert.Empty(_waits.Open);
    }

    [Fact]
    public async Task A_new_command_wipes_the_drawing_before_the_screen_is_looked_at()
    {
        await Shown();
        int drawnAtTheLook = -1;
        var watched = new WatchedOperator(_op) { BeforeLook = _ => drawnAtTheLook = _overlay.Now.Count };
        var next = new Assistant(_brain, watched, _voice, _guard, new Options(), drawing: _drawing);

        await next.HearAsync("open the editor").WaitAsync(Patience);

        Assert.Equal(0, drawnAtTheLook);
    }

    [Fact]
    public async Task Opening_a_program_wipes_the_drawing()
    {
        await Shown();
        var opens = new Assistant(_brain, _op, _voice, _guard, new Options(), openProgram: _ => "Notepad", drawing: _drawing);

        await opens.HearAsync("open notepad", open: true).WaitAsync(Patience);

        Assert.Empty(_overlay.Now);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("Стоп.")]
    public async Task The_word_stop_wipes_the_drawing(string word)
    {
        await Shown();

        await Hear(word);

        Assert.Empty(_overlay.Now);
        Assert.Empty(_waits.Open);
    }

    [Fact]
    public async Task A_stop_with_nothing_running_wipes_the_drawing()
    {
        await Shown();

        _assistant.Stop();

        Assert.Empty(_overlay.Now);
        Assert.Empty(_waits.Open);
    }

    [Fact]
    public async Task A_stop_at_the_very_moment_of_drawing_leaves_nothing_on_the_screen()
    {
        Task? stopping = null;
        _overlay.OnShow = () =>
        {
            stopping = Task.Run(_assistant.Stop);
            // Until the stop has done all it can while the drawing is under way.
            SpinWait.SpinUntil(() => _voice.Hushes > 0, Patience);
        };
        _brain.Turns.Enqueue(FakeBrain.Does(Draw()));

        await Hear("where is the save button?");
        await stopping!.WaitAsync(Patience);

        Assert.Empty(_overlay.Now);
        Assert.Empty(_waits.Open);
    }

    [Fact]
    public async Task A_stop_just_before_the_drawing_keeps_it_off_the_screen()
    {
        _onView = _assistant.Stop;
        _brain.Turns.Enqueue(FakeBrain.Does(Draw()));

        await Hear("where is the save button?");

        Assert.DoesNotContain("show", _overlay.Log);
        Assert.Contains(new Note(NoteKind.Stopped, "Stopped."), _notes);
    }

    [Fact]
    public async Task A_drawing_layer_that_fails_does_not_keep_a_stop_from_letting_go_and_hushing()
    {
        var broken = new Assistant(_brain, _op, _voice, _guard, new Options(), drawing: new Drawing(new BrokenOverlay(), () => Whole));
        _brain.Turns.Enqueue(FakeBrain.Does(Draw()));
        await broken.HearAsync("where is it?").WaitAsync(Patience);
        int letGoes = _op.LetGoes, hushes = _voice.Hushes;

        Record.Exception(broken.Stop);

        Assert.Equal((letGoes + 1, hushes + 1), (_op.LetGoes, _voice.Hushes));
    }

    private sealed class BrokenOverlay : IOverlay
    {
        public void Show(IReadOnlyList<Shape> shapes, View view) { }
        public void Clear() => throw new InvalidOperationException("The layer is broken.");
    }

    // ---- The word clear

    [Theory]
    [InlineData("clear")]
    [InlineData("Clear the screen.")]
    [InlineData("Убери.")]
    [InlineData("убери рисунок")]
    public async Task The_word_clear_wipes_the_drawing_without_the_brain_and_without_a_voice(string words)
    {
        await Shown();
        int asked = _brain.Got.Count, spoken = _voice.Said.Count;

        await Hear(words);

        Assert.Empty(_overlay.Now);
        Assert.Empty(_waits.Open);
        Assert.Equal((asked, spoken), (_brain.Got.Count, _voice.Said.Count));
        Assert.Contains(new Note(NoteKind.Said, "Cleared."), _notes);
    }

    [Fact]
    public async Task The_word_clear_from_the_open_microphone_wipes_the_drawing_too()
    {
        await Shown();
        int asked = _brain.Got.Count;

        await Hear("убери", open: true);

        Assert.Empty(_overlay.Now);
        Assert.Equal(asked, _brain.Got.Count);
    }

    [Fact]
    public async Task Clear_still_means_the_drawing_when_the_talk_key_has_wiped_it_already()
    {
        await Shown();
        int asked = _brain.Got.Count;

        // Pressing the Talk key to say it is a stop.
        _assistant.Stop();
        await Hear("clear");

        Assert.Equal(asked, _brain.Got.Count);
    }

    [Fact]
    public async Task Clear_goes_to_the_brain_when_the_last_command_drew_nothing()
    {
        await Shown();
        await Hear("open the editor");
        int asked = _brain.Got.Count;

        await Hear("clear");

        Assert.Equal(asked + 1, _brain.Got.Count);
    }

    [Fact]
    public async Task Clear_goes_to_the_brain_when_the_drawing_has_left_by_itself()
    {
        await Shown();
        _waits.Pass(Drawing.StaysMs);
        int asked = _brain.Got.Count;

        await Hear("убери это");

        Assert.Equal(asked + 1, _brain.Got.Count);
    }

    [Fact]
    public async Task Clear_after_a_question_is_its_answer_and_the_drawing_goes_all_the_same()
    {
        await Shown("Shall I remove this one?");
        int asked = _brain.Got.Count;

        await Hear("убери");

        Assert.Equal(asked + 1, _brain.Got.Count);
        Assert.Equal("убери", _brain.Got[^1].Words);
        Assert.Empty(_overlay.Now);
    }

    // ---- By itself

    [Fact]
    public async Task The_drawing_goes_by_itself_only_after_the_answer_was_spoken_and_a_while_has_passed()
    {
        _speaking = true;
        await Shown();
        int step = Assert.Single(_waits.Open);
        Assert.NotEqual(Drawing.StaysMs, step);

        _waits.Pass(step);
        Assert.Equal(new[] { step }, _waits.Open);

        _speaking = false;
        _waits.Pass(step);
        Assert.Equal(new[] { Drawing.StaysMs }, _waits.Open);
        Assert.Equal(2, _overlay.Now.Count);

        _waits.Pass(Drawing.StaysMs);
        Assert.Empty(_overlay.Now);
    }

    [Fact]
    public async Task The_time_of_a_drawing_does_not_run_while_its_command_does()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Draw()));
        int[]? open = null;
        _brain.OnAsk = (_, _) =>
        {
            open = _waits.Open;
            return Task.CompletedTask;
        };

        await Hear("where is the save button?");

        Assert.Empty(open!);
        Assert.Equal(new[] { Drawing.StaysMs }, _waits.Open);
    }

    [Fact]
    public void A_new_drawing_calls_off_the_time_of_the_one_before_it()
    {
        _drawing.Draw(Json.In(BoxAndNote), default);
        _drawing.LeaveLater();
        _drawing.Draw(Json.In(OneArrow), default);

        _waits.Pass(Drawing.StaysMs);

        Assert.Single(_overlay.Now);
        Assert.Empty(_waits.Open);
    }

    [Fact]
    public async Task The_time_of_an_old_drawing_does_not_wipe_a_new_one()
    {
        await Shown();
        _brain.Turns.Enqueue(FakeBrain.Does(Draw(OneArrow)));
        _brain.OnAsk = (_, _) =>
        {
            // The time of the first one ends while the second is already on the screen.
            if (_overlay.Now.Count == 1) _waits.Pass(Drawing.StaysMs);
            return Task.CompletedTask;
        };

        await Hear("and where is the print button?");

        Assert.Equal(new Shape[] { new Arrow(10, 10, 90, 90, "blue") }, _overlay.Now);
        Assert.Equal(new[] { Drawing.StaysMs }, _waits.Open);
    }
}

/// <summary>
/// The whole way of a drawing with the real parts: a call over HTTP to the real server, the real brain
/// and assistant, and the real layer on the screen. Only the child is a stand-in, so no model is asked.
/// </summary>
[Collection("Desktop")]
[Trait("Category", "Desktop")]
public class DrawingDesktopTests
{
    [Fact]
    public void A_draw_call_of_the_child_appears_on_the_screen_and_the_word_clear_takes_it_off()
    {
        // A corner of the screen, so the test covers little of what the person is doing.
        var corner = new View(new ScreenBox(40, 40, 400, 300), 1920);

        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();
            overlay.Start();
            var launcher = new FakeLauncher();
            var desk = new DeskMcp();
            var brain = new CodeBrain(new CodeOptions { Exe = @"C:\Tools\claude.exe" }, new FakeHost(), launcher, desk);
            var voice = new FakeVoice();
            var assistant = new Assistant(brain, new FakeOperator(), voice, new FakeGuard(), new Options(), drawing: new Drawing(overlay, () => corner));
            try
            {
                Task command = Task.Run(() => assistant.HearAsync("where is the save button?"));
                Until(() => launcher.Children.Count == 1 && launcher.Last.Messages.Count == 1, "the words at the child");
                launcher.Last.Says(Lines.Init());
                launcher.Last.Says(Lines.ToolUse("toolu_1", "draw"));

                Task<string> answer = Task.Run(() => Post(desk, """{"shapes":[{"kind":"box","region":[100,50,300,150]},{"kind":"arrow","from":[350,250],"to":[310,160]},{"kind":"note","at":[20,200],"text":"Click here"}]}"""));
                Until(() => answer.IsCompleted, "the answer to the draw call");
                Assert.Contains("Drawn.", answer.Result);
                launcher.Last.Says(Lines.Done("It is in the box."));
                Until(() => command.IsCompleted, "the end of the command");

                Until(() => overlay.IsVisible, "the drawing");
                IntPtr handle = new WindowInteropHelper(overlay).Handle;
                Assert.Equal(corner.Screen, WindowNative.Place(handle));
                Assert.Equal(4, overlay.Marks.Count);
                Assert.True(WindowNative.IsLeftOutOfScreenPictures(handle));
                Assert.NotEqual(handle, WindowNative.GetForegroundWindow());
                Assert.Equal(new[] { "It is in the box." }, voice.Said);

                Task clear = Task.Run(() => assistant.HearAsync("clear"));
                Until(() => clear.IsCompleted && !overlay.IsVisible, "the empty screen");
                Assert.Empty(overlay.Marks);
                Assert.Single(launcher.Last.Messages);
            }
            finally
            {
                overlay.Close();
                Task.Run(async () => await brain.DisposeAsync()).Wait(TimeSpan.FromSeconds(10));
            }
        });
    }

    private static async Task<string> Post(DeskMcp desk, string shapes)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, desk.Url);
        request.Headers.Add("Authorization", "Bearer " + desk.Token);
        request.Content = new StringContent(
            $$"""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"draw","arguments":{{shapes}},"_meta":{"claudecode/toolUseId":"toolu_1"} } }""", Encoding.UTF8, "application/json");
        using HttpResponseMessage reply = await client.SendAsync(request);
        return await reply.Content.ReadAsStringAsync();
    }

    /// <summary>Keeps the thread of the layer at work until the thing has happened.</summary>
    private static void Until(Func<bool> done, string what)
    {
        DateTime giveUp = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            if (DateTime.UtcNow > giveUp) throw new TimeoutException($"Waited 10 seconds for {what}.");
            Sta.Pump();
            Thread.Sleep(20);
        }
    }
}
