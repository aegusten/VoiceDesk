using System.Text.Json;

namespace VoiceDesk.Tests;

/// <summary>What is on the made-up screen, for the tests of the lock.</summary>
internal sealed class FakeNames : INames
{
    /// <summary>What sits at a point, and what has the keyboard. Asked anew each time.</summary>
    public Func<int, int, ScreenPart> Under = (_, _) => new ScreenPart();
    public Func<ScreenPart> Focused = () => new ScreenPart();

    public List<string> Asked { get; } = new();
    public int Wakes;

    public ScreenPart At(int x, int y)
    {
        Asked.Add($"{x},{y}");
        return Under(x, y);
    }

    public ScreenPart Focus()
    {
        Asked.Add("focus");
        return Focused();
    }

    public void Wake() => Wakes++;
}

/// <summary>A person who answers as the test says, and keeps what they were asked.</summary>
internal sealed class FakeApprover : IApprover
{
    public List<Question> Asked { get; } = new();
    public Func<Question, CancellationToken, Task<Verdict>> Answer = (_, _) => Task.FromResult(Verdict.Allowed);

    public Verdict Always
    {
        set => Answer = (_, _) => Task.FromResult(value);
    }

    public Task<Verdict> AskAsync(Question question, CancellationToken stop)
    {
        Asked.Add(question);
        return Answer(question, stop);
    }
}

/// <summary>
/// The approval lock around the real operator with made-up hands, so that what is asked about and
/// what is then done cannot drift apart.
/// </summary>
public class AskFirstTests
{
    private readonly FakeHands _hands = new();
    private readonly FakeScreen _screen = new();
    private readonly FakeNames _names = new();
    private readonly FakeApprover _person = new();
    private readonly Options _options = new();
    private readonly List<string> _pointed = new();
    private readonly AskFirst _lock;

    public AskFirstTests() => _lock = Build();

    private long _now = 1_000_000;

    private AskFirst Build(int answerMs = 60_000) => new(
        new Operator(_screen, _hands, _options, sleep: (_, _) => { }), _names, _person,
        () => new View(_screen.Bounds, _options.LongestSide), _hands.Where,
        (x, y) => _pointed.Add($"{x},{y}"), answerMs, () => _now);

    private ActionResult Do(string action, string json = "{}") => _lock.Do(action, Json.In(json), CancellationToken.None);
    private ActionResult Key(string text, string more = "") => Do("key", $$"""{"text": {{JsonSerializer.Serialize(text)}}{{more}}}""");
    private ActionResult Type(string text) => Do("type", $$"""{"text": {{JsonSerializer.Serialize(text)}}}""");

    private static ScreenPart Button(string name, string window = "Mail") =>
        new() { Kind = PartKind.Button, Name = name, Window = window, Program = "mail", Id = name };

    private static ScreenPart Box(string name, string id = "box") => new() { Kind = PartKind.TextBox, Name = name, Id = id, Window = "Page" };

    private static ScreenPart Terminal(params string[] lines) =>
        new() { Kind = PartKind.TextBox, Terminal = true, Window = "Terminal", Id = "t", Lines = lines };

    private void Touched(params string[] log) => Assert.Equal(log, _hands.Log);

    // ---- Clicks ----

    [Theory]
    [InlineData("left_click")]
    [InlineData("right_click")]
    [InlineData("middle_click")]
    [InlineData("double_click")]
    [InlineData("triple_click")]
    public void A_refused_click_on_Send_touches_nothing_and_says_so(string action)
    {
        _names.Under = (_, _) => Button("Send");
        _person.Always = Verdict.Refused;

        ActionResult result = Do(action, """{"coordinate": [960, 540]}""");

        Assert.True(result.Failed);
        Assert.Equal(AskFirst.Refused, result.Text);
        Touched();
        Assert.Equal(new[] { "1280,720" }, _names.Asked);
    }

    [Fact]
    public void An_allowed_click_is_done()
    {
        _names.Under = (_, _) => Button("Send");

        Assert.False(Do("left_click", """{"coordinate": [960, 540]}""").Failed);

        Touched("move 1280,720", "click Left x1");
        Assert.Equal(new Question("Click \"Send\"", "Mail"), Assert.Single(_person.Asked));
    }

