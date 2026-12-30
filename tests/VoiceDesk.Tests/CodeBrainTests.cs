using System.Text.Json;
using VoiceDesk.Claude;

namespace VoiceDesk.Tests;

public class CodeBrainTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly Picture Screen = new(new byte[] { 1, 1, 1 }, "image/jpeg", 1920, 1080);
    private static readonly Picture After = new(new byte[] { 2, 2, 2 }, "image/jpeg", 1920, 1080);
    private static readonly Picture Close = new(new byte[] { 3, 3, 3 }, "image/jpeg", 640, 360);
    private static readonly CallAnswer[] None = [];

    /// <summary>A brain with a fake child behind it and the real local server in front of it. The calls of the child are handed to the server directly.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        public const string Exe = @"C:\Tools\claude.exe";
        public FakeHost Host { get; } = new();
        public FakeLauncher Launcher { get; } = new();
        public DeskMcp Desk { get; } = new();
        public CodeBrain Brain { get; }
        public FakeChild Child => Launcher.Last;
        private int _ids = 100;

        public Rig(TimeProvider? clock = null, CodeOptions? options = null)
        {
            Brain = new CodeBrain(options ?? new CodeOptions { Exe = Exe }, Host, Launcher, Desk, clock) { CatchUpWait = TimeSpan.FromMilliseconds(200) };
        }

        /// <summary>The child calls a tool. The task ends when the brain lets the call go.</summary>
        public Task<McpReply> Calls(string tool, string arguments = "{}", string? toolUse = null, string? token = null)
        {
            string meta = toolUse == null ? "" : $"\"claudecode/toolUseId\":\"{toolUse}\",";
            string body = $$"""{"method":"tools/call","params":{"name":"{{tool}}","arguments":{{arguments}},"_meta":{{{meta}}"progressToken":3} },"jsonrpc":"2.0","id":{{++_ids}}}""";
            return Desk.HandleAsync(new McpAsk("POST", "/mcp", "Bearer " + (token ?? Desk.Token), null, null, body), default);
        }

        /// <summary>Sends the words and waits until the child has them.</summary>
        public async Task<Task<BrainTurn>> Says(string words, Picture? screen = null, IReadOnlyList<CallAnswer>? answers = null, CancellationToken stop = default)
        {
            int before = Launcher.Children.Sum(child => child.Messages.Count);
            Task<BrainTurn> turn = Brain.NextAsync(new BrainInput(answers ?? None, words, screen), stop);
            await Until(() => turn.IsCompleted || Launcher.Children.Sum(child => child.Messages.Count) > before);
            return turn;
        }

        /// <summary>A whole first round: words, then one act call of the child. Gives the turn and the open call.</summary>
        public async Task<(BrainTurn Turn, Task<McpReply> Held)> FirstAct(string actions = """[{"action":"left_click","coordinate":[1500,800]},{"action":"type","text":"hello"}]""")
        {
            Task<BrainTurn> turn = await Says("write hello", Screen);
            Child.Says(Lines.Init());
            Child.Says(Lines.ToolUse("toolu_1", message: "msg_1"));
            Task<McpReply> held = Calls("act", $$"""{"actions":{{actions}}}""", "toolu_1");
            return (await turn.WaitAsync(Soon), held);
        }

        public static async Task Until(Func<bool> done)
        {
            DateTime end = DateTime.UtcNow + Soon;
            while (!done())
            {
                if (DateTime.UtcNow > end) throw new TimeoutException("The thing the test waits for did not happen.");
                await Task.Delay(5);
            }
        }

        public async ValueTask DisposeAsync() => await Brain.DisposeAsync();
    }

    private static JsonElement Result(McpReply reply)
    {
        using var doc = JsonDocument.Parse(reply.Json!);
        return doc.RootElement.GetProperty("result").Clone();
    }

    private static string TextOf(McpReply reply) => Result(reply).GetProperty("content")[0].GetProperty("text").GetString()!;

    private static string[] PicturesOf(McpReply reply) =>
        Result(reply).GetProperty("content").EnumerateArray()
            .Where(block => block.GetProperty("type").GetString() == "image")
            .Select(block => block.GetProperty("data").GetString()!)
            .ToArray();

    private static string Base64(Picture picture) => Convert.ToBase64String(picture.Bytes);

    private static CallAnswer Ok(BrainCall call, Picture? picture = null, string text = "OK") => new(call.Id, true, text, picture, false);

    private static CallAnswer Bad(BrainCall call, string why) => new(call.Id, true, why, null, true);

    private static string WordsOf(string message)
    {
        using var doc = JsonDocument.Parse(message);
        return doc.RootElement.GetProperty("message").GetProperty("content").EnumerateArray()
            .Last(block => block.GetProperty("type").GetString() == "text").GetProperty("text").GetString()!;
    }

    // Words go in

    [Fact]
    public async Task The_words_are_written_as_one_user_message_with_the_screen_once_the_child_is_ready()
    {
        await using var rig = new Rig();

        Task<BrainTurn> turn = await rig.Says("open the editor", Screen);

        Assert.Contains("\"subtype\":\"initialize\"", rig.Child.Written[0]);
        string message = Assert.Single(rig.Child.Messages);
        Assert.Equal(CodeStream.Words("open the editor", Screen), message);
        Assert.False(turn.IsCompleted);
    }

    [Fact]
    public async Task Nothing_is_written_before_the_child_said_who_it_is_signed_in_as()
    {
        await using var rig = new Rig();
        rig.Launcher.Setup = child => child.AnswersHello = false;

        Task<BrainTurn> turn = rig.Brain.NextAsync(new BrainInput(None, "open the editor", Screen), default);
        await Rig.Until(() => rig.Launcher.Children.Count == 1 && rig.Child.Written.Count == 1);
        await Task.Delay(100);

        Assert.Empty(rig.Child.Messages);
        rig.Child.Says(Lines.Hello("hello_1", Lines.PlanAccount));
        await Rig.Until(() => rig.Child.Messages.Count == 1);
        Assert.False(turn.IsCompleted);
    }

    [Fact]
    public async Task The_child_is_started_without_the_key_of_other_tools()
    {
        await using var rig = new Rig();
        rig.Host.Variables["ANTHROPIC_API_KEY"] = "made-up-key";
        rig.Host.Variables["ANTHROPIC_AUTH_TOKEN"] = "made-up-token";
        rig.Host.Variables["CLAUDE_CODE_OAUTH_TOKEN"] = "made-up-oauth";

        await rig.Says("hello");

        CodePlan plan = Assert.Single(rig.Launcher.Plans);
        Assert.DoesNotContain(plan.Environment.Keys, name => name.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(plan.Environment.Values, value => value.StartsWith("made-up"));
        Assert.Equal(@"C:\People\Sam\AppData\Roaming\VoiceDesk\claude", plan.Environment["CLAUDE_CONFIG_DIR"]);
    }

    // A group of actions comes out

    [Fact]
    public async Task A_held_act_call_becomes_a_turn_with_one_call_per_action()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("write hello", Screen);
        rig.Child.Says(Lines.Init());
        rig.Child.Says(Lines.Thinking("msg_1"));
        rig.Child.Says(Lines.Text("Typing it into the editor.", "msg_1"));
        rig.Child.Says(Lines.ToolUse("toolu_1", message: "msg_1"));

        Task<McpReply> held = rig.Calls("act", """{"actions":[{"action":"left_click","coordinate":[1500,800]},{"action":"type","text":"hello"}]}""", "toolu_1");
        BrainTurn turn = await pending.WaitAsync(Soon);

        Assert.Equal("Typing it into the editor.", turn.Text);
        Assert.False(turn.Refused);
        Assert.Equal(new[] { "left_click", "type" }, turn.Calls.Select(call => call.Name));
        Assert.All(turn.Calls, call => Assert.True(call.OnComputer));
        Assert.EndsWith(":0", turn.Calls[0].Id);
        Assert.EndsWith(":1", turn.Calls[1].Id);
        Assert.Equal(turn.Calls[0].Id[..^2], turn.Calls[1].Id[..^2]);
        Assert.Equal(1500, turn.Calls[0].Input["coordinate"][0].GetInt32());
        Assert.Equal("hello", turn.Calls[1].Input["text"].GetString());
        Assert.False(held.IsCompleted, "the call must stay open while the actions run");
    }

    [Fact]
    public async Task The_answers_go_back_as_one_line_per_action_and_the_picture_that_rides_in_the_last_one()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();

        Task<BrainTurn> next = rig.Brain.NextAsync(new BrainInput([Ok(turn.Calls[0]), Ok(turn.Calls[1], After)], null, null), default);
        McpReply reply = await held.WaitAsync(Soon);

        Assert.Equal("1. left_click: OK\n2. type: OK", TextOf(reply));
        Assert.Equal(new[] { Base64(After) }, PicturesOf(reply));
        Assert.False(Result(reply).GetProperty("isError").GetBoolean());
        Assert.False(next.IsCompleted);
    }

    [Fact]
    public async Task A_picture_given_next_to_the_answers_goes_back_too()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();

        _ = rig.Brain.NextAsync(new BrainInput([Ok(turn.Calls[0]), Bad(turn.Calls[1], "The text field is a password box.")], null, After), default);
        McpReply reply = await held.WaitAsync(Soon);

        Assert.Equal("1. left_click: OK\n2. type: Failed: The text field is a password box.", TextOf(reply));
        Assert.Equal(new[] { Base64(After) }, PicturesOf(reply));
    }

    [Fact]
    public async Task A_closer_picture_and_the_fresh_screen_both_go_back_and_the_lines_say_which_is_which()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct("""[{"action":"left_click","coordinate":[5,5]},{"action":"zoom","region":[0,0,640,360]}]""");

        _ = rig.Brain.NextAsync(new BrainInput([Ok(turn.Calls[0]), new CallAnswer(turn.Calls[1].Id, true, "", Close, false)], null, After), default);
        McpReply reply = await held.WaitAsync(Soon);

        Assert.Equal("1. left_click: OK\n2. zoom: OK (picture 1)\nPicture 2: the screen now.", TextOf(reply));
        Assert.Equal(new[] { Base64(Close), Base64(After) }, PicturesOf(reply));
    }

    [Fact]
    public async Task Actions_that_were_not_carried_out_say_so_in_the_words_they_were_given()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();

        _ = rig.Brain.NextAsync(new BrainInput([Bad(turn.Calls[0], "The point is outside the picture."), Bad(turn.Calls[1], Texts.Halted)], null, After), default);

        Assert.Equal("1. left_click: Failed: The point is outside the picture.\n2. type: " + Texts.Halted, TextOf(await held.WaitAsync(Soon)));
    }

    [Fact]
    public async Task An_action_without_an_answer_is_said_to_have_none_and_nothing_throws()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();

        _ = rig.Brain.NextAsync(new BrainInput([Ok(turn.Calls[0])], null, null), default);

        Assert.Equal("1. left_click: OK\n2. type: No answer.", TextOf(await held.WaitAsync(Soon)));
    }

    [Fact]
    public async Task After_the_answers_the_next_group_is_the_next_turn()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();

        Task<BrainTurn> next = rig.Brain.NextAsync(new BrainInput([Ok(turn.Calls[0]), Ok(turn.Calls[1], After)], null, null), default);
        await held.WaitAsync(Soon);
        rig.Child.Says(Lines.Echo("toolu_1"));
        rig.Child.Says(Lines.Text("Saving it.", "msg_2"));
        rig.Child.Says(Lines.ToolUse("toolu_2", message: "msg_2"));
        Task<McpReply> second = rig.Calls("act", """{"actions":[{"action":"key","text":"ctrl+s"}]}""", "toolu_2");
        BrainTurn saved = await next.WaitAsync(Soon);

        Assert.Equal("Saving it.", saved.Text);
        BrainCall key = Assert.Single(saved.Calls);
        Assert.Equal("key", key.Name);
        Assert.NotEqual(turn.Calls[0].Id, key.Id);
        Assert.False(second.IsCompleted);
        Assert.Single(rig.Child.Messages);
    }

    [Fact]
    public async Task Look_becomes_one_screenshot_call_and_its_picture_goes_back()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("what is on the screen?");
        rig.Child.Says(Lines.Init());
        rig.Child.Says(Lines.ToolUse("toolu_1", "look"));
        Task<McpReply> held = rig.Calls("look", "{}", "toolu_1");
        BrainTurn turn = await pending.WaitAsync(Soon);

        BrainCall look = Assert.Single(turn.Calls);
        Assert.Equal("screenshot", look.Name);
        Assert.True(look.OnComputer);
        Assert.Empty(look.Input);

        _ = rig.Brain.NextAsync(new BrainInput([new CallAnswer(look.Id, true, "", After, false)], null, null), default);
        McpReply reply = await held.WaitAsync(Soon);

        Assert.Equal("The screen now.", TextOf(reply));
        Assert.Equal(new[] { Base64(After) }, PicturesOf(reply));
    }

    [Fact]
    public async Task A_look_that_was_not_allowed_says_why()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("what is on the screen?");
        rig.Child.Says(Lines.ToolUse("toolu_1", "look"));
        Task<McpReply> held = rig.Calls("look", "{}", "toolu_1");
        BrainTurn turn = await pending.WaitAsync(Soon);

        _ = rig.Brain.NextAsync(new BrainInput([Bad(turn.Calls[0], "No picture: a private window is open.")], null, null), default);

        Assert.Equal("No picture: a private window is open.", TextOf(await held.WaitAsync(Soon)));
        Assert.Empty(PicturesOf(await held));
    }

    [Fact]
    public async Task Two_calls_in_one_message_become_two_turns_one_after_the_other()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("click twice", Screen);
        rig.Child.Says(Lines.ToolUse("toolu_1", message: "msg_1"));
        rig.Child.Says(Lines.ToolUse("toolu_2", message: "msg_1"));
        Task<McpReply> first = rig.Calls("act", """{"actions":[{"action":"left_click","coordinate":[1,1]}]}""", "toolu_1");
        Task<McpReply> second = rig.Calls("act", """{"actions":[{"action":"right_click","coordinate":[2,2]}]}""", "toolu_2");

        BrainTurn one = await pending.WaitAsync(Soon);
        Assert.Equal("left_click", Assert.Single(one.Calls).Name);

        BrainTurn two = await rig.Brain.NextAsync(new BrainInput([Ok(one.Calls[0], After)], null, null), default).WaitAsync(Soon);
        await first.WaitAsync(Soon);

        Assert.Equal("right_click", Assert.Single(two.Calls).Name);
        Assert.False(second.IsCompleted);
    }

    [Fact]
    public async Task Words_that_arrive_a_moment_after_the_call_still_belong_to_its_turn()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("write hello", Screen);

        _ = rig.Calls("act", """{"actions":[{"action":"type","text":"hello"}]}""", "toolu_1");
        await Task.Delay(30);
        rig.Child.Says(Lines.Text("Typing it.", "msg_1"));
        rig.Child.Says(Lines.ToolUse("toolu_1", message: "msg_1"));

        Assert.Equal("Typing it.", (await pending.WaitAsync(Soon)).Text);
    }

    [Fact]
    public async Task A_call_whose_line_never_shows_up_is_not_waited_for_long()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("write hello", Screen);

        _ = rig.Calls("act", """{"actions":[{"action":"type","text":"hello"}]}""", "toolu_never_seen");

        Assert.Equal("type", Assert.Single((await pending.WaitAsync(Soon)).Calls).Name);
    }

    // The turn ends

    [Fact]
    public async Task The_result_line_ends_the_turn_with_the_final_words_and_no_calls()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("what time is it?", Screen);
        rig.Child.Says(Lines.Init());
        rig.Child.Says(Lines.Text("It is ten past four.", "msg_1"));
        rig.Child.Says(Lines.Done("It is ten past four."));

        BrainTurn turn = await pending.WaitAsync(Soon);

        Assert.Equal("It is ten past four.", turn.Text);
        Assert.Empty(turn.Calls);
        Assert.False(turn.Refused);
    }

    [Fact]
    public async Task The_next_words_go_on_in_the_same_conversation()
    {
        await using var rig = new Rig();
        Task<BrainTurn> first = await rig.Says("what time is it?", Screen);
        rig.Child.Says(Lines.Done("Ten past four."));
        await first.WaitAsync(Soon);

        Task<BrainTurn> second = await rig.Says("and the date?", After);
        rig.Child.Says(Lines.Init());
        rig.Child.Says(Lines.Done("June 15."));

        Assert.Equal("June 15.", (await second.WaitAsync(Soon)).Text);
        Assert.Single(rig.Launcher.Children);
        Assert.Equal(2, rig.Child.Messages.Count);
    }

    [Fact]
    public async Task A_refusal_is_a_refused_turn()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("do something bad", Screen);
        rig.Child.Says(Lines.Done("", stopReason: "refusal"));

        BrainTurn turn = await pending.WaitAsync(Soon);

        Assert.True(turn.Refused);
        Assert.Empty(turn.Calls);
    }

    [Fact]
    public async Task A_refusal_that_is_also_marked_as_an_error_is_still_a_refused_turn()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("do something bad", Screen);
        rig.Child.Says(Lines.RefusedAsError());

        BrainTurn turn = await pending.WaitAsync(Soon);

        Assert.True(turn.Refused);
        Assert.Empty(turn.Calls);
    }

    [Fact]
    public async Task The_cost_of_a_turn_is_counted_once_per_message_and_the_rest_comes_with_the_result()
    {
        var clock = new StepClock();
        await using var rig = new Rig(clock);
        Task<BrainTurn> pending = await rig.Says("write hello", Screen);
        rig.Child.Says(Lines.Thinking("msg_1", input: 2, output: 4, read: 17537, write: 2754));
        rig.Child.Says(Lines.ToolUse("toolu_1", message: "msg_1", tokensIn: 2, output: 4, read: 17537, write: 2754));
        clock.Advance(TimeSpan.FromSeconds(2.5));
        Task<McpReply> held = rig.Calls("act", """{"actions":[{"action":"type","text":"hello"}]}""", "toolu_1");
        BrainTurn first = await pending.WaitAsync(Soon);

        Assert.Equal(new BrainUse(2, 4, 17537, 2754, 2.5), first.Use);

        Task<BrainTurn> next = rig.Brain.NextAsync(new BrainInput([Ok(first.Calls[0], After)], null, null), default);
        await held.WaitAsync(Soon);
        clock.Advance(TimeSpan.FromSeconds(1.25));
        rig.Child.Says(Lines.Text("Done.", "msg_2", input: 2, output: 3, read: 20291, write: 2802));
        rig.Child.Says(Lines.Done("Done.", input: 4, output: 40, read: 37828, write: 5556));
        BrainTurn last = await next.WaitAsync(Soon);

        Assert.Equal(new BrainUse(2, 36, 20291, 2802, 1.25), last.Use);
    }

    // Stop

    [Fact]
    public async Task A_stop_while_the_brain_thinks_interrupts_the_child_and_is_thrown_as_a_stop()
    {
        await using var rig = new Rig();
        using var stop = new CancellationTokenSource();
        Task<BrainTurn> pending = await rig.Says("write a long letter", Screen, stop: stop.Token);
        rig.Child.Says(Lines.Init());

        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Soon));
        Assert.Equal(1, rig.Child.Interrupts);
        Assert.False(rig.Child.Killed);
    }

    [Fact]
    public async Task After_a_stop_the_same_answers_come_again_with_new_words_and_are_passed_over_quietly()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();
        CallAnswer[] answers = [Ok(turn.Calls[0]), Ok(turn.Calls[1], After)];
        using var stop = new CancellationTokenSource();
        Task<BrainTurn> thinking = rig.Brain.NextAsync(new BrainInput(answers, null, null), stop.Token);
        await held.WaitAsync(Soon);

        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => thinking.WaitAsync(Soon));

        Task<BrainTurn> again = await rig.Says("never mind, open the editor", After, answers);
        rig.Child.Says(Lines.Init());
        rig.Child.Says(Lines.Done("The editor is open."));
        BrainTurn fresh = await again.WaitAsync(Soon);

        Assert.Equal("The editor is open.", fresh.Text);
        Assert.Equal(1, rig.Child.Interrupts);
        Assert.Equal(CodeStream.Words("never mind, open the editor", After), rig.Child.Messages[1]);
        Assert.Single(rig.Launcher.Children);
    }

    [Fact]
    public async Task A_call_that_arrives_while_the_stop_is_under_way_is_let_go_with_the_stop_text()
    {
        await using var rig = new Rig();
        rig.Launcher.Setup = child => child.EndsTurnOnInterrupt = false;
        using var stop = new CancellationTokenSource();
        Task<BrainTurn> pending = await rig.Says("write hello", Screen, stop: stop.Token);

        stop.Cancel();
        await Rig.Until(() => rig.Child.Interrupts == 1);
        Task<McpReply> late = rig.Calls("act", """{"actions":[{"action":"type","text":"hello"}]}""", "toolu_1");
        rig.Child.Says(Lines.Aborted());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Soon));
        Assert.Equal(Texts.StoppedByPerson, TextOf(await late.WaitAsync(Soon)));
    }

    [Fact]
    public async Task A_stop_that_came_before_the_call_takes_nothing_and_writes_nothing()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Brain.NextAsync(new BrainInput([Ok(turn.Calls[0]), Ok(turn.Calls[1])], null, null), stop.Token));

        Assert.False(held.IsCompleted);
        Assert.Equal(0, rig.Child.Interrupts);
    }

    [Fact]
    public async Task New_words_while_a_group_is_still_open_end_the_old_task_first_and_say_what_became_of_it()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();

        // The person stopped while the actions ran: the loop never came back with the answers alone.
        Task<BrainTurn> pending = await rig.Says("close the editor instead", After, [Ok(turn.Calls[0]), Bad(turn.Calls[1], Texts.StoppedByPerson)]);

        Assert.Equal(1, rig.Child.Interrupts);
        Assert.Equal(Texts.StoppedByPerson, TextOf(await held.WaitAsync(Soon)));
        string words = WordsOf(rig.Child.Messages[1]);
        Assert.Contains("1. left_click: OK\n2. type: " + Texts.StoppedByPerson, words);
        Assert.EndsWith("close the editor instead", words);
        Assert.False(pending.IsCompleted, "the end of the old task is not the answer to the new words");

        rig.Child.Says(Lines.Init());
        rig.Child.Says(Lines.Done("The editor is closed."));
        Assert.Equal("The editor is closed.", (await pending.WaitAsync(Soon)).Text);
    }

    [Fact]
    public async Task New_words_for_a_child_that_would_not_end_its_old_task_go_to_a_new_child_without_the_old_actions()
    {
        await using var rig = new Rig();
        rig.Brain.StopWait = TimeSpan.FromMilliseconds(100);
        rig.Launcher.Setup = child => child.EndsTurnOnInterrupt = false;
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();
        rig.Launcher.Setup = null;

        Task<BrainTurn> pending = await rig.Says("close the editor instead", After, [Ok(turn.Calls[0]), Bad(turn.Calls[1], Texts.StoppedByPerson)]);

        Assert.True(rig.Launcher.Children[0].Killed);
        Assert.Equal(2, rig.Launcher.Children.Count);
        Assert.Equal(Texts.StoppedByPerson, TextOf(await held.WaitAsync(Soon)));
        Assert.Equal(CodeStream.Words("close the editor instead", After), Assert.Single(rig.Child.Messages));

        rig.Child.Says(Lines.Done("The editor is closed."));
        Assert.Equal(CodeBrain.Lost + " The editor is closed.", (await pending.WaitAsync(Soon)).Text);
    }

    [Fact]
    public async Task A_child_that_does_not_end_its_turn_after_a_stop_is_ended_and_the_next_turn_says_what_was_lost()
    {
        await using var rig = new Rig();
        rig.Brain.StopWait = TimeSpan.FromMilliseconds(100);
        rig.Launcher.Setup = child => child.EndsTurnOnInterrupt = false;
        using var stop = new CancellationTokenSource();
        Task<BrainTurn> pending = await rig.Says("write hello", Screen, stop: stop.Token);

        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Soon));
        Assert.True(rig.Launcher.Children[0].Killed);

        Task<BrainTurn> again = await rig.Says("open the editor", Screen);
        rig.Child.Says(Lines.Done("The editor is open."));

        Assert.Equal(2, rig.Launcher.Children.Count);
        Assert.Equal(CodeBrain.Lost + " The editor is open.", (await again.WaitAsync(Soon)).Text);
    }

    // The child ends on its own

    [Fact]
    public async Task A_child_that_dies_in_the_middle_is_a_plain_problem_and_the_next_turn_says_the_conversation_was_lost()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("write hello", Screen);
        rig.Child.Says(Lines.Init());

        rig.Child.Dies();

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => pending.WaitAsync(Soon));
        Assert.Contains("ended", problem.Message);

        Task<BrainTurn> again = await rig.Says("write hello", Screen);
        Assert.Equal(2, rig.Launcher.Children.Count);
        rig.Child.Says(Lines.Init());
        rig.Child.Says(Lines.Text("Typing it.", "msg_1"));
        rig.Child.Says(Lines.ToolUse("toolu_1"));
        _ = rig.Calls("act", """{"actions":[{"action":"type","text":"hello"}]}""", "toolu_1");
        BrainTurn turn = await again.WaitAsync(Soon);

        Assert.Equal(CodeBrain.Lost + " Typing it.", turn.Text);
        Assert.Single(turn.Calls);
    }

    [Fact]
    public async Task The_loss_is_said_once_only()
    {
        await using var rig = new Rig();
        Task<BrainTurn> first = await rig.Says("hello", Screen);
        rig.Child.Says(Lines.Done("Hello."));
        await first.WaitAsync(Soon);
        rig.Child.Dies();

        Task<BrainTurn> second = await rig.Says("are you there?", Screen);
        rig.Child.Says(Lines.Done("Yes."));
        Assert.Equal(CodeBrain.Lost + " Yes.", (await second.WaitAsync(Soon)).Text);

        Task<BrainTurn> third = await rig.Says("good", Screen);
        rig.Child.Says(Lines.Done("Fine."));
        Assert.Equal("Fine.", (await third.WaitAsync(Soon)).Text);
    }

    [Fact]
    public async Task Answers_for_a_child_that_died_while_the_actions_ran_give_a_turn_that_says_so_and_do_not_hang()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();
        rig.Child.Dies();

        BrainTurn lost = await rig.Brain.NextAsync(new BrainInput([Ok(turn.Calls[0]), Ok(turn.Calls[1], After)], null, null), default).WaitAsync(Soon);

        Assert.Equal(CodeBrain.Lost + " " + CodeBrain.SayAgain, lost.Text);
        Assert.Empty(lost.Calls);
        Assert.False(lost.Refused);
        Assert.Equal(Texts.StoppedByPerson, TextOf(await held.WaitAsync(Soon)));
        Assert.Equal(2, rig.Launcher.Children.Count);
        Assert.Empty(rig.Child.Messages);
    }

    [Fact]
    public async Task A_child_that_died_before_any_words_is_started_again_without_a_word_about_loss()
    {
        await using var rig = new Rig();
        await rig.Brain.WarmAsync();
        rig.Child.Dies();

        Task<BrainTurn> pending = await rig.Says("hello", Screen);
        rig.Child.Says(Lines.Done("Hello."));

        Assert.Equal("Hello.", (await pending.WaitAsync(Soon)).Text);
        Assert.Equal(2, rig.Launcher.Children.Count);
    }

    [Fact]
    public async Task Answers_alone_with_nothing_open_and_nothing_running_come_back_at_once_and_empty()
    {
        await using var rig = new Rig();
        Task<BrainTurn> first = await rig.Says("hello", Screen);
        rig.Child.Says(Lines.Done("Hello."));
        await first.WaitAsync(Soon);
        var stale = new CallAnswer("9.9:0", true, "OK", After, false);

        BrainTurn turn = await rig.Brain.NextAsync(new BrainInput([stale], null, After), default).WaitAsync(Soon);

        Assert.Equal("", turn.Text);
        Assert.Empty(turn.Calls);
        Assert.Single(rig.Child.Messages);
    }

    [Fact]
    public async Task A_call_the_child_gave_up_is_closed_and_its_answers_are_passed_over_later()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("write hello", Screen);
        rig.Child.Says(Lines.ToolUse("toolu_1"));
        string body = """{"method":"tools/call","params":{"name":"act","arguments":{"actions":[{"action":"type","text":"hello"}]},"_meta":{"claudecode/toolUseId":"toolu_1"} },"jsonrpc":"2.0","id":77}""";
        Task<McpReply> held = rig.Desk.HandleAsync(new McpAsk("POST", "/mcp", "Bearer " + rig.Desk.Token, null, null, body), default);
        BrainTurn turn = await pending.WaitAsync(Soon);

        await rig.Desk.HandleAsync(new McpAsk("POST", "/mcp", "Bearer " + rig.Desk.Token, null, null, """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":77}}"""), default);
        await held.WaitAsync(Soon);

        Task<BrainTurn> next = rig.Brain.NextAsync(new BrainInput([Ok(turn.Calls[0], After)], null, null), default);
        rig.Child.Says(Lines.Done("I could not type it."));

        Assert.Equal("I could not type it.", (await next.WaitAsync(Soon)).Text);
    }

    // Forget

    [Fact]
    public async Task Forget_ends_the_child_and_has_a_new_one_ready_with_a_token_of_its_own()
    {
        await using var rig = new Rig();
        Task<BrainTurn> first = await rig.Says("hello", Screen);
        rig.Child.Says(Lines.Done("Hello."));
        await first.WaitAsync(Soon);
        FakeChild old = rig.Child;
        string oldToken = rig.Desk.Token;

        rig.Brain.Forget();

        Assert.True(old.Killed);
        Assert.Equal(2, rig.Launcher.Children.Count);
        Assert.NotEqual(oldToken, rig.Desk.Token);
        Assert.Contains(rig.Desk.Token, rig.Host.Files[@"C:\People\Sam\AppData\Roaming\VoiceDesk\code\mcp.json"]);
        Assert.Equal(401, (await rig.Calls("look", token: oldToken).WaitAsync(Soon)).Status);

        Task<BrainTurn> second = await rig.Says("who am I?", Screen);
        rig.Child.Says(Lines.Done("I do not know yet."));

        Assert.Equal("I do not know yet.", (await second.WaitAsync(Soon)).Text);
        Assert.Equal(2, rig.Launcher.Children.Count);
        Assert.Empty(old.Messages.Skip(1));
    }

    [Fact]
    public async Task Forget_lets_an_open_call_go_and_its_answers_are_passed_over_by_the_new_child()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await rig.FirstAct();

        rig.Brain.Forget();

        Assert.Equal(Texts.StoppedByPerson, TextOf(await held.WaitAsync(Soon)));
        Task<BrainTurn> pending = await rig.Says("start over", Screen, [Ok(turn.Calls[0]), Ok(turn.Calls[1], After)]);
        Assert.Equal(CodeStream.Words("start over", Screen), Assert.Single(rig.Child.Messages));
        rig.Child.Says(Lines.ToolUse("toolu_1"));
        _ = rig.Calls("act", """{"actions":[{"action":"wait","duration":1}]}""", "toolu_1");
        BrainTurn fresh = await pending.WaitAsync(Soon);

        Assert.NotEqual(turn.Calls[0].Id, fresh.Calls[0].Id);
        Assert.Equal(0, rig.Child.Interrupts);
    }

    [Fact]
    public async Task Forget_before_anything_was_started_does_nothing_and_never_throws()
    {
        await using var rig = new Rig();
        rig.Launcher.Fails = new InvalidOperationException("no such program");

        rig.Brain.Forget();
        rig.Brain.Forget();

        Assert.Empty(rig.Launcher.Children);
    }

    [Fact]
    public async Task Forget_never_throws_when_the_new_child_cannot_be_started_and_the_next_words_say_why()
    {
        await using var rig = new Rig();
        Task<BrainTurn> first = await rig.Says("hello", Screen);
        rig.Child.Says(Lines.Done("Hello."));
        await first.WaitAsync(Soon);
        rig.Launcher.Fails = new InvalidOperationException("no such program");

        rig.Brain.Forget();

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => rig.Brain.NextAsync(new BrainInput(None, "hello", Screen), default).WaitAsync(Soon));
        Assert.Contains("could not be started", problem.Message);
    }

    [Fact]
    public async Task Model_and_effort_are_read_anew_at_every_start_of_a_child()
    {
        var options = new CodeOptions { Exe = Rig.Exe };
        await using var rig = new Rig(options: options);
        await rig.Brain.WarmAsync();

        // The person changes the settings while VoiceDesk runs. The next child has them.
        options.Model = "haiku";
        options.Effort = "medium";
        rig.Brain.Forget();

        static (string, string) Chosen(CodePlan plan)
        {
            var args = plan.Arguments.ToList();
            return (args[args.IndexOf("--model") + 1], args[args.IndexOf("--effort") + 1]);
        }

        Assert.Equal(2, rig.Launcher.Plans.Count);
        Assert.Equal(("sonnet", "low"), Chosen(rig.Launcher.Plans[0]));
        Assert.Equal(("haiku", "medium"), Chosen(rig.Launcher.Plans[1]));
    }

    [Fact]
    public async Task Warming_starts_the_child_ahead_of_the_first_words()
    {
        await using var rig = new Rig();

        await rig.Brain.WarmAsync();

        Assert.Single(rig.Launcher.Children);
        Assert.Empty(rig.Child.Messages);
        await rig.Says("hello", Screen);
        Assert.Single(rig.Launcher.Children);
    }

    [Fact]
    public async Task Warming_never_throws()
    {
        await using var rig = new Rig();
        rig.Launcher.Fails = new InvalidOperationException("no such program");

        await rig.Brain.WarmAsync();
    }

    // Signed in on the plan, or nothing is sent

    [Fact]
    public async Task A_profile_nobody_signed_in_to_gets_no_prompt_and_the_person_gets_the_one_command()
    {
        await using var rig = new Rig();
        rig.Launcher.Setup = child => child.Account = Lines.NoAccount;

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => rig.Brain.NextAsync(new BrainInput(None, "hello", Screen), default).WaitAsync(Soon));

        Assert.Contains(CodeStart.SignInCommand(@"C:\People\Sam\AppData\Roaming\VoiceDesk\claude"), problem.Message);
        Assert.Empty(rig.Child.Messages);
        Assert.True(rig.Child.Killed);
    }

    [Fact]
    public async Task After_the_person_signed_in_the_next_words_start_a_new_child_and_work()
    {
        await using var rig = new Rig();
        rig.Launcher.Setup = child => child.Account = Lines.NoAccount;
        await Assert.ThrowsAsync<CodeProblem>(() => rig.Brain.NextAsync(new BrainInput(None, "hello", Screen), default).WaitAsync(Soon));
        rig.Launcher.Setup = null;

        Task<BrainTurn> pending = await rig.Says("hello", Screen);
        rig.Child.Says(Lines.Done("Hello."));

        Assert.Equal("Hello.", (await pending.WaitAsync(Soon)).Text);
        Assert.Equal(2, rig.Launcher.Children.Count);
    }

    [Fact]
    public async Task A_child_that_would_bill_a_key_is_ended_before_any_prompt()
    {
        await using var rig = new Rig();
        rig.Launcher.Setup = child => child.Account = Lines.KeyAccount;

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => rig.Brain.NextAsync(new BrainInput(None, "hello", Screen), default).WaitAsync(Soon));

        Assert.Contains("key", problem.Message);
        Assert.Empty(rig.Child.Messages);
        Assert.True(rig.Child.Killed);
    }

    [Theory]
    [InlineData("ANTHROPIC_API_KEY")]
    [InlineData("user")]
    [InlineData("")]
    public async Task An_init_line_that_does_not_say_no_key_ends_the_child_at_once(string source)
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("hello", Screen);

        rig.Child.Says(Lines.Init(source));

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => pending.WaitAsync(Soon));
        Assert.Contains("key", problem.Message);
        Assert.True(rig.Child.Killed);
        Assert.Single(rig.Child.Messages);
    }

    [Fact]
    public async Task The_init_line_is_checked_on_every_turn_not_only_the_first()
    {
        await using var rig = new Rig();
        Task<BrainTurn> first = await rig.Says("hello", Screen);
        rig.Child.Says(Lines.Init());
        rig.Child.Says(Lines.Done("Hello."));
        await first.WaitAsync(Soon);

        Task<BrainTurn> second = await rig.Says("again", Screen);
        rig.Child.Says(Lines.Init("ANTHROPIC_API_KEY"));

        await Assert.ThrowsAsync<CodeProblem>(() => second.WaitAsync(Soon));
        Assert.True(rig.Child.Killed);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""["mcp__desk__look"]""")]
    [InlineData("""["Bash","Read"]""")]
    public async Task A_child_that_did_not_get_the_hands_of_voicedesk_is_ended_and_said_so(string tools)
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("hello", Screen);

        rig.Child.Says(Lines.Init(tools: tools));

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => pending.WaitAsync(Soon));
        Assert.Contains("mouse and keyboard", problem.Message);
        Assert.True(rig.Child.Killed);
    }

    [Fact]
    public async Task A_result_that_says_not_signed_in_gives_the_one_command_too()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("hello", Screen);
        rig.Child.Says(Lines.Init());

        rig.Child.Says(Lines.NotSignedIn());

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => pending.WaitAsync(Soon));
        Assert.Contains("claude auth login --claudeai", problem.Message);
    }

    // Other trouble

    [Fact]
    public async Task A_turn_the_service_could_not_answer_is_a_problem_with_its_words_and_the_child_stays()
    {
        await using var rig = new Rig();
        Task<BrainTurn> pending = await rig.Says("hello", Screen);

        rig.Child.Says(Lines.Failed("API Error: Overloaded"));

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => pending.WaitAsync(Soon));
        Assert.Contains("API Error: Overloaded", problem.Message);
        Assert.False(rig.Child.Killed);

        Task<BrainTurn> again = await rig.Says("hello", Screen);
        rig.Child.Says(Lines.Done("Hello."));
        Assert.Equal("Hello.", (await again.WaitAsync(Soon)).Text);
        Assert.Single(rig.Launcher.Children);
    }

    [Fact]
    public async Task A_child_that_never_gets_ready_is_ended_and_said_so()
    {
        await using var rig = new Rig();
        rig.Brain.ReadyWait = TimeSpan.FromMilliseconds(100);
        rig.Launcher.Setup = child => child.AnswersHello = false;

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => rig.Brain.NextAsync(new BrainInput(None, "hello", Screen), default).WaitAsync(Soon));

        Assert.Contains("ready", problem.Message);
        Assert.True(rig.Child.Killed);
        Assert.Empty(rig.Child.Messages);
    }

    [Fact]
    public async Task A_child_that_ends_at_once_is_a_plain_problem()
    {
        await using var rig = new Rig();
        rig.Launcher.Setup = child =>
        {
            child.AnswersHello = false;
            child.Dies();
        };

        await Assert.ThrowsAsync<CodeProblem>(() => rig.Brain.NextAsync(new BrainInput(None, "hello", Screen), default).WaitAsync(Soon));
    }

    [Fact]
    public async Task A_program_that_cannot_be_started_is_a_plain_problem()
    {
        await using var rig = new Rig();
        rig.Launcher.Fails = new System.ComponentModel.Win32Exception(2);

        var problem = await Assert.ThrowsAsync<CodeProblem>(() => rig.Brain.NextAsync(new BrainInput(None, "hello", Screen), default).WaitAsync(Soon));

        Assert.Contains("could not be started", problem.Message);
    }

    [Fact]
    public async Task Settings_that_cannot_be_read_stop_the_start_and_no_child_runs()
    {
        await using var rig = new Rig();
        rig.Host.Files[@"C:\People\Sam\AppData\Roaming\VoiceDesk\claude\settings.json"] = "{ broken";

        await Assert.ThrowsAsync<CodeProblem>(() => rig.Brain.NextAsync(new BrainInput(None, "hello", Screen), default).WaitAsync(Soon));

        Assert.Empty(rig.Launcher.Children);
    }

    [Fact]
    public async Task A_call_from_the_child_when_no_conversation_runs_is_let_go_at_once()
    {
        await using var rig = new Rig();
        await rig.Brain.WarmAsync();
        await rig.Brain.DisposeAsync();

        Assert.Equal(401, (await rig.Calls("look").WaitAsync(Soon)).Status);
    }

    // Drawing on the screen

    private const string OneBox = """{"shapes":[{"kind":"box","region":[1,2,30,40]}]}""";

    /// <summary>The person asks, and the child calls one of the drawing tools. Gives the turn and the open call.</summary>
    private static async Task<(BrainTurn Turn, Task<McpReply> Held)> FirstOwn(Rig rig, string tool = "draw", string arguments = OneBox)
    {
        Task<BrainTurn> pending = await rig.Says("where is the save button?", Screen);
        rig.Child.Says(Lines.Init());
        rig.Child.Says(Lines.ToolUse("toolu_1", tool));
        Task<McpReply> held = rig.Calls(tool, arguments, "toolu_1");
        return (await pending.WaitAsync(Soon), held);
    }

    private static CallAnswer Own(BrainCall call, string text, bool failed = false) => new(call.Id, false, text, null, failed);

    [Theory]
    [InlineData("draw", OneBox, 1)]
    [InlineData("clear", "{}", 0)]
    public async Task A_drawing_tool_becomes_one_call_that_is_not_on_the_computer(string tool, string arguments, int parts)
    {
        await using var rig = new Rig();

        (BrainTurn turn, _) = await FirstOwn(rig, tool, arguments);

        BrainCall call = Assert.Single(turn.Calls);
        Assert.Equal(tool, call.Name);
        Assert.False(call.OnComputer);
        Assert.Equal(parts, call.Input.Count);
    }

    [Theory]
    [InlineData("Drawn.", false)]
    [InlineData("Nothing was drawn. Shape 1: the kind is missing.", true)]
    public async Task The_answer_to_a_drawing_goes_back_in_its_own_words_and_without_a_picture(string text, bool failed)
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await FirstOwn(rig);

        _ = rig.Brain.NextAsync(new BrainInput([Own(turn.Calls[0], text, failed)], null, null), default);

        McpReply reply = await held.WaitAsync(Soon);
        Assert.Equal(text, TextOf(reply));
        Assert.Empty(PicturesOf(reply));
    }

    [Fact]
    public async Task A_drawing_that_came_too_early_gets_its_answer_with_the_picture_of_the_screen()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await FirstOwn(rig);

        _ = rig.Brain.NextAsync(new BrainInput([Own(turn.Calls[0], Texts.LookFirst, true)], null, After), default);

        McpReply reply = await held.WaitAsync(Soon);
        Assert.Equal(Texts.LookFirst, TextOf(reply));
        Assert.Equal(new[] { Base64(After) }, PicturesOf(reply));
    }

    [Fact]
    public async Task New_words_while_a_drawing_is_still_open_end_the_old_task_first()
    {
        await using var rig = new Rig();
        (BrainTurn turn, Task<McpReply> held) = await FirstOwn(rig);

        await rig.Says("open the editor instead", After, [Own(turn.Calls[0], Texts.StoppedByPerson, true)]);

        Assert.Equal(1, rig.Child.Interrupts);
        Assert.Equal(Texts.StoppedByPerson, TextOf(await held.WaitAsync(Soon)));
        string words = WordsOf(rig.Child.Messages[1]);
        Assert.Contains(Texts.StoppedByPerson, words);
        Assert.EndsWith("open the editor instead", words);
    }

    [Fact]
    public async Task A_drawing_that_arrives_while_the_stop_is_under_way_is_let_go_with_the_stop_text()
    {
        await using var rig = new Rig();
        rig.Launcher.Setup = child => child.EndsTurnOnInterrupt = false;
        using var stop = new CancellationTokenSource();
        Task<BrainTurn> pending = await rig.Says("where is it?", Screen, stop: stop.Token);

        stop.Cancel();
        await Rig.Until(() => rig.Child.Interrupts == 1);
        Task<McpReply> late = rig.Calls("draw", OneBox, "toolu_1");
        rig.Child.Says(Lines.Aborted());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Soon));
        Assert.Equal(Texts.StoppedByPerson, TextOf(await late.WaitAsync(Soon)));
    }

    [Fact]
    public async Task An_old_answer_is_not_taken_for_the_answer_to_a_new_drawing()
    {
        await using var rig = new Rig();
        (_, Task<McpReply> held) = await FirstOwn(rig);

        _ = rig.Brain.NextAsync(new BrainInput([new CallAnswer("9.9:0", false, "Drawn.", null, false)], null, null), default);

        Assert.Equal("No answer.", TextOf(await held.WaitAsync(Soon)));
    }
}

/// <summary>A clock the test moves by hand. Waiting still runs on real time.</summary>
internal sealed class StepClock : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);
    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}
