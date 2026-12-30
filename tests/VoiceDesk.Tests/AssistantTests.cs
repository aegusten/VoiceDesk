using System.Text.Json;

namespace VoiceDesk.Tests;

public class AssistantTests
{
    /// <summary>No wait in a test is longer than this. A hang fails the test instead.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly FakeBrain _brain = new();
    private readonly FakeOperator _op = new();
    private readonly FakeVoice _voice = new();
    private readonly FakeGuard _guard = new();
    private readonly Options _options = new();
    private readonly List<Note> _notes = new();
    private readonly Assistant _assistant;

    /// <summary>The time the assistant is told. A test moves it by hand.</summary>
    private DateTime _clock = new(2026, 12, 27, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>Runs on every note, so a test can step in at an exact moment.</summary>
    private Action<Note>? _onNote;

    public AssistantTests()
    {
        _assistant = Build();
    }

    private Assistant Build(IBrain? brain = null, IOperator? op = null, IVoice? voice = null, IGuard? guard = null) =>
        new(brain ?? _brain, op ?? _op, voice ?? _voice, guard ?? _guard, _options, Tell, () => _clock);

    private void Tell(Note note)
    {
        lock (_notes) _notes.Add(note);
        _onNote?.Invoke(note);
    }

    private Note[] Notes
    {
        get { lock (_notes) return _notes.ToArray(); }
    }

    private static async Task Within(Task task, string what)
    {
        if (await Task.WhenAny(task, Task.Delay(Patience)) != task)
            Assert.Fail($"Still not done after {Patience.TotalSeconds:0} seconds: {what}.");
        await task;
    }

    private Task Hear(string words) => Hear(_assistant, words);

    private static Task Hear(Assistant assistant, string words) => Within(assistant.HearAsync(words), $"the command '{words}'");

    private static BrainCall Act(string name, string json = "{}") => FakeBrain.Act(name, json);

    private static BrainCall Say(string text) => FakeBrain.Tool("say", JsonSerializer.Serialize(new { text }));

    private static CallAnswer Ok(BrainCall call, string text = "OK") => new(call.Id, call.OnComputer, text, null, false);

    private static CallAnswer Failed(BrainCall call, string why) => new(call.Id, call.OnComputer, why, null, true);

    /// <summary>The answers without their pictures, so they compare by id, kind of tool, text and failure.</summary>
    private static CallAnswer[] Bare(IEnumerable<CallAnswer> answers) => answers.Select(a => a with { Picture = null }).ToArray();

    /// <summary>Every call has exactly one answer, in the same order and for the same kind of tool.</summary>
    private static void AssertAllAnswered(IEnumerable<BrainCall> calls, IEnumerable<CallAnswer> answers) =>
        Assert.Equal(calls.Select(c => (c.Id, c.OnComputer)), answers.Select(a => (a.Id, a.OnComputer)));

    // ---- One plain command

    [Fact]
    public async Task The_words_are_told_first_as_heard()
    {
        await Hear("open notepad");

        Assert.Equal(new Note(NoteKind.Heard, "open notepad"), Notes[0]);
    }

    [Fact]
    public async Task The_brain_gets_the_words_and_a_picture_of_the_screen()
    {
        await Hear("open notepad");

        BrainInput first = Assert.Single(_brain.Got);
        Assert.Empty(first.Answers);
        Assert.Equal("open notepad", first.Words);
        Assert.NotNull(first.Screen);
        Assert.Equal(1, _op.Looks);
    }

    [Fact]
    public async Task The_last_words_of_the_brain_are_shown_and_spoken()
    {
        _brain.Turns.Enqueue(FakeBrain.Says("It is nine o'clock."));

        await Hear("what time is it");

        Assert.Contains(new Note(NoteKind.Said, "It is nine o'clock."), Notes);
        Assert.Equal(new[] { "It is nine o'clock." }, _voice.Said);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task An_empty_answer_is_shown_but_not_spoken(string nothing)
    {
        _brain.Turns.Enqueue(FakeBrain.Says(nothing));

        await Hear("open notepad");

        Assert.Contains(new Note(NoteKind.Said, nothing), Notes);
        Assert.Empty(_voice.Said);
    }

    [Fact]
    public async Task A_command_is_busy_while_it_runs_and_ends_idle()
    {
        bool busyWhileThinking = false;
        bool? busyAtIdle = null;
        _brain.OnAsk = (_, _) =>
        {
            busyWhileThinking = _assistant.Busy;
            return Task.CompletedTask;
        };
        _onNote = note =>
        {
            if (note.Kind == NoteKind.Idle) busyAtIdle = _assistant.Busy;
        };

        Assert.False(_assistant.Busy);
        await Hear("open notepad");

        Assert.True(busyWhileThinking, "not busy while the brain was thinking");
        Assert.False(busyAtIdle, "still busy when the idle note came");
        Assert.False(_assistant.Busy);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
    }

    [Fact]
    public async Task The_caller_is_free_while_the_screen_is_looked_at()
    {
        using var callerIsBack = new ManualResetEventSlim();
        bool free = false;
        var eyes = new WatchedOperator(_op) { BeforeLook = _ => free = callerIsBack.Wait(Patience) };
        Assistant assistant = Build(op: eyes);

        Task run = assistant.HearAsync("open notepad");
        callerIsBack.Set();
        await Within(run, "the command");

        Assert.True(free, "HearAsync kept its caller waiting while the screen was looked at");
    }

    // ---- A turn with calls

    [Fact]
    public async Task Say_is_spoken_shown_and_answered_OK()
    {
        BrainCall say = Say("Opening Notepad");
        _brain.Turns.Enqueue(FakeBrain.Does(say));

        await Hear("open notepad");

        Assert.Equal("Opening Notepad", _voice.Said[0]);
        Assert.Contains(new Note(NoteKind.Doing, "Opening Notepad"), Notes);
        Assert.Equal(new[] { Ok(say) }, _brain.Got[1].Answers);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"text":""}""")]
    [InlineData("""{"text":"   "}""")]
    [InlineData("""{"text":5}""")]
    [InlineData("""{"text":null}""")]
    [InlineData("""{"words":"Opening Notepad"}""")]
    public async Task A_say_without_words_fails_and_stops_its_group(string input)
    {
        BrainCall say = FakeBrain.Tool("say", input);
        BrainCall click = Act("left_click");
        _brain.Turns.Enqueue(FakeBrain.Does(say, click));

        await Hear("open notepad");

        Assert.Equal(new[] { Failed(say, "The say tool needs a text."), Failed(click, Texts.Halted) }, Bare(_brain.Got[1].Answers));
        Assert.Empty(_op.Done);
        Assert.Equal(new[] { "Done." }, _voice.Said);
    }

    [Fact]
    public async Task An_unknown_tool_of_our_own_fails_by_its_name()
    {
        BrainCall draw = FakeBrain.Tool("draw_arrow");
        _brain.Turns.Enqueue(FakeBrain.Does(draw));

        await Hear("show me where");

        Assert.Equal(new[] { Failed(draw, "Unknown tool: draw_arrow") }, _brain.Got[1].Answers);
    }

    [Fact]
    public async Task A_computer_action_goes_to_the_operator_with_its_input()
    {
        BrainCall click = Act("left_click", """{"coordinate":[10,20]}""");
        _brain.Turns.Enqueue(FakeBrain.Does(click));
        IReadOnlyDictionary<string, JsonElement>? given = null;
        _op.Answer = (_, input) =>
        {
            given = input;
            return ActionResult.Ok("Clicked.");
        };

        await Hear("click the button");

        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.Same(click.Input, given);
        Assert.Equal(new[] { Ok(click, "Clicked.") }, Bare(_brain.Got[1].Answers));
    }

    [Fact]
    public async Task The_answer_carries_the_text_the_picture_and_the_failure_of_the_result()
    {
        var seen = new Picture(new byte[] { 77 }, "image/jpeg", 1920, 1080);
        BrainCall shot = Act("screenshot");
        BrainCall key = Act("key", """{"text":"nope"}""");
        _brain.Turns.Enqueue(FakeBrain.Does(shot, key));
        _op.Answer = (action, _) => action == "screenshot" ? ActionResult.Seen(seen) : ActionResult.Fail("Unknown key name: nope.");

        await Hear("take a look");

        IReadOnlyList<CallAnswer> answers = _brain.Got[1].Answers;
        Assert.Equal(new CallAnswer(shot.Id, true, "", seen, false), answers[0]);
        Assert.Equal(new CallAnswer(key.Id, true, "Unknown key name: nope.", null, true), answers[1]);
    }

    [Fact]
    public async Task After_a_failed_action_the_rest_of_the_group_is_not_carried_out()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        BrainCall say = Say("Typing the name");
        BrainCall key = Act("key");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type, say, key));
        _op.Answer = (action, _) => action == "left_click" ? ActionResult.Fail("Nothing to click there.") : ActionResult.Ok();

        await Hear("fill in the name");

        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.DoesNotContain("Typing the name", _voice.Said);
        Assert.Equal(
            new[] { Failed(click, "Nothing to click there."), Failed(type, Texts.Halted), Failed(say, Texts.Halted), Failed(key, Texts.Halted) },
            Bare(_brain.Got[1].Answers));
    }

    [Fact]
    public async Task After_a_failed_tool_of_our_own_the_rest_of_the_group_is_not_carried_out()
    {
        BrainCall draw = FakeBrain.Tool("draw_arrow");
        BrainCall click = Act("left_click");
        BrainCall say = Say("Clicking Save");
        _brain.Turns.Enqueue(FakeBrain.Does(draw, click, say));

        await Hear("save it");

        Assert.Empty(_op.Done);
        Assert.DoesNotContain("Clicking Save", _voice.Said);
        Assert.Equal(
            new[] { Failed(draw, "Unknown tool: draw_arrow"), Failed(click, Texts.Halted), Failed(say, Texts.Halted) },
            Bare(_brain.Got[1].Answers));
    }

    [Fact]
    public async Task A_failure_stops_only_its_own_group()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Act("type")));
        _brain.Turns.Enqueue(FakeBrain.Does(Act("key")));
        _op.Answer = (action, _) => action == "left_click" ? ActionResult.Fail("Nothing to click there.") : ActionResult.Ok();

        await Hear("fill in the name");

        Assert.Equal(new[] { "left_click", "key" }, _op.Done);
    }

    [Fact]
    public async Task Every_call_of_a_long_group_gets_exactly_one_answer_in_the_same_order()
    {
        BrainCall[] calls = Enumerable.Range(0, 60)
            .Select(i => i % 3 == 0 ? Say($"Step {i}") : Act(i % 3 == 1 ? "left_click" : "type"))
            .ToArray();
        _brain.Turns.Enqueue(FakeBrain.Does(calls));

        await Hear("do a lot");

        AssertAllAnswered(calls, _brain.Got[1].Answers);
        Assert.All(_brain.Got[1].Answers, answer => Assert.False(answer.Failed));
        Assert.Equal(40, _op.Done.Count);
    }

    [Fact]
    public async Task The_answers_go_back_without_words_and_the_next_turn_is_handled_the_same_way()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        _brain.Turns.Enqueue(FakeBrain.Does(click));
        _brain.Turns.Enqueue(FakeBrain.Does(type));
        _brain.Turns.Enqueue(FakeBrain.Says("The note is written."));

        await Hear("write a note");

        Assert.Equal(new[] { "left_click", "type" }, _op.Done);
        Assert.Equal(new[] { "write a note", null, null }, _brain.Got.Select(input => input.Words));
        Assert.Equal(new[] { Ok(click) }, Bare(_brain.Got[1].Answers));
        Assert.Equal(new[] { Ok(type) }, Bare(_brain.Got[2].Answers));
        Assert.Equal(new[] { "The note is written." }, _voice.Said);
    }

    [Fact]
    public async Task Text_next_to_calls_is_shown_but_not_spoken()
    {
        _brain.Turns.Enqueue(new BrainTurn("I look for the Save button.", new[] { Act("left_click") }, false, BrainUse.None));

        await Hear("save it");

        Assert.Contains(new Note(NoteKind.Doing, "I look for the Save button."), Notes);
        Assert.Equal(new[] { "Done." }, _voice.Said);
    }

    [Fact]
    public async Task The_guard_is_armed_before_each_group_so_that_older_activity_does_not_count()
    {
        // The person has just let go of the Talk key.
        _guard.PersonActive = true;
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click")));
        _brain.Turns.Enqueue(FakeBrain.Does(Act("type")));

        await Hear("write a note");

        Assert.Equal(2, _guard.Arms);
        Assert.Equal(new[] { "left_click", "type" }, _op.Done);
    }

    // ---- The fresh picture after a group. FakeOperator numbers its looks: the first byte of a picture is that number.

    [Fact]
    public async Task A_fresh_picture_goes_back_inside_the_last_computer_answer()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Act("type")));

        await Hear("write a note");

        BrainInput back = _brain.Got[1];
        Assert.Equal(2, _op.Looks);
        Assert.Null(back.Answers[0].Picture);
        Assert.Equal(2, back.Answers[1].Picture!.Bytes[0]);
        Assert.Null(back.Screen);
    }

    [Fact]
    public async Task The_fresh_picture_goes_into_the_last_computer_answer_also_when_a_say_comes_after_it()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Say("Clicked Save")));

        await Hear("save it");

        BrainInput back = _brain.Got[1];
        Assert.Equal(2, back.Answers[0].Picture!.Bytes[0]);
        Assert.Null(back.Answers[1].Picture);
        Assert.Null(back.Screen);
    }

    [Fact]
    public async Task After_a_failed_action_the_fresh_picture_goes_next_to_the_answers()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Act("type")));
        _op.Answer = (action, _) => action == "left_click" ? ActionResult.Fail("Nothing to click there.") : ActionResult.Ok();

        await Hear("write a note");

        BrainInput back = _brain.Got[1];
        Assert.All(back.Answers, answer => Assert.Null(answer.Picture));
        Assert.Equal(2, back.Screen!.Bytes[0]);
    }

    [Fact]
    public async Task A_picture_the_brain_took_itself_is_not_taken_a_second_time()
    {
        var own = new Picture(new byte[] { 77 }, "image/jpeg", 1920, 1080);
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Act("screenshot")));
        _op.Answer = (action, _) => action == "screenshot" ? ActionResult.Seen(own) : ActionResult.Ok();

        await Hear("click and look");

        BrainInput back = _brain.Got[1];
        Assert.Equal(1, _op.Looks);
        Assert.Null(back.Answers[0].Picture);
        Assert.Same(own, back.Answers[1].Picture);
        Assert.Null(back.Screen);
    }

    [Fact]
    public async Task A_screen_that_changed_after_the_brains_own_picture_is_shown_again()
    {
        var own = new Picture(new byte[] { 77 }, "image/jpeg", 1920, 1080);
        _brain.Turns.Enqueue(FakeBrain.Does(Act("screenshot")));
        _op.Answer = (_, _) =>
        {
            // Something still moved on the screen after the picture was taken.
            _op.Changed = true;
            return ActionResult.Seen(own);
        };

        await Hear("take a look");

        BrainInput back = _brain.Got[1];
        Assert.Same(own, back.Answers[0].Picture);
        Assert.Equal(2, back.Screen!.Bytes[0]);
    }

    [Fact]
    public async Task A_group_without_computer_actions_gets_no_picture()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Say("One moment")));

        await Hear("wait a second");

        BrainInput back = _brain.Got[1];
        Assert.Equal(1, _op.Looks);
        Assert.Null(back.Answers[0].Picture);
        Assert.Null(back.Screen);
    }

    // ---- The person takes over

    [Fact]
    public async Task When_the_person_takes_over_during_an_action_the_later_calls_are_dropped()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        BrainCall say = Say("Typing the name");
        BrainCall key = Act("key");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type, say, key));
        _options.QuietMs = 700;
        _op.Before = action =>
        {
            if (action == "left_click") _guard.PersonActive = true;
        };

        await Hear("fill in the name");

        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.DoesNotContain("Typing the name", _voice.Said);
        Assert.Equal(
            new[] { Ok(click), Failed(type, Texts.TookOver), Failed(say, Texts.TookOver), Failed(key, Texts.TookOver) },
            Bare(_brain.Got[1].Answers));
        Assert.Equal(1, _op.LetGoes);
        Assert.Single(Notes, note => note.Kind == NoteKind.Paused);
        Assert.Equal(new[] { 700 }, _guard.Waits);
    }

    [Fact]
    public async Task When_the_person_takes_over_between_two_actions_the_next_one_is_not_started()
    {
        BrainCall click = Act("left_click");
        BrainCall say = Say("Typing the name");
        BrainCall type = Act("type");
        _brain.Turns.Enqueue(FakeBrain.Does(click, say, type));
        _onNote = note =>
        {
            if (note == new Note(NoteKind.Doing, "Typing the name")) _guard.PersonActive = true;
        };

        await Hear("fill in the name");

        // What was done before the person moved stays as it was.
        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.Equal(new[] { Ok(click), Ok(say), Failed(type, Texts.TookOver) }, Bare(_brain.Got[1].Answers));
        Assert.Equal(1, _op.LetGoes);
        Assert.Single(Notes, note => note.Kind == NoteKind.Paused);
        Assert.Equal(new[] { _options.QuietMs }, _guard.Waits);
    }

    [Fact]
    public async Task A_take_over_during_the_last_action_still_waits_for_the_person()
    {
        BrainCall click = Act("left_click");
        _brain.Turns.Enqueue(FakeBrain.Does(click));
        _op.Before = _ => _guard.PersonActive = true;

        await Hear("click the button");

        Assert.Equal(new[] { Ok(click) }, Bare(_brain.Got[1].Answers));
        Assert.Equal(1, _op.LetGoes);
        Assert.Single(Notes, note => note.Kind == NoteKind.Paused);
        Assert.Equal(new[] { _options.QuietMs }, _guard.Waits);
    }

    [Fact]
    public async Task Keys_are_let_go_and_the_pause_is_told_before_the_wait_and_the_look_comes_after_it()
    {
        var guard = new WatchedGuard();
        Assistant assistant = Build(guard: guard);
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Act("type")));
        _op.Before = _ => guard.PersonActive = true;
        (int LetGoes, bool Paused, int Looks) atWait = default;
        guard.OnWait = (_, _) =>
        {
            atWait = (_op.LetGoes, Notes.Any(note => note.Kind == NoteKind.Paused), _op.Looks);
            return Task.CompletedTask;
        };

        await Hear(assistant, "fill in the name");

        Assert.Equal((1, true, 1), atWait);
        Assert.Equal(2, _op.Looks);
    }

    [Fact]
    public async Task After_a_take_over_the_brain_gets_a_fresh_picture_even_right_after_its_own()
    {
        var own = new Picture(new byte[] { 77 }, "image/jpeg", 1920, 1080);
        _brain.Turns.Enqueue(FakeBrain.Does(Act("screenshot")));
        _op.Answer = (_, _) => ActionResult.Seen(own);
        _op.Before = _ => _guard.PersonActive = true;

        await Hear("take a look");

        // The person may have changed the screen, so the brain's own picture is old.
        BrainInput back = _brain.Got[1];
        Assert.Same(own, back.Answers[0].Picture);
        Assert.Equal(2, back.Screen!.Bytes[0]);
    }

    [Fact]
    public async Task A_take_over_counts_more_than_a_failed_action()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type));
        _op.Before = _ => _guard.PersonActive = true;
        _op.Answer = (_, _) => ActionResult.Fail("Nothing to click there.");

        await Hear("fill in the name");

        Assert.Equal(new[] { Failed(click, "Nothing to click there."), Failed(type, Texts.TookOver) }, Bare(_brain.Got[1].Answers));
        Assert.Single(Notes, note => note.Kind == NoteKind.Paused);
    }

    [Fact]
    public async Task Once_the_person_is_still_the_work_goes_on()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click")));
        _brain.Turns.Enqueue(FakeBrain.Does(Act("type")));
        _op.Before = action =>
        {
            if (action == "left_click") _guard.PersonActive = true;
        };

        await Hear("fill in the name");

        Assert.Equal(new[] { "left_click", "type" }, _op.Done);
        Assert.Equal(new[] { "Done." }, _voice.Said);
    }

    // ---- Windows the person keeps private

    private const string NoPicture = "No screen picture: a window the person keeps private is open.";

    [Fact]
    public async Task While_a_private_window_is_open_nothing_is_looked_at_and_the_brain_is_not_asked()
    {
        _guard.Private = "Payroll";

        await Hear("open the invoice");

        const string why = "I can't look at the screen while Payroll is open. Close or minimize it and ask again.";
        Assert.Equal(0, _op.Looks);
        Assert.Empty(_brain.Got);
        Assert.Contains(new Note(NoteKind.Problem, why), Notes);
        Assert.Equal(new[] { why }, _voice.Said);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
    }

    [Theory]
    [InlineData("screenshot")]
    [InlineData("zoom")]
    public async Task A_picture_the_brain_asks_for_is_refused_while_a_private_window_is_open(string look)
    {
        BrainCall click = Act("left_click");
        BrainCall picture = Act(look);
        BrainCall type = Act("type");
        _brain.Turns.Enqueue(FakeBrain.Does(click, picture, type));
        _op.Before = action =>
        {
            // This click opens the private window.
            if (action == "left_click") _guard.Private = "Bank";
        };

        await Hear("open the report");

        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.Equal(new[] { Ok(click), Failed(picture, NoPicture), Failed(type, Texts.Halted) }, Bare(_brain.Got[1].Answers));
    }

    [Fact]
    public async Task Actions_that_take_no_picture_still_run_while_a_private_window_is_open()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Act("key")));
        _op.Before = _ => _guard.Private = "Bank";

        await Hear("open the report and close it");

        Assert.Equal(new[] { "left_click", "key" }, _op.Done);
    }

    [Fact]
    public async Task No_fresh_picture_is_taken_while_a_private_window_is_open()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click")));
        _op.Before = _ => _guard.Private = "Bank";

        await Hear("open the report");

        BrainInput back = _brain.Got[1];
        Assert.Equal(1, _op.Looks);
        Assert.Null(back.Answers[0].Picture);
        Assert.Null(back.Screen);
    }

    [Fact]
    public async Task Once_the_private_window_is_closed_pictures_are_taken_again()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click")));
        _brain.Turns.Enqueue(FakeBrain.Does(Act("key")));
        _op.Before = action => _guard.Private = action == "left_click" ? "Bank" : null;

        await Hear("open the report and close it");

        Assert.Null(_brain.Got[1].Answers[0].Picture);
        Assert.Equal(2, _brain.Got[2].Answers[0].Picture!.Bytes[0]);
    }

    // ---- Stop

    [Fact]
    public async Task Stop_ends_the_command_at_once()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Act("type"), Act("key")));
        _op.Before = action =>
        {
            if (action == "type") _assistant.Stop();
        };

        await Hear("write hello");

        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.Single(_brain.Got);
        Assert.Empty(_voice.Said);
        Assert.True(_op.LetGoes >= 1, "the keys and buttons were not let go");
        Assert.True(_voice.Hushes >= 1, "the voice was not hushed");
        Assert.Single(Notes, note => note.Kind == NoteKind.Stopped);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
        Assert.False(_assistant.Busy);
    }

    [Fact]
    public async Task The_answers_of_a_stopped_group_go_out_first_with_the_next_command()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        BrainCall say = Say("Typed it");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type, say));
        _op.Before = action =>
        {
            if (action == "type") _assistant.Stop();
        };

        await Hear("write hello");
        await Hear("go on");
        await Hear("thanks");

        BrainInput next = _brain.Got[1];
        Assert.Equal(new[] { Ok(click), Failed(type, Texts.StoppedByPerson), Failed(say, Texts.StoppedByPerson) }, next.Answers);
        Assert.Equal("go on", next.Words);
        Assert.Equal(2, next.Screen!.Bytes[0]);

        // Once the brain has them, they are not sent a second time.
        Assert.Empty(_brain.Got[2].Answers);
    }

    [Fact]
    public async Task A_stop_while_the_brain_thinks_keeps_the_answers_that_were_being_sent()
    {
        BrainCall click = Act("left_click");
        _brain.Turns.Enqueue(FakeBrain.Does(click));
        _brain.OnAsk = (input, _) =>
        {
            // The second time it is asked: the answers of the click are on their way.
            if (input.Words == null) _assistant.Stop();
            return Task.CompletedTask;
        };

        await Hear("click the button");
        _brain.OnAsk = null;
        await Hear("and now");

        Assert.Equal(3, _brain.Got.Count);
        Assert.Equal(new[] { Ok(click) }, Bare(_brain.Got[2].Answers));
        Assert.Equal(_brain.Got[1].Answers, _brain.Got[2].Answers);
        Assert.Equal("and now", _brain.Got[2].Words);
        Assert.Single(Notes, note => note.Kind == NoteKind.Stopped);
    }

    [Fact]
    public async Task A_turn_that_still_arrives_during_a_stop_gets_its_calls_answered_as_stopped()
    {
        var brain = new LateBrain();
        Assistant assistant = Build(brain: brain);
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        BrainCall say = Say("Typed it");
        brain.Turns.Enqueue(FakeBrain.Does(click));
        brain.Turns.Enqueue(FakeBrain.Does(type, say));
        brain.OnAsk = input =>
        {
            // The person stops while the answer of the click is on its way. The brain answers all the same.
            if (input.Words == null) assistant.Stop();
        };

        await Hear(assistant, "write hello");
        brain.OnAsk = null;
        await Hear(assistant, "go on");

        // The brain took the answer of the click, so that one must not go out again. Its new calls are the open ones.
        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.Equal(new[] { Failed(type, Texts.StoppedByPerson), Failed(say, Texts.StoppedByPerson) }, brain.Got[2].Answers);
        Assert.Equal(new[] { "Done." }, _voice.Said);
    }

    [Fact]
    public async Task An_answer_of_the_brain_that_arrives_after_a_stop_is_not_spoken()
    {
        var brain = new LateBrain();
        Assistant assistant = Build(brain: brain);
        brain.Turns.Enqueue(FakeBrain.Says("Here is a long story."));
        brain.OnAsk = _ => assistant.Stop();

        await Hear(assistant, "tell me a story");

        Assert.Empty(_voice.Said);
        Assert.DoesNotContain(Notes, note => note.Kind == NoteKind.Said);
        Assert.Single(Notes, note => note.Kind == NoteKind.Stopped);
    }

    [Fact]
    public async Task A_say_that_comes_after_the_stop_in_its_group_is_not_spoken()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Say("Clicking Save"), Act("left_click"), Say("Saved")));
        _op.Before = _ => _assistant.Stop();

        await Hear("save it");

        Assert.Equal(new[] { "Clicking Save" }, _voice.Said);
    }

    [Fact]
    public async Task A_sentence_that_starts_at_the_moment_of_a_stop_is_hushed()
    {
        var voice = new WatchedVoice();
        Assistant assistant = Build(voice: voice);
        voice.OnSay = _ => assistant.Stop();

        await Hear(assistant, "open notepad");

        Assert.Equal(new[] { "hush", "say Done.", "hush" }, voice.Log);
    }

    [Fact]
    public async Task The_brain_is_not_asked_again_after_a_stop()
    {
        var voice = new WatchedVoice();
        Assistant assistant = Build(voice: voice);
        _brain.Turns.Enqueue(FakeBrain.Does(Say("One moment")));
        voice.OnSay = _ => assistant.Stop();

        await Hear(assistant, "wait a second");

        // The say was the last call of its group, so the brain would have been next.
        Assert.Single(_brain.Got);
        Assert.Single(Notes, note => note.Kind == NoteKind.Stopped);
    }

    [Fact]
    public async Task A_stop_while_the_first_picture_is_taken_asks_the_brain_nothing()
    {
        Assistant? assistant = null;
        var eyes = new WatchedOperator(_op) { BeforeLook = _ => assistant!.Stop() };
        assistant = Build(op: eyes);

        await Hear(assistant, "open notepad");

        Assert.Empty(_brain.Got);
        Assert.Single(Notes, note => note.Kind == NoteKind.Stopped);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
    }

    [Fact]
    public async Task A_stop_during_the_look_after_a_group_keeps_all_its_answers()
    {
        Assistant? assistant = null;
        var eyes = new WatchedOperator(_op);
        assistant = Build(op: eyes);
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type));
        eyes.BeforeLook = number =>
        {
            if (number == 2) assistant.Stop();
        };

        await Hear(assistant, "write hello");
        eyes.BeforeLook = null;
        await Hear(assistant, "go on");

        Assert.Equal(new[] { Ok(click), Ok(type) }, _brain.Got[1].Answers);
        Assert.Equal("go on", _brain.Got[1].Words);
    }

    [Fact]
    public async Task A_stop_while_waiting_for_the_person_keeps_the_answers()
    {
        var guard = new WatchedGuard();
        Assistant assistant = Build(guard: guard);
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type));
        _op.Before = _ => guard.PersonActive = true;
        guard.OnWait = (_, stop) =>
        {
            assistant.Stop();
            return Task.FromCanceled(stop);
        };

        await Hear(assistant, "write hello");
        await Hear(assistant, "go on");

        Assert.Equal(new[] { Ok(click), Failed(type, Texts.TookOver) }, _brain.Got[1].Answers);
        Assert.Single(Notes, note => note.Kind == NoteKind.Stopped);
    }

    [Fact]
    public async Task An_action_that_was_finished_when_the_stop_came_keeps_its_real_answer()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        BrainCall say = Say("Typed it");
        BrainCall key = Act("key");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type, say, key));
        int letGoesInsideTheAction = -1;
        _op.Answer = (action, _) =>
        {
            if (action == "type")
            {
                _assistant.Stop();
                letGoesInsideTheAction = _op.LetGoes;
            }
            return ActionResult.Ok($"Did {action}.");
        };

        await Hear("write hello");
        _op.Answer = null;
        await Hear("go on");

        Assert.Equal(new[] { "left_click", "type" }, _op.Done);
        Assert.Equal(
            new[]
            {
                Ok(click, "Did left_click."), Ok(type, "Did type."),
                Failed(say, Texts.StoppedByPerson), Failed(key, Texts.StoppedByPerson),
            },
            _brain.Got[1].Answers);
        Assert.DoesNotContain(new Note(NoteKind.Doing, "Typed it"), Notes);

        // The action still ran when the keys were let go, so they are let go once more after it.
        Assert.True(_op.LetGoes > letGoesInsideTheAction, "nothing was let go after the action had ended");
    }

    [Fact]
    public async Task A_stop_with_nothing_running_lets_go_and_hushes_and_leaves_the_next_command_alone()
    {
        _assistant.Stop();

        Assert.Equal((1, 1), (_op.LetGoes, _voice.Hushes));
        Assert.Empty(Notes);

        await Hear("open notepad");
        _assistant.Stop();
        await Hear("and close it");

        Assert.Equal(new[] { "Done.", "Done." }, _voice.Said);
        Assert.DoesNotContain(Notes, note => note.Kind == NoteKind.Stopped);
    }

    [Fact]
    public async Task Stopping_twice_tells_it_once()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click")));
        _op.Before = _ =>
        {
            _assistant.Stop();
            _assistant.Stop();
        };

        await Hear("click the button");

        Assert.Single(Notes, note => note.Kind == NoteKind.Stopped);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
    }

    // ---- The word stop, and commands that overlap

    /// <summary>Makes the brain think about these words until it is stopped. The task ends when it has started.</summary>
    private Task BrainThinksAbout(string words)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _brain.OnAsk = async (input, stop) =>
        {
            if (input.Words != words) return;
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, stop);
        };
        return started.Task;
    }

    /// <summary>Holds up one action until the test lets it end. The task ends when the action has started.</summary>
    private Task HoldAction(string name, ManualResetEventSlim letItEnd)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _op.Before = action =>
        {
            if (action != name) return;
            started.TrySetResult();
            if (!letItEnd.Wait(Patience)) throw new TimeoutException("The test did not let the action end.");
        };
        return started.Task;
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("Stop.")]
    [InlineData("  STOP!  ")]
    [InlineData("стоп")]
    [InlineData("Стоп!")]
    [InlineData("СТОП.")]
    public async Task The_word_stop_ends_the_running_command_and_does_nothing_else(string word)
    {
        Task thinking = BrainThinksAbout("open notepad");
        Task first = _assistant.HearAsync("open notepad");
        await Within(thinking, "the brain to start thinking");

        await Hear(word);
        await Within(first, "the stopped command");

        Assert.Single(_brain.Got);
        Assert.Equal(1, _op.Looks);
        Assert.Empty(_voice.Said);
        Assert.True(_op.LetGoes >= 1, "the keys and buttons were not let go");
        Assert.True(_voice.Hushes >= 1, "the voice was not hushed");
        Assert.Equal(
            new[] { NoteKind.Heard, NoteKind.Heard, NoteKind.Stopped, NoteKind.Idle, NoteKind.Idle },
            Notes.Select(note => note.Kind));
        Assert.False(_assistant.Busy);
    }

    [Fact]
    public async Task The_word_stop_with_nothing_running_only_lets_go_and_hushes()
    {
        await Hear("stop");

        Assert.Empty(_brain.Got);
        Assert.Equal(0, _op.Looks);
        Assert.Equal(new[] { new Note(NoteKind.Heard, "stop"), new Note(NoteKind.Idle, "") }, Notes);
        Assert.Equal((1, 1), (_op.LetGoes, _voice.Hushes));
    }

    [Theory]
    [InlineData("stop the music")]
    [InlineData("don't stop")]
    [InlineData("stop?")]
    [InlineData("стоп машина")]
    public async Task Stop_next_to_other_words_is_a_command_for_the_brain(string words)
    {
        await Hear(words);

        Assert.Equal(words, Assert.Single(_brain.Got).Words);
        Assert.Equal(new[] { "Done." }, _voice.Said);
    }

    [Fact]
    public async Task A_new_command_stops_the_running_one_and_starts_when_that_has_ended()
    {
        Task thinking = BrainThinksAbout("open notepad");
        Task first = _assistant.HearAsync("open notepad");
        await Within(thinking, "the brain to start thinking");

        Task second = _assistant.HearAsync("no, open paint");
        await Within(Task.WhenAll(first, second), "both commands");

        Assert.Equal(new[] { "open notepad", "no, open paint" }, _brain.Got.Select(input => input.Words));
        Assert.Equal(new[] { "Done." }, _voice.Said);
        Assert.True(_op.LetGoes >= 1, "the keys and buttons were not let go");
        Assert.Equal(
            new[] { NoteKind.Heard, NoteKind.Heard, NoteKind.Stopped, NoteKind.Idle, NoteKind.Said, NoteKind.Idle },
            Notes.Select(note => note.Kind));
        Assert.False(_assistant.Busy);
    }

    [Fact]
    public async Task A_command_that_comes_when_nothing_runs_stops_nothing()
    {
        await Hear("open notepad");
        await Hear("close it");

        // The answer to the first one may still be spoken. It is not cut off.
        Assert.Equal((0, 0), (_op.LetGoes, _voice.Hushes));
        Assert.DoesNotContain(Notes, note => note.Kind == NoteKind.Stopped);
    }

    [Fact]
    public async Task Of_three_commands_in_a_row_only_the_last_one_goes_on_with_the_brain()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type));
        using var letTypeEnd = new ManualResetEventSlim();
        Task typing = HoldAction("type", letTypeEnd);

        Task first = _assistant.HearAsync("write hello");
        await Within(typing, "the action to start");
        Task second = _assistant.HearAsync("write goodbye");
        Task third = _assistant.HearAsync("write nothing");
        letTypeEnd.Set();
        await Within(Task.WhenAll(first, second, third), "the three commands");

        // The second one was stopped while it still waited for the first to end.
        Assert.Equal(new[] { "write hello", "write nothing" }, _brain.Got.Select(input => input.Words));
        Assert.Equal(new[] { Ok(click), Failed(type, Texts.StoppedByPerson) }, _brain.Got[1].Answers);
        Assert.Equal(new[] { "Done." }, _voice.Said);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
        Assert.False(_assistant.Busy);
    }

    [Fact]
    public async Task Stop_also_ends_a_command_that_still_waits_for_its_turn()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Act("type")));
        using var letTypeEnd = new ManualResetEventSlim();
        Task typing = HoldAction("type", letTypeEnd);

        Task first = _assistant.HearAsync("write hello");
        await Within(typing, "the action to start");
        Task second = _assistant.HearAsync("write goodbye");
        _assistant.Stop();
        letTypeEnd.Set();
        await Within(Task.WhenAll(first, second), "both commands");

        Assert.Equal(new[] { "write hello" }, _brain.Got.Select(input => input.Words));
        Assert.Empty(_voice.Said);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
        Assert.False(_assistant.Busy);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Empty_words_do_nothing(string? nothing)
    {
        await Hear(nothing!);

        Assert.Empty(_brain.Got);
        Assert.Equal(0, _op.Looks);
        Assert.Equal(new[] { new Note(NoteKind.Heard, nothing ?? ""), new Note(NoteKind.Idle, "") }, Notes);
        Assert.Equal((0, 0), (_op.LetGoes, _voice.Hushes));
    }

    [Fact]
    public async Task Empty_words_do_not_stop_the_running_command()
    {
        var thinking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _brain.OnAsk = async (_, _) =>
        {
            thinking.TrySetResult();
            await goOn.Task;
        };

        Task first = _assistant.HearAsync("open notepad");
        await Within(thinking.Task, "the brain to start thinking");
        Task nothing = _assistant.HearAsync("");
        goOn.SetResult();
        await Within(Task.WhenAll(first, nothing), "both calls");

        Assert.Equal(new[] { "Done." }, _voice.Said);
        Assert.Equal(
            new[] { NoteKind.Heard, NoteKind.Heard, NoteKind.Said, NoteKind.Idle, NoteKind.Idle },
            Notes.Select(note => note.Kind));
    }

    // ---- The brain says no, or fails

    private const string BrainFailed = "Something went wrong with the brain. Try again.";

    [Fact]
    public async Task A_refusal_is_told_and_spoken()
    {
        _brain.Turns.Enqueue(new BrainTurn("I will not do that.", Array.Empty<BrainCall>(), true, BrainUse.None));

        await Hear("delete everything");

        const string sorry = "I can't help with that one.";
        Assert.Contains(new Note(NoteKind.Problem, sorry), Notes);
        Assert.Equal(new[] { sorry }, _voice.Said);
        Assert.DoesNotContain(Notes, note => note.Kind == NoteKind.Said);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
    }

    [Fact]
    public async Task The_calls_of_a_refused_turn_are_not_carried_out_and_not_answered()
    {
        _brain.Turns.Enqueue(new BrainTurn("", new[] { Act("left_click") }, true, BrainUse.None));

        await Hear("delete everything");
        await Hear("open notepad");

        Assert.Empty(_op.Done);
        Assert.Empty(_brain.Got[1].Answers);
    }

    [Fact]
    public async Task A_brain_that_fails_is_told_and_spoken()
    {
        _brain.OnAsk = (_, _) => throw new InvalidOperationException("The network is down.");

        await Hear("open notepad");

        Assert.Contains(new Note(NoteKind.Problem, "The network is down."), Notes);
        Assert.Equal(new[] { BrainFailed }, _voice.Said);
        Assert.DoesNotContain(Notes, note => note.Kind == NoteKind.Stopped);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
        Assert.False(_assistant.Busy);
    }

    [Fact]
    public async Task Answers_the_brain_did_not_take_go_out_again_with_the_next_command()
    {
        BrainCall click = Act("left_click");
        _brain.Turns.Enqueue(FakeBrain.Does(click));
        _brain.OnAsk = (input, _) =>
            input.Words == null ? throw new InvalidOperationException("The network is down.") : Task.CompletedTask;

        await Hear("click the button");
        _brain.OnAsk = null;
        await Hear("try again");

        Assert.Equal(new[] { Ok(click) }, Bare(_brain.Got[2].Answers));
        Assert.Equal(_brain.Got[1].Answers, _brain.Got[2].Answers);
        Assert.Equal("try again", _brain.Got[2].Words);
        Assert.Equal(new[] { BrainFailed, "Done." }, _voice.Said);
    }

    [Fact]
    public async Task Waiting_answers_survive_a_brain_that_fails_on_the_next_command()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type));
        _op.Before = action =>
        {
            if (action == "type") _assistant.Stop();
        };

        await Hear("write hello");
        _brain.OnAsk = (_, _) => throw new InvalidOperationException("The network is down.");
        await Hear("go on");
        _brain.OnAsk = null;
        await Hear("go on now");

        CallAnswer[] waiting = { Ok(click), Failed(type, Texts.StoppedByPerson) };
        Assert.Equal(waiting, _brain.Got[1].Answers);
        Assert.Equal(waiting, _brain.Got[2].Answers);
        Assert.Equal("go on now", _brain.Got[2].Words);
    }

    [Fact]
    public async Task A_brain_that_gives_up_on_its_own_is_a_failure_and_not_a_stop()
    {
        // A network call that times out looks like a stop, but nobody stopped anything.
        _brain.OnAsk = (_, _) => throw new TaskCanceledException("The request timed out.");

        await Hear("open notepad");

        Assert.Contains(new Note(NoteKind.Problem, "The request timed out."), Notes);
        Assert.Equal(new[] { BrainFailed }, _voice.Said);
        Assert.DoesNotContain(Notes, note => note.Kind == NoteKind.Stopped);
    }

    // ---- Many steps

    private const string ManySteps = "Not executed: paused after many steps. The person was asked whether to go on.";
    private const string ShallIGoOn = "This is taking many steps. Say go on if I should continue.";

    [Fact]
    public async Task After_the_most_rounds_the_person_is_asked_whether_to_go_on()
    {
        _options.MostRounds = 3;
        BrainCall say = Say("Pressing Enter");
        BrainCall key = Act("key");
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click")));
        _brain.Turns.Enqueue(FakeBrain.Does(Act("type")));
        _brain.Turns.Enqueue(FakeBrain.Does(say, key));

        await Hear("tidy the desktop");

        // The calls of the third round are not carried out.
        Assert.Equal(3, _brain.Got.Count);
        Assert.Equal(new[] { "left_click", "type" }, _op.Done);
        Assert.Equal(new[] { ShallIGoOn }, _voice.Said);
        Assert.Contains(new Note(NoteKind.Said, ShallIGoOn), Notes);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);

        await Hear("go on");

        BrainInput next = _brain.Got[3];
        Assert.Equal(new[] { Failed(say, ManySteps), Failed(key, ManySteps) }, next.Answers);
        Assert.Equal("go on", next.Words);
    }

    [Fact]
    public async Task A_command_that_ends_within_the_most_rounds_is_not_held_up()
    {
        _options.MostRounds = 3;
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click")));
        _brain.Turns.Enqueue(FakeBrain.Does(Act("type")));
        _brain.Turns.Enqueue(FakeBrain.Says("All tidy."));

        await Hear("tidy the desktop");

        Assert.Equal(new[] { "left_click", "type" }, _op.Done);
        Assert.Equal(new[] { "All tidy." }, _voice.Said);
    }

    [Fact]
    public async Task The_rounds_are_counted_anew_for_each_command()
    {
        _options.MostRounds = 2;
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click")));
        _brain.Turns.Enqueue(FakeBrain.Does(Act("type")));
        _brain.Turns.Enqueue(FakeBrain.Does(Act("key")));

        await Hear("tidy the desktop");
        await Hear("go on");

        // The type came in the last round of the first command. The key came in the first round of the second.
        Assert.Equal(new[] { "left_click", "key" }, _op.Done);
        Assert.Equal(new[] { ShallIGoOn, "Done." }, _voice.Said);
    }

    // ---- A fresh start

    /// <summary>Stops a command in the middle of its group, so that answers wait for the brain. Gives those answers.</summary>
    private async Task<CallAnswer[]> LeaveAnswersWaiting()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type));
        _op.Before = action =>
        {
            if (action == "type") _assistant.Stop();
        };
        await Hear("write hello");
        _op.Before = null;
        return new[] { Ok(click), Failed(type, Texts.StoppedByPerson) };
    }

    [Theory]
    [InlineData("new task")]
    [InlineData("New task.")]
    [InlineData("  START OVER!  ")]
    [InlineData("start   over")]
    [InlineData("новая задача")]
    [InlineData("Новая задача.")]
    [InlineData("НАЧНИ ЗАНОВО!")]
    public async Task Asking_for_a_new_task_forgets_the_conversation_and_the_waiting_answers(string words)
    {
        await LeaveAnswersWaiting();
        int looks = _op.Looks;

        await Hear(words);

        // The words themselves are not sent, and no picture is taken for them.
        Assert.Equal(1, _brain.Forgotten);
        Assert.Equal(new[] { "Fresh start." }, _voice.Said);
        Assert.Single(_brain.Got);
        Assert.Equal(looks, _op.Looks);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);

        await Hear("open notepad");

        Assert.Empty(_brain.Got[1].Answers);
        Assert.Equal(1, _brain.Forgotten);
    }

    [Fact]
    public async Task A_new_task_first_ends_the_running_command_and_drops_its_answers_too()
    {
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click"), Act("type")));
        using var letTypeEnd = new ManualResetEventSlim();
        Task typing = HoldAction("type", letTypeEnd);

        Task first = _assistant.HearAsync("write hello");
        await Within(typing, "the action to start");
        Task fresh = _assistant.HearAsync("new task");
        letTypeEnd.Set();
        await Within(Task.WhenAll(first, fresh), "both calls");
        _op.Before = null;
        await Hear("open notepad");

        Assert.Equal(1, _brain.Forgotten);
        Assert.Equal(new[] { "Fresh start.", "Done." }, _voice.Said);
        Assert.Empty(_brain.Got[1].Answers);
        Assert.Equal(
            new[] { NoteKind.Heard, NoteKind.Heard, NoteKind.Stopped, NoteKind.Idle, NoteKind.Said, NoteKind.Idle },
            Notes.Take(6).Select(note => note.Kind));
    }

    [Fact]
    public async Task After_a_long_silence_the_next_command_starts_fresh()
    {
        await LeaveAnswersWaiting();
        _clock += TimeSpan.FromMinutes(_options.FreshAfterMinutes) + TimeSpan.FromSeconds(1);
        int forgottenWhenAsked = -1;
        _brain.OnAsk = (_, _) =>
        {
            forgottenWhenAsked = _brain.Forgotten;
            return Task.CompletedTask;
        };

        await Hear("open notepad");

        Assert.Equal(1, forgottenWhenAsked);
        Assert.Equal(1, _brain.Forgotten);
        Assert.Empty(_brain.Got[1].Answers);
        Assert.Equal("open notepad", _brain.Got[1].Words);
    }

    [Fact]
    public async Task A_silence_of_exactly_the_limit_keeps_the_conversation()
    {
        CallAnswer[] waiting = await LeaveAnswersWaiting();
        _clock += TimeSpan.FromMinutes(_options.FreshAfterMinutes);

        await Hear("go on");

        Assert.Equal(0, _brain.Forgotten);
        Assert.Equal(waiting, _brain.Got[1].Answers);
    }

    [Fact]
    public async Task The_silence_is_counted_from_the_end_of_the_last_command()
    {
        // The first command itself takes longer than the limit.
        _brain.OnAsk = (_, _) =>
        {
            _clock += TimeSpan.FromMinutes(_options.FreshAfterMinutes + 5);
            return Task.CompletedTask;
        };
        await Hear("render the video");
        _brain.OnAsk = null;
        _clock += TimeSpan.FromMinutes(1);

        await Hear("open it");

        Assert.Equal(0, _brain.Forgotten);
    }

    [Fact]
    public async Task The_limit_of_the_silence_comes_from_the_options()
    {
        _options.FreshAfterMinutes = 2;
        await Hear("open notepad");
        Assert.Equal(0, _brain.Forgotten);
        _clock += TimeSpan.FromMinutes(3);

        await Hear("close it");

        Assert.Equal(1, _brain.Forgotten);
    }

    [Fact]
    public async Task A_long_silence_counts_also_when_the_next_command_may_not_look()
    {
        await LeaveAnswersWaiting();
        _clock += TimeSpan.FromMinutes(_options.FreshAfterMinutes + 1);
        _guard.Private = "Bank";
        await Hear("open notepad");
        _guard.Private = null;

        await Hear("open notepad");

        Assert.Equal(1, _brain.Forgotten);
        Assert.Empty(_brain.Got[1].Answers);
    }

    [Fact]
    public async Task Waiting_answers_survive_a_command_that_may_not_look()
    {
        CallAnswer[] waiting = await LeaveAnswersWaiting();
        _guard.Private = "Bank";
        await Hear("go on");
        _guard.Private = null;

        await Hear("go on");

        Assert.Equal(0, _brain.Forgotten);
        Assert.Equal(waiting, _brain.Got[1].Answers);
    }

    [Fact]
    public async Task Without_a_bar_and_a_clock_of_its_own_it_still_works()
    {
        var assistant = new Assistant(_brain, _op, _voice, _guard, _options);

        await Hear(assistant, "open notepad");
        await Hear(assistant, "close it");

        Assert.Equal(new[] { "Done.", "Done." }, _voice.Said);
        Assert.Equal(0, _brain.Forgotten);
    }

    // ---- Things that go wrong on this PC. HearAsync never throws.

    private const string WentWrong = "Something went wrong. Try again.";
    private const string OwnProblem = "May not have been executed: VoiceDesk ran into a problem of its own. Look at the screen picture before you go on.";

    [Fact]
    public async Task A_look_that_fails_is_told_and_the_command_ends_idle()
    {
        var eyes = new WatchedOperator(_op) { BeforeLook = _ => throw new InvalidOperationException("The screen is locked.") };
        Assistant assistant = Build(op: eyes);

        await Hear(assistant, "open notepad");

        Assert.Contains(new Note(NoteKind.Problem, "The screen is locked."), Notes);
        Assert.Equal(new[] { WentWrong }, _voice.Said);
        Assert.Empty(_brain.Got);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
        Assert.False(assistant.Busy);
    }

    [Fact]
    public async Task An_action_that_throws_leaves_no_call_without_an_answer()
    {
        BrainCall click = Act("left_click");
        BrainCall type = Act("type");
        BrainCall key = Act("key");
        _brain.Turns.Enqueue(FakeBrain.Does(click, type, key));
        _op.Before = action =>
        {
            if (action == "type") throw new InvalidOperationException("The keyboard is gone.");
        };

        await Hear("write hello");
        _op.Before = null;
        await Hear("go on");

        Assert.Contains(new Note(NoteKind.Problem, "The keyboard is gone."), Notes);
        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.Equal(new[] { Ok(click), Failed(type, OwnProblem), Failed(key, OwnProblem) }, _brain.Got[1].Answers);
        Assert.Equal(new[] { WentWrong, "Done." }, _voice.Said);
    }

    [Fact]
    public async Task A_bar_that_throws_does_not_break_this_command_or_the_next_one()
    {
        var assistant = new Assistant(_brain, _op, _voice, _guard, _options, _ => throw new InvalidOperationException("The bar is gone."));
        _brain.Turns.Enqueue(FakeBrain.Does(Say("Clicking"), Act("left_click")));

        await Hear(assistant, "click the button");
        await Hear(assistant, "thanks");

        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.Equal(new[] { "Clicking", "Done.", "Done." }, _voice.Said);
        Assert.False(assistant.Busy);
    }

    [Fact]
    public async Task A_voice_that_throws_is_told_on_the_bar_and_the_work_goes_on()
    {
        var voice = new WatchedVoice { OnSay = _ => throw new InvalidOperationException("No speakers.") };
        Assistant assistant = Build(voice: voice);
        _brain.Turns.Enqueue(FakeBrain.Does(Say("Clicking"), Act("left_click")));

        await Hear(assistant, "click the button");

        Assert.Equal(new[] { "left_click" }, _op.Done);
        Assert.Contains(new Note(NoteKind.Problem, "No speakers."), Notes);
        Assert.Contains(new Note(NoteKind.Said, "Done."), Notes);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
    }

    [Fact]
    public async Task Hands_that_cannot_let_go_do_not_make_the_call_throw_or_block_the_next_command()
    {
        var hands = new WatchedOperator(_op) { BeforeLetGo = () => throw new InvalidOperationException("The hands are stuck.") };
        Assistant assistant = Build(op: hands);

        await Hear(assistant, "stop");

        Assert.Contains(new Note(NoteKind.Problem, "The hands are stuck."), Notes);
        Assert.Equal(1, _voice.Hushes);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
        Assert.False(assistant.Busy);

        hands.BeforeLetGo = null;
        await Hear(assistant, "open notepad");

        Assert.Equal(new[] { "Done." }, _voice.Said);
    }

    [Fact]
    public async Task A_stop_that_fails_still_waits_for_the_running_command_to_end()
    {
        var hands = new WatchedOperator(_op);
        Assistant assistant = Build(op: hands);
        _brain.Turns.Enqueue(FakeBrain.Does(Act("type")));
        using var letTypeEnd = new ManualResetEventSlim();
        Task typing = HoldAction("type", letTypeEnd);

        Task first = assistant.HearAsync("write hello");
        await Within(typing, "the action to start");
        hands.BeforeLetGo = () => throw new InvalidOperationException("The hands are stuck.");
        Task stopping = assistant.HearAsync("stop");

        // Were it done already, the next command would start next to the one that is still ending.
        Assert.False(stopping.IsCompleted, "the word stop did not wait for the running command");

        letTypeEnd.Set();
        await Within(Task.WhenAll(first, stopping), "both calls");

        Assert.Single(_brain.Got);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
        Assert.False(assistant.Busy);
    }

    // ---- One answer for every call, whatever happens

    [Theory]
    [InlineData("all goes well")]
    [InlineData("an action fails")]
    [InlineData("the person takes over")]
    [InlineData("the person stops")]
    [InlineData("it takes many steps")]
    [InlineData("an action throws")]
    public async Task Every_call_gets_exactly_one_answer_in_order_whatever_happens(string what)
    {
        BrainCall[] calls = { Say("One"), Act("left_click"), Act("type"), Say("Two"), Act("key"), Act("scroll") };
        _brain.Turns.Enqueue(FakeBrain.Does(calls));
        switch (what)
        {
            case "an action fails":
                _op.Answer = (action, _) => action == "type" ? ActionResult.Fail("Nothing to type into.") : ActionResult.Ok();
                break;
            case "the person takes over":
                _op.Before = action =>
                {
                    if (action == "type") _guard.PersonActive = true;
                };
                break;
            case "the person stops":
                _op.Before = action =>
                {
                    if (action == "type") _assistant.Stop();
                };
                break;
            case "it takes many steps":
                _options.MostRounds = 1;
                break;
            case "an action throws":
                _op.Before = action =>
                {
                    if (action == "type") throw new InvalidOperationException("The keyboard is gone.");
                };
                break;
        }

        await Hear("do it");
        _op.Before = null;
        _op.Answer = null;
        await Hear("go on");

        // The answers went back in the same command, or they waited and went out with the next one.
        // Either way they are in the second thing the brain got.
        AssertAllAnswered(calls, _brain.Got[1].Answers);
    }

    // ---- The thread of the caller

    [Fact]
    public void The_callers_thread_stays_free_while_an_action_runs_and_the_screen_is_looked_at()
    {
        var thread = new OneThread();
        var free = new List<bool>();

        // Gives the caller's thread a small job and waits for it. That only works while the thread is not kept busy.
        void Probe()
        {
            var done = new ManualResetEventSlim();
            thread.Post(_ => done.Set(), null);
            bool answered = done.Wait(TimeSpan.FromSeconds(1));
            lock (free) free.Add(answered);
        }

        var eyes = new WatchedOperator(_op) { BeforeLook = _ => Probe() };
        _op.Before = _ => Probe();
        Assistant assistant = Build(op: eyes);
        _brain.Turns.Enqueue(FakeBrain.Does(Act("left_click")));

        thread.Run(() => assistant.HearAsync("click the button"), Patience);

        // The first look, the action, the look after it.
        Assert.Equal(new[] { true, true, true }, free);
    }

    [Fact]
    public void Notes_come_back_on_the_thread_that_gave_the_command()
    {
        var thread = new OneThread();
        var threads = new List<int>();
        var assistant = new Assistant(_brain, _op, _voice, _guard, _options, _ =>
        {
            lock (threads) threads.Add(Environment.CurrentManagedThreadId);
        });
        _brain.Turns.Enqueue(FakeBrain.Does(Say("Clicking"), Act("left_click")));

        thread.Run(() => assistant.HearAsync("click the button"), Patience);

        // Heard, Doing, Said, Idle.
        Assert.Equal(4, threads.Count);
        Assert.All(threads, id => Assert.Equal(Environment.CurrentManagedThreadId, id));
    }

    [Fact]
    public void Stop_from_the_callers_thread_ends_a_command_that_waits_for_the_brain()
    {
        var thread = new OneThread();
        _brain.OnAsk = async (_, stop) =>
        {
            // The Stop button: its click comes in on the caller's thread while the brain thinks.
            thread.Post(_ => _assistant.Stop(), null);
            await Task.Delay(Timeout.Infinite, stop);
        };

        thread.Run(() => _assistant.HearAsync("open notepad"), Patience);

        Assert.Single(Notes, note => note.Kind == NoteKind.Stopped);
        Assert.Equal(new Note(NoteKind.Idle, ""), Notes[^1]);
        Assert.Empty(_voice.Said);
    }
}