    [Fact]
    public void A_harmless_click_is_done_without_a_question()
    {
        _names.Under = (_, _) => Button("Seven");
        Assert.False(Do("left_click", """{"coordinate": [960, 540]}""").Failed);
        Assert.Empty(_person.Asked);
        Touched("move 1280,720", "click Left x1");
    }

    [Fact]
    public void A_yes_covers_one_action_only()
    {
        _names.Under = (_, _) => Button("Delete");
        Do("left_click", """{"coordinate": [1, 1]}""");
        Do("left_click", """{"coordinate": [1, 1]}""");
        Assert.Equal(2, _person.Asked.Count);
    }

    [Fact]
    public void The_pill_is_out_of_the_way_before_the_name_is_read()
    {
        _names.Under = (_, _) =>
        {
            Assert.NotEmpty(_pointed);
            return Button("Seven");
        };
        Do("left_click", """{"coordinate": [960, 540]}""");
        Assert.Equal("1280,720", _pointed[0]);
    }

    /// <summary>The point that is asked about must be the point that is clicked, however the brain writes it.</summary>
    [Theory]
    [InlineData("""{"coordinate": [960, 540]}""")]
    [InlineData("""{"coordinate": [959.6, 540.0]}""")]
    [InlineData("""{"coordinate": [0.5, 1078.5]}""")]
    [InlineData("""{"coordinate": [0, 1079]}""")]
    [InlineData("""{"coordinate": [1919, 0]}""")]
    [InlineData("""{"coordinate": null}""")]
    [InlineData("{}")]
    public void The_point_that_is_read_is_the_point_that_is_clicked(string json)
    {
        _hands.At = (77, 88);
        Assert.False(Do("left_click", json).Failed);
        Assert.Equal($"{_hands.At.X},{_hands.At.Y}", Assert.Single(_names.Asked));
    }

    [Theory]
    [InlineData("""{"coordinate": [5000, 5]}""")]
    [InlineData("""{"coordinate": "here"}""")]
    [InlineData("""{"coordinate": [1]}""")]
    public void A_wrong_point_is_refused_without_a_question(string json)
    {
        _names.Under = (_, _) => Button("Send");
        Assert.True(Do("left_click", json).Failed);
        Assert.Empty(_person.Asked);
        Touched();
    }

    [Fact]
    public void After_a_yes_the_mouse_goes_back_to_where_it_was()
    {
        // The person's hand took it to the pill. A click without a point must not land there.
        _hands.At = (400, 400);
        _names.Under = (x, _) => x is > 390 and < 410 ? Button("Delete") : new ScreenPart();
        _person.Answer = (_, _) =>
        {
            _hands.At = (2000, 1300);
            return Task.FromResult(Verdict.Allowed);
        };

        Assert.False(Do("left_click").Failed);

        Touched("move 400,400", "click Left x1");
    }

    // ---- The target after the yes ----

    [Fact]
    public void Nothing_is_done_when_something_else_is_there_after_the_yes()
    {
        ScreenPart there = Button("Delete");
        _names.Under = (_, _) => there;
        _person.Answer = (_, _) =>
        {
            there = Button("Delete") with { Id = "another row" };
            return Task.FromResult(Verdict.Allowed);
        };

        ActionResult result = Do("left_click", """{"coordinate": [960, 540]}""");

        Assert.Equal(AskFirst.Moved, result.Text);
        Assert.DoesNotContain("click Left x1", _hands.Log);
    }

    [Fact]
    public void A_window_title_that_counts_new_mail_is_still_the_same_window()
    {
        ScreenPart there = Button("Delete", "Inbox (1)");
        _names.Under = (_, _) => there;
        _person.Answer = (_, _) =>
        {
            there = there with { Window = "Inbox (2)" };
            return Task.FromResult(Verdict.Allowed);
        };
        Assert.False(Do("left_click", """{"coordinate": [960, 540]}""").Failed);
    }

    // ---- No yes ----

    [Fact]
    public void No_answer_in_time_is_a_no_also_when_the_question_hangs()
    {
        _names.Under = (_, _) => Button("Send");
        _person.Answer = (_, _) => new TaskCompletionSource<Verdict>().Task;
        ActionResult result = Build(answerMs: 30).Do("left_click", Json.In("""{"coordinate": [1, 1]}"""), CancellationToken.None);
        Assert.Equal(AskFirst.NoAnswer, result.Text);
        Touched();
    }

    [Fact]
    public void A_question_that_breaks_is_a_no()
    {
        _names.Under = (_, _) => Button("Send");
        _person.Answer = (_, _) => throw new InvalidOperationException("no window");
        Assert.Equal(AskFirst.CouldNotAsk, Do("left_click", """{"coordinate": [1, 1]}""").Text);
        Touched();
    }

    [Fact]
    public void A_person_who_does_something_else_has_not_said_yes()
    {
        _names.Under = (_, _) => Button("Send");
        _person.Always = Verdict.TookOver;
        Assert.Equal(AskFirst.WentOn, Do("left_click", """{"coordinate": [1, 1]}""").Text);
        Touched();
    }

    [Fact]
    public void A_stop_ends_the_question_and_goes_up()
    {
        using var stop = new CancellationTokenSource();
        _names.Under = (_, _) => Button("Send");
        _person.Answer = async (_, token) =>
        {
            stop.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            return Verdict.Allowed;
        };
        Assert.ThrowsAny<OperationCanceledException>(() => _lock.Do("left_click", Json.In("""{"coordinate": [1, 1]}"""), stop.Token));
        Touched();
    }

    [Fact]
    public void A_yes_that_comes_with_a_stop_is_no_yes()
    {
        using var stop = new CancellationTokenSource();
        _names.Under = (_, _) => Button("Send");
        _person.Answer = (_, _) =>
        {
            stop.Cancel();
            return Task.FromResult(Verdict.Allowed);
        };
        Assert.ThrowsAny<OperationCanceledException>(() => _lock.Do("left_click", Json.In("""{"coordinate": [1, 1]}"""), stop.Token));
        Touched();
    }

    [Fact]
    public void Every_no_tells_the_brain_that_only_a_click_counts()
    {
        foreach (string text in new[] { AskFirst.Refused, AskFirst.NoAnswer, AskFirst.WentOn, AskFirst.CouldNotAsk, AskFirst.Moved, AskFirst.MenuClosed, AskFirst.MenuLost })
        {
            Assert.StartsWith("Not done:", text);
            Assert.Contains("spoken or typed yes", text);
        }
    }

    // ---- No name ----

    [Fact]
    public void A_program_that_gives_no_name_gets_a_second_try_and_then_the_person_is_asked()
    {
        _names.Under = (_, _) => ScreenPart.Unread("Slow program");
        Do("left_click", """{"coordinate": [1, 1]}""");
        Question asked = Assert.Single(_person.Asked);
        Assert.Contains("could not read", asked.What);
        Assert.Equal("Slow program", asked.Where);
    }

    [Fact]
    public void A_name_that_comes_on_the_second_try_counts()
    {
        int tries = 0;
        _names.Under = (_, _) => ++tries == 1 ? ScreenPart.Unread("Mail") : Button("Seven");
        Assert.False(Do("left_click", """{"coordinate": [1, 1]}""").Failed);
        Assert.Empty(_person.Asked);
    }

    [Fact]
    public void A_reader_that_breaks_counts_as_no_name()
    {
        _names.Under = (_, _) => throw new InvalidOperationException();
        _person.Always = Verdict.Refused;
        Assert.Equal(AskFirst.Refused, Do("left_click", """{"coordinate": [1, 1]}""").Text);
    }

    // ---- Drags and a button held down ----

    [Theory]
    [InlineData("Recycle Bin")]
    [InlineData("Delete")]
    public void Dropping_something_there_is_asked_about(string target)
    {
        _names.Under = (x, _) => x > 1000 ? new ScreenPart { Name = target } : new ScreenPart { Name = "a.txt" };
        _person.Always = Verdict.Refused;
        Assert.True(Do("left_click_drag", """{"start_coordinate": [10, 10], "coordinate": [900, 10]}""").Failed);
        Touched();
    }

    [Fact]
    public void A_drag_that_starts_and_ends_on_a_button_is_a_click()
    {
        _names.Under = (_, _) => Button("Send");
        _person.Always = Verdict.Refused;
        Assert.True(Do("left_click_drag", """{"start_coordinate": [10, 10], "coordinate": [11, 10]}""").Failed);
        Touched();
    }

    [Fact]
    public void Pressing_the_mouse_down_on_a_button_is_asked_about()
    {
        _names.Under = (_, _) => Button("Send");
        _person.Always = Verdict.Refused;
        Assert.True(Do("left_mouse_down").Failed);
        Touched();
    }

    [Theory]
    [InlineData("mouse_move", "")]
    [InlineData("scroll", """, "scroll_direction": "up" """)]
    public void With_the_button_held_the_mouse_may_not_go_where_letting_go_does_harm(string action, string more)
    {
        _names.Under = (x, _) => x > 1000 ? new ScreenPart { Name = "Recycle Bin" } : new ScreenPart();
        string there = $$"""{"coordinate": [900, 10]{{more}}}""";
        Assert.False(Do(action, there).Failed);

        _hands.At = (10, 10);
        Assert.False(Do("left_mouse_down").Failed);
        Assert.Equal(AskFirst.HeldOver, Do(action, there).Text);
        Assert.False(Do("left_mouse_up").Failed);
        Assert.False(Do(action, there).Failed);
    }

    [Fact]
    public void With_the_button_held_nothing_is_asked_because_the_answer_would_let_it_go()
    {
        _names.Focused = () => Button("Delete");
        Do("left_mouse_down");
        Assert.Equal(AskFirst.HeldOver, Key("Return").Text);
        Assert.Empty(_person.Asked);
    }

    [Fact]
    public void A_press_that_failed_is_not_held()
    {
        _hands.After = _ => throw new InvalidOperationException("no mouse");
        Assert.True(Do("left_mouse_down").Failed);
        _hands.After = null;
        _names.Focused = () => Button("Delete");
        Assert.False(Key("Return").Failed);
        Assert.Single(_person.Asked);
    }

    // ---- Keys ----

    [Theory]
    [InlineData("Delete")]
    [InlineData("shift+Delete")]
    [InlineData("ctrl+Return")]
    public void A_refused_key_is_not_pressed(string keys)
    {
        _names.Focused = () => new ScreenPart { Name = "report.docx" };
        _person.Always = Verdict.Refused;
        Assert.Equal(AskFirst.Refused, Key(keys).Text);
        Touched();
        Assert.Contains(keys, Assert.Single(_person.Asked).What);
    }

    [Fact]
    public void A_key_that_does_no_harm_reads_nothing()
    {
        Assert.False(Key("ctrl+c").Failed);
        Assert.Empty(_names.Asked);
    }

    [Fact]
    public void In_a_row_of_keys_the_keyboard_is_read_again_right_before_the_one_that_matters()
    {
        // Tab moves the keyboard from the box to the button.
        _names.Focused = () => _hands.Log.Contains("keydown 09") ? Button("Send") : Box("Subject");
        _person.Always = Verdict.Refused;

        ActionResult result = Key("Tab Return");

        Assert.True(result.Failed);
        Assert.StartsWith(AskFirst.Refused, result.Text);
        Assert.Contains("before it", result.Text);
        Touched("keydown 09", "keyup 09");
    }

    [Fact]
    public void A_second_Return_can_say_yes_to_the_dialog_the_first_one_opened()
    {
        _names.Focused = () => _hands.Log.Count > 0
            ? new ScreenPart { Kind = PartKind.Button, Name = "Yes", Dialog = "Delete File Are you sure?" }
            : new ScreenPart { Name = "report.docx" };
        _person.Always = Verdict.Refused;
        Assert.True(Key("Return", """, "repeat": 2""").Failed);
        Touched("keydown 0D", "keyup 0D");
    }

    [Fact]
    public void Delete_several_times_is_one_question_that_says_how_often()
    {
        _names.Focused = () => new ScreenPart { Name = "report.docx" };
        Assert.False(Key("Delete", """, "repeat": 3""").Failed);
        Assert.Contains("3 times", Assert.Single(_person.Asked).What);
        Assert.Equal(3, _hands.Log.Count(line => line == "keydown 2E"));
    }

    [Fact]
    public void Many_Returns_in_a_text_are_not_read_one_by_one()
    {
        _names.Focused = () => Box("Notes");
        Assert.False(Key("Return", """, "repeat": 20""").Failed);
        Assert.Equal(20, _hands.Log.Count(line => line == "keydown 0D"));
        Assert.True(_names.Asked.Count <= 3, $"read {_names.Asked.Count} times");
    }

    /// <summary>Whatever the operator accepts, the lock must have looked at. What it cannot read must be refused by both.</summary>
    [Theory]
    [InlineData("""{"text": "Delete"}""", true)]
    [InlineData("""{"text": " delete "}""", true)]
    [InlineData("""{"text": "KP_Enter"}""", true)]
    [InlineData("""{"text": "Down Delete"}""", true)]
    [InlineData("""{"text": "Delete", "repeat": null}""", true)]
    [InlineData("""{"text": "Delete", "repeat": 1.4}""", true)]
    [InlineData("""{"text": "Delete", "repeat": 0}""", false)]
    [InlineData("""{"text": "Delete", "repeat": "2"}""", false)]
    [InlineData("""{"text": "Delete", "repeat": 101}""", false)]
    [InlineData("""{"text": ["Delete"]}""", false)]
    [InlineData("""{"text": "Delete Nonsense"}""", false)]
    public void Keys_are_understood_the_same_way_on_both_sides(string json, bool understood)
    {
        _names.Focused = () => Button("Delete");
        ActionResult result = Do("key", json);
        Assert.Equal(understood, !result.Failed);
        Assert.Equal(understood ? 1 : 0, _person.Asked.Count);
        if (!understood) Touched();
    }

    [Fact]
    public void Holding_a_key_is_a_press_too()
    {
        _names.Focused = () => Button("Send");
        _person.Always = Verdict.Refused;
        Assert.True(Do("hold_key", """{"text": "Return", "duration": 0.1}""").Failed);
        Touched();
    }

    // ---- Typing ----

    [Fact]
    public void Plain_words_are_typed_without_a_question()
    {
        _names.Focused = () => Box("Message");
        Assert.False(Type("please send and delete it").Failed);
        Assert.Empty(_person.Asked);
        Touched("type please send and delete it");
    }

    [Fact]
    public void A_line_break_typed_into_a_chat_box_sends_so_it_is_asked_about_with_the_words()
    {
        _names.Focused = () => Box("Type a message");
        _person.Always = Verdict.Refused;
        Assert.True(Type("see you at 5\n").Failed);
        Touched();
        Assert.Contains("see you at 5", Assert.Single(_person.Asked).What);
    }

    [Fact]
    public void One_question_for_a_text_of_several_lines_shows_all_of_them()
    {
        _names.Focused = () => Box("Type a message");
        Assert.False(Type("hello\nsee you at 5\n").Failed);
        Assert.Contains("hello see you at 5", Assert.Single(_person.Asked).What);
        Touched("type hello\nsee you at 5\n");
    }

    [Fact]
    public void A_long_note_is_typed_in_one_or_two_goes()
    {
        _names.Focused = () => Box("Text editor");
        string note = string.Join('\n', Enumerable.Range(1, 30));
        Assert.False(Type(note).Failed);
        Assert.Empty(_person.Asked);
        Assert.Equal(note, string.Concat(_hands.Log.Select(line => line["type ".Length..])));
        Assert.True(_hands.Log.Count <= 2);
    }

    [Fact]
    public void A_typed_tab_can_reach_a_button_and_the_line_break_after_it_presses_it()
    {
        _names.Focused = () => _hands.Log.Any(line => line.Contains('\t')) ? Button("Submit") : Box("Name");
        _person.Always = Verdict.Refused;
        Assert.True(Type("Ann\t\n").Failed);
        Touched("type Ann\t");
    }

    [Theory]
    [InlineData("a@b.com\tHello there", "type a@b.com\t")]
    [InlineData("a\tb c\td", "type a\t")]
    [InlineData("a\t ", "type a\t")]
    public void After_every_tab_the_keyboard_is_read_again_also_without_a_line_break(string text, string typed)
    {
        _names.Focused = () => _hands.Log.Count > 0 ? Button("Delete") : Box("To");
        _person.Always = Verdict.Refused;
        Assert.True(Type(text).Failed);
        Touched(typed);
    }

    [Fact]
    public void A_form_is_filled_in_without_a_question()
    {
        _names.Focused = () => Box("Field", $"box {_hands.Log.Count}");
        Assert.False(Type("Ann Lee\tann@b.com\tHello there").Failed);
        Assert.Empty(_person.Asked);
        Touched("type Ann Lee\t", "type ann@b.com\t", "type Hello there");
    }

    [Fact]
    public void A_tab_that_lands_on_something_unread_is_asked_about_but_plain_words_in_a_slow_program_are_not()
    {
        _names.Focused = () => ScreenPart.Unread("Slow");
        Assert.False(Type("hello there").Failed);
        Assert.Empty(_person.Asked);
        Type("x\thello there");
        Assert.Single(_person.Asked);
    }

    [Fact]
    public void A_letter_before_a_line_break_can_say_yes_too()
    {
        _names.Focused = () => new ScreenPart { Kind = PartKind.Button, Name = "No", Dialog = "Delete File Sure?" };
        _person.Always = Verdict.Refused;
        Assert.True(Type("y\n").Failed);
        Touched();
    }

    [Fact]
    public void A_tab_in_a_terminal_completes_the_line_unseen()
    {
        _names.Focused = () => Terminal();
        _person.Always = Verdict.Refused;
        Assert.False(Type("cat fi\t").Failed);
        Assert.True(Key("Return").Failed);
        Assert.Contains("could not read", Assert.Single(_person.Asked).What);
    }

    [Fact]
    public void Code_with_tabs_in_an_editor_is_typed_whole()
    {
        _names.Focused = () => Box("Editor");
        const string code = "if a\n\tb\n\tc\nend\n\td\n";
        Assert.False(Type(code).Failed);
        Assert.Equal(code, string.Concat(_hands.Log.Select(line => line["type ".Length..])));
        Assert.Empty(_person.Asked);
        Assert.True(_hands.Log.Count <= 6);
    }

    [Fact]
    public void A_typed_letter_can_say_yes_to_a_dialog()
    {
        _names.Focused = () => new ScreenPart { Kind = PartKind.Button, Name = "No", Dialog = "Delete File Sure?" };
        _person.Always = Verdict.Refused;
        Assert.True(Type("y").Failed);
        Touched();
    }

    // ---- Commands in a terminal ----

    [Fact]
    public void A_destructive_command_is_asked_about_when_it_is_typed_with_its_line_break()
    {
        _names.Focused = () => Terminal();
        _person.Always = Verdict.Refused;
        Assert.True(Type("rm -rf build\n").Failed);
        Touched();
        Assert.Contains("rm -rf build", Assert.Single(_person.Asked).What);
    }

    [Fact]
    public void A_command_typed_first_and_run_with_Return_is_asked_about()
    {
        _names.Focused = () => Terminal();
        _person.Always = Verdict.Refused;
        Assert.False(Type("rm -rf ").Failed);
        Assert.False(Type("build").Failed);
        Assert.True(Key("Return").Failed);
        Assert.Contains("rm -rf build", Assert.Single(_person.Asked).What);
        Assert.DoesNotContain("keydown 0D", _hands.Log);
    }

    [Fact]
    public void A_harmless_command_runs_without_a_question_and_ends_its_line()
    {
        _names.Focused = () => Terminal("PS C:\\> dir");
        Assert.False(Type("dir\n").Failed);
        Assert.False(Type("git status").Failed);
        Assert.False(Key("Return").Failed);
        Assert.Empty(_person.Asked);
    }

    [Fact]
    public void A_command_out_of_the_history_is_read_from_the_terminal()
    {
        _names.Focused = () => Terminal("PS C:\\> del a.txt", "");
        _person.Always = Verdict.Refused;
        Assert.True(Key("Up Return").Failed);
        Assert.Contains("del a.txt", Assert.Single(_person.Asked).What);
    }

    [Theory]
    [InlineData("key", """{"text": "ctrl+v"}""")]
    [InlineData("right_click", "{}")]
    public void A_pasted_command_nobody_can_read_is_asked_about(string action, string json)
    {
        _names.Focused = () => Terminal();
        _person.Always = Verdict.Refused;
        Assert.False(Do(action, json).Failed);
        Assert.True(Key("Return").Failed);
        Assert.Contains("could not read", Assert.Single(_person.Asked).What);
    }

    [Fact]
    public void Only_a_plain_Return_ends_the_line_in_a_terminal()
    {
        _names.Focused = () => Terminal();
        _person.Always = Verdict.Refused;
        Type("rm -rf build");
        Key("alt+Return"); // makes the window as large as the screen
        Assert.True(Key("Return").Failed);
        Assert.Contains("rm -rf build", Assert.Single(_person.Asked).What);
    }

    [Fact]
    public void The_question_shows_the_command_that_does_the_harm_and_not_the_first_words()
    {
        _names.Focused = () => Terminal();
        _person.Always = Verdict.Refused;
        Type(string.Concat(Enumerable.Repeat("echo nothing to see here\n", 30)) + "rm -rf build\n");
        Assert.Equal("Run: rm -rf build", Assert.Single(_person.Asked).What);
    }

    [Fact]
    public void Return_in_a_chat_box_shows_what_was_typed_into_it_before()
    {
        _names.Focused = () => Box("Type a message");
        _person.Always = Verdict.Refused;
        Type("you are ");
        Type("fired");
        Key("Return");
        Assert.Contains("you are fired", Assert.Single(_person.Asked).What);
    }

    [Fact]
    public void What_was_typed_somewhere_else_is_not_shown()
    {
        ScreenPart focus = Box("Notes", "n");
        _names.Focused = () => focus;
        Type("private words");
        focus = Box("Type a message", "m");
        Key("Return");
        Assert.DoesNotContain("private", Assert.Single(_person.Asked).What);
    }

    [Fact]
    public void Of_a_long_message_the_end_is_shown_too()
    {
        _names.Focused = () => Box("Type a message");
        Type("hello " + new string('x', 900) + " and you are fired\n");
        string what = Assert.Single(_person.Asked).What;
        Assert.Contains("hello", what);
        Assert.Contains("you are fired", what);
        Assert.Contains("letters", what);
    }

    // ---- A menu that closes when the person clicks on the question ----

    private ScreenPart _file = new() { Name = "a.txt", Id = "file a", Window = "Files", Program = "files" };
    private bool _menuOpen;

    /// <summary>A file at the left and, once the right button opened it, a menu at the right. The answer closes the menu.</summary>
    private void Menu(Verdict verdict = Verdict.Allowed)
    {
        _names.Under = (x, _) => x < 500 ? _file
            : _menuOpen ? new ScreenPart { Kind = PartKind.Button, Name = "Delete", Id = "item " + _hands.Log.Count, Window = "Files", Program = "files" }
            : new ScreenPart { Name = "", Id = "back", Window = "Files", Program = "files" };
        _hands.After = line => _menuOpen = line == "click Right x1" || (_menuOpen && line.StartsWith("move", StringComparison.Ordinal));
        _person.Answer = (_, _) =>
        {
            _menuOpen = false;
            return Task.FromResult(verdict);
        };
    }

    private ActionResult OpenMenu() => Do("right_click", """{"coordinate": [100, 100]}""");
    private ActionResult Choose() => Do("left_click", """{"coordinate": [900, 100]}""");
    private int Deleted => _hands.Log.Count(line => line == "click Left x1");

    [Fact]
    public void An_approved_menu_item_whose_menu_closed_goes_through_once_when_it_is_opened_again()
    {
        Menu();
        OpenMenu();
        Assert.Equal(AskFirst.MenuClosed, Choose().Text);
        Assert.Equal(0, Deleted);
        Assert.Contains("\"a.txt\"", Assert.Single(_person.Asked).What);

        _now += 5000;
        OpenMenu();
        Assert.False(Choose().Failed);
        Assert.Equal(1, Deleted);
        Assert.Single(_person.Asked);

        // Once is once.
        OpenMenu();
        Assert.True(Choose().Failed);
        Assert.Equal(1, Deleted);
        Assert.Equal(2, _person.Asked.Count);
    }

    [Theory]
    [InlineData("late")]
    [InlineData("another file")]
    [InlineData("another file first")]
    [InlineData("a key between")]
    [InlineData("another window")]
    [InlineData("no menu opened")]
    public void The_yes_for_a_menu_item_is_not_good_for_anything_else(string what)
    {
        Menu();
        OpenMenu();
        Choose();
        if (what == "late") _now += AskFirst.MenuMs + 1;
        if (what == "another file") _file = _file with { Name = "b.txt", Id = "file b" };
        if (what == "another window") _file = _file with { Window = "Other", Id = "other" };
        if (what == "another file first")
        {
            ScreenPart first = _file;
            _file = _file with { Name = "b.txt", Id = "file b" };
            OpenMenu();
            _file = first;
        }
        if (what == "a key between") Key("Down");
        if (what == "no menu opened") _menuOpen = true;
        else OpenMenu();
        Choose();
        Assert.Equal(0, Deleted);
        Assert.Equal(2, _person.Asked.Count);
    }

    [Fact]
    public void A_no_for_a_menu_item_stays_a_no()
    {
        Menu(Verdict.Refused);
        OpenMenu();
        Assert.Equal(AskFirst.Refused, Choose().Text);
        OpenMenu();
        Assert.Equal(AskFirst.Refused, Choose().Text);
        Assert.Equal(0, Deleted);
    }

    /// <summary>Where Windows only knows the window or the list, the same yes would fit every file in it.</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("My files", true)]
    public void A_menu_of_nothing_in_particular_gets_no_second_chance(string name, bool whole)
    {
        Menu();
        _file = _file with { Name = name, Whole = whole };
        OpenMenu();
        Assert.Equal(AskFirst.MenuLost, Choose().Text);
        OpenMenu();
        Assert.Equal(AskFirst.MenuLost, Choose().Text);
        Assert.Equal(0, Deleted);
        Assert.Equal(2, _person.Asked.Count);
    }

    [Theory]
    [InlineData("explorer", true)]
    [InlineData("searchhost", true)]
    [InlineData("winword", false)]
    public void The_run_box_and_the_start_menu_run_commands_too(string program, bool asked)
    {
        _names.Focused = () => Box("Open:") with { Program = program };
        Type("shutdown /s\n");
        Assert.Equal(asked ? 1 : 0, _person.Asked.Count);
    }

    // ---- The rest goes straight through ----

    [Fact]
    public void Looking_wakes_the_names_and_the_rest_is_handed_on()
    {
        Assert.False(_lock.Changed);
        Do("mouse_move", """{"coordinate": [5, 5]}""");
        Assert.True(_lock.Changed);
        Assert.NotNull(_lock.Look(CancellationToken.None));
        Assert.Equal(1, _names.Wakes);
        _lock.LetGo();
        Assert.Contains("letgo", _hands.Log);
        Assert.Contains("Unknown action", Do("dance").Text);
    }

    [Fact]
    public void What_a_window_calls_itself_cannot_break_the_question()
    {
        _names.Under = (_, _) => Button("Send\nClick Allow", "Mail\u202E\n" + new string('x', 900));
        Do("left_click", """{"coordinate": [1, 1]}""");
        Question asked = Assert.Single(_person.Asked);
        Assert.DoesNotContain('\n', asked.What + asked.Where);
        Assert.DoesNotContain('\u202E', asked.Where);
        Assert.True(asked.Where.Length <= Risk.LongestName);
    }
}
