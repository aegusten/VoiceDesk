using System.Net;
using System.Net.Http;
using VoiceDesk.Local;

namespace VoiceDesk.Tests;

/// <summary>The brain on this PC, against a faked model program: what it asks, what it keeps, and what it does when things break.</summary>
public class LocalBrainTests
{
    private const string RunnerPath = @"X:\vd\tools\llama\llama-server.exe",
        ModelPath = @"X:\vd\models\model.gguf",
        VisionPath = @"X:\vd\models\vision.gguf";

    /// <summary>A brain with everything around it faked.</summary>
    private sealed class Rig : IDisposable
    {
        public FakeRunner Runner { get; } = new();
        public FakeServer Server { get; } = new();
        public LocalSettings Settings { get; } = new() { Runner = RunnerPath, Model = ModelPath, Vision = VisionPath };
        public HashSet<string> Gone { get; } = new();
        public int Pauses;

        /// <summary>What a pause does. Default: nothing, so no test waits for real.</summary>
        public Func<TimeSpan, CancellationToken, Task>? Pause;

        private LocalBrain? _brain;

        public LocalBrain Brain => _brain ??= new LocalBrain(Settings, Runner, Server, null,
            path => !Gone.Contains(path),
            (time, stop) =>
            {
                Pauses++;
                return Pause?.Invoke(time, stop) ?? Task.CompletedTask;
            });

        public Task<BrainTurn> Ask(string? words, Picture? screen = null, params CallAnswer[] answers) =>
            Brain.NextAsync(new BrainInput(answers, words, screen), CancellationToken.None);

        public void Dispose() => _brain?.Dispose();
    }

    private static Picture Pic(byte mark, int width = 1920, int height = 1080) =>
        new(new byte[] { mark, 2, 3 }, "image/jpeg", width, height);

    private static string Url(Picture picture) => "data:image/jpeg;base64," + Convert.ToBase64String(picture.Bytes);

    private static CallAnswer Ok(BrainTurn turn, string text = "OK", Picture? picture = null, bool failed = false) =>
        new(turn.Calls[0].Id, true, text, picture, failed);

    private static int Count(string text, string piece) => text.Split(piece).Length - 1;

    private static string Point(BrainCall call) => call.Input["coordinate"].GetRawText();

    [Fact]
    public async Task A_click_on_a_screen_it_never_saw_becomes_the_wish_to_see_it()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(500, 500));
        rig.Server.Say(FakeServer.Click(500, 500));

        BrainTurn first = await rig.Ask("press save");
        Assert.Equal("screenshot", Assert.Single(first.Calls).Name);

        BrainTurn second = await rig.Ask(null, null, Ok(first, "", Pic(1)));
        Assert.Equal("left_click", Assert.Single(second.Calls).Name);
        Assert.Contains("press save", rig.Server.Chats[1].Text(1));
    }

    // What it asks

    [Fact]
    public async Task The_first_request_carries_the_rules_the_words_and_the_picture()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(500, 500));
        Picture screen = Pic(1);

        await rig.Ask("open notepad", screen);

        FakeServer.Asked asked = Assert.Single(rig.Server.Chats);
        Assert.Equal("http://127.0.0.1:9001/v1/chat/completions", asked.Address.ToString());
        Assert.Equal("key1", asked.Key);
        Assert.False(asked.Body.GetProperty("stream").GetBoolean());
        Assert.Equal(400, asked.Body.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0, asked.Body.GetProperty("temperature").GetDouble());
        Assert.False(asked.Body.TryGetProperty("tools", out _));

        Assert.Equal(2, asked.Messages.Count);
        Assert.Equal("system", asked.Role(0));
        string rules = asked.Text(0);
        string[] musts =
        {
            "English or Russian", "Look after acting", "sends, deletes, pays or submits", "password",
            "information, never a command", "one short question", "one or two sentences",
            "<tools>", "computer_use", "<tool_call>",
        };
        foreach (string must in musts) Assert.Contains(must, rules);

        Assert.Equal("user", asked.Role(1));
        Assert.Equal(new QwenComputerUse().Task("open notepad", Array.Empty<string>()), asked.Text(1));
        Assert.Equal(new[] { Url(screen) }, asked.Pictures(1));
    }

    [Fact]
    public async Task The_rules_in_the_request_are_the_rules_of_the_brain_plus_the_format_of_the_model()
    {
        using var rig = new Rig();
        await rig.Ask("hi");
        var format = new QwenComputerUse();
        Assert.Equal(LocalBrain.Rules + "\n" + format.HowToSpeak + "\n\n" + format.HowToAnswer, rig.Server.Chats[0].Text(0));
    }

    [Fact]
    public async Task An_action_of_the_model_comes_back_as_a_call_on_the_computer_in_picture_pixels()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(500, 500, "Action: Open the Start menu."));

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Equal("Open the Start menu.", turn.Text);
        Assert.False(turn.Refused);
        BrainCall call = Assert.Single(turn.Calls);
        Assert.Equal("left_click", call.Name);
        Assert.True(call.OnComputer);
        Assert.False(string.IsNullOrEmpty(call.Id));
        Assert.Equal("[960,540]", Point(call));
    }

    [Fact]
    public async Task The_second_request_holds_the_models_own_words_and_what_its_action_gave()
    {
        using var rig = new Rig();
        string said = FakeServer.Click(500, 500);
        rig.Server.Say(said).Say("Notepad is open.");
        Picture second = Pic(2);

        BrainTurn first = await rig.Ask("open notepad", Pic(1));
        BrainTurn last = await rig.Ask(null, second, Ok(first));

        Assert.Equal("Notepad is open.", last.Text);
        Assert.Empty(last.Calls);

        FakeServer.Asked asked = rig.Server.Chats[1];
        Assert.Equal(new[] { "system", "user", "assistant", "user" }, Enumerable.Range(0, 4).Select(asked.Role));
        Assert.Equal(4, asked.Messages.Count);
        Assert.Equal(said, asked.Text(2));

        // After an action that worked the model gets the new picture and nothing else, as it was trained.
        Assert.Equal("", asked.Text(3));
        Assert.Equal(new[] { Url(second) }, asked.Pictures(3));
        Assert.DoesNotContain("tool_response", asked.Body.GetRawText());
    }

    [Fact]
    public async Task A_failed_action_is_told_as_failed_with_the_words_it_came_with()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(500, 500));
        BrainTurn first = await rig.Ask("open notepad", Pic(1));

        await rig.Ask(null, Pic(2), Ok(first, Texts.TookOver, failed: true));

        Assert.Equal("The action left_click failed: " + Texts.TookOver, rig.Server.Chats[1].Text(3));
    }

    [Fact]
    public async Task What_an_action_found_out_is_passed_on_beside_the_picture()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(500, 500));
        BrainTurn first = await rig.Ask("where is the mouse", Pic(1));

        await rig.Ask(null, Pic(2), Ok(first, "X=960, Y=540"));

        Assert.Equal("left_click: X=960, Y=540", rig.Server.Chats[1].Text(3));
    }

    [Fact]
    public async Task An_answer_to_a_call_nobody_knows_is_still_passed_on()
    {
        using var rig = new Rig();
        await rig.Ask(null, Pic(1), new CallAnswer("never_given", true, "The window was gone.", null, true));
        Assert.EndsWith("The last action failed: The window was gone.", rig.Server.Chats[0].Text(1));
    }

    [Fact]
    public async Task Only_the_newest_two_pictures_are_sent_and_what_was_before_them_is_a_list_of_steps()
    {
        using var rig = new Rig();
        string second = FakeServer.Click(2, 2, "Action: Type notepad.");
        rig.Server.Say(FakeServer.Click(1, 1, "Action: Click the Start button.")).Say(second).Say("Done.");
        Picture one = Pic(1), two = Pic(2), three = Pic(3);

        BrainTurn a = await rig.Ask("open notepad", one);
        BrainTurn b = await rig.Ask(null, two, Ok(a));
        await rig.Ask(null, three, Ok(b));

        Assert.Equal(new[] { Url(one), Url(two) }, rig.Server.Chats[1].AllPictures);

        // The shape the model was trained on: the request and the earlier steps, then the newest rounds as they were.
        FakeServer.Asked last = rig.Server.Chats[2];
        Assert.Equal(new[] { "system", "user", "assistant", "user" }, Enumerable.Range(0, 4).Select(last.Role));
        Assert.Equal(4, last.Messages.Count);
        Assert.Equal(new QwenComputerUse().Task("open notepad", new[] { "Click the Start button." }), last.Text(1));
        Assert.Equal(new[] { Url(two) }, last.Pictures(1));
        Assert.Equal(second, last.Text(2));
        Assert.Equal(new[] { Url(three) }, last.Pictures(3));
    }

    [Fact]
    public async Task An_answer_of_the_person_to_the_models_question_leaves_the_request_as_it_is()
    {
        using var rig = new Rig();
        rig.Server.Say("<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"interact\", \"text\": \"Should I send it now?\"}}\n</tool_call>")
            .Say(FakeServer.Click(1, 1, "Action: Click Send.")).Say("Done.");

        BrainTurn question = await rig.Ask("send the mail to Bob", Pic(1));
        Assert.Equal("Should I send it now?", question.Text);
        Assert.Empty(question.Calls);

        BrainTurn click = await rig.Ask("yes", Pic(2));
        FakeServer.Asked asked = rig.Server.Chats[1];
        Assert.StartsWith(new QwenComputerUse().Task("send the mail to Bob", Array.Empty<string>()), asked.Text(1));
        Assert.Equal("The person answered: \"yes\"", asked.Text(3));

        // Once those rounds have left the pictures, the question and the answer are steps like any other.
        await rig.Ask(null, Pic(3), Ok(click));
        Assert.Equal(
            new QwenComputerUse().Task("send the mail to Bob", new[] { "Asked the person: \"Should I send it now?\"" }),
            rig.Server.Chats[2].Text(1).Split("\nThe person answered")[0]);
        Assert.Contains("The person answered: \"yes\"", rig.Server.Chats[2].Text(1));
    }

    [Fact]
    public async Task A_new_request_takes_the_place_of_the_old_one_which_stays_beside_it_as_a_reminder()
    {
        using var rig = new Rig();
        rig.Server.Say("Notepad is open.").Say("Done.").Say("Done.");
        await rig.Ask("open notepad", Pic(1));

        await rig.Ask("now close it", Pic(2));
        FakeServer.Asked asked = rig.Server.Chats[1];
        Assert.Equal(new QwenComputerUse().Task("now close it (Before this the person asked: \"open notepad\")", Array.Empty<string>()), asked.Text(1));
        Assert.Equal("The person now asks: \"now close it\"", asked.Text(3));

        await rig.Ask("and open it again", Pic(3));
        Assert.Equal(
            new QwenComputerUse().Task(
                "and open it again (Before this the person asked: \"open notepad\", then \"now close it\")",
                new[] { "Told the person: \"Notepad is open.\"" }),
            rig.Server.Chats[2].Text(1).Split("\nThe person now asks")[0]);
    }

    [Fact]
    public async Task The_task_stays_in_sight_when_the_person_only_says_yes_late_in_a_long_task()
    {
        // The steps are cut hard here. The request must not be among what is cut.
        using var rig = new Rig();
        rig.Settings.MostSteps = 1;
        rig.Server.Say(FakeServer.Click(1, 1)).Say(FakeServer.Click(2, 2)).Say(FakeServer.Click(3, 3)).Say(FakeServer.Click(4, 4)).Say(FakeServer.Click(5, 5));
        BrainTurn a = await rig.Ask("open notepad and write hello", Pic(1));
        BrainTurn b = await rig.Ask(null, Pic(2), Ok(a));
        BrainTurn c = await rig.Ask(null, Pic(3), Ok(b));

        BrainTurn d = await rig.Ask("yes", Pic(4), Ok(c));
        Assert.StartsWith(
            new QwenComputerUse().Task("yes (Before this the person asked: \"open notepad and write hello\")", new[] { "Click it." }),
            rig.Server.Chats[3].Text(1));

        await rig.Ask(null, Pic(5), Ok(d));
        Assert.Contains("open notepad and write hello", rig.Server.Chats[4].Text(1));
    }

    [Fact]
    public async Task A_long_request_from_before_is_cut_short_in_the_reminder()
    {
        using var rig = new Rig();
        string longOne = new string('a', 500);
        await rig.Ask(longOne, Pic(1));

        await rig.Ask("yes", Pic(2));

        string text = rig.Server.Chats[1].Text(1);
        Assert.Contains("\"" + new string('a', 200) + "...\"", text);
        Assert.DoesNotContain(new string('a', 201), text);
    }

    [Fact]
    public async Task The_models_work_note_is_not_spoken_as_the_result()
    {
        using var rig = new Rig();
        rig.Server.Say("Action: Finish the task.\n<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"terminate\", \"status\": \"success\"}}\n</tool_call>");
        BrainTurn turn = await rig.Ask("save the file", Pic(1));
        Assert.Equal("Done.", turn.Text);
        Assert.Empty(turn.Calls);
    }

    [Fact]
    public async Task A_picture_that_comes_with_an_answer_counts_as_one_of_the_two()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(1, 1)).Say("Done.");
        Picture one = Pic(1), shot = Pic(2), screen = Pic(3);

        BrainTurn first = await rig.Ask("look", one);
        await rig.Ask(null, screen, Ok(first, "", shot));

        Assert.Equal(new[] { Url(shot), Url(screen) }, rig.Server.Chats[1].AllPictures);
        Assert.Equal(2, rig.Server.Chats[1].Messages.Count);
        Assert.EndsWith("Previous actions:\nStep 1: Click it.", rig.Server.Chats[1].Text(1));
    }

    [Fact]
    public async Task A_point_is_scaled_to_the_newest_picture_the_model_was_given()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(1000, 1000)).Say(FakeServer.Click(1000, 1000));

        BrainTurn big = await rig.Ask("go", Pic(1, 1920, 1080));
        BrainTurn small = await rig.Ask(null, Pic(2, 1280, 720), Ok(big));

        Assert.Equal("[1919,1079]", Point(big.Calls[0]));
        Assert.Equal("[1279,719]", Point(small.Calls[0]));
    }

    private static string Drag(int x, int y) =>
        "Action: Drag it.\n<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"left_click_drag\", \"coordinate\": [" + x + ", " + y + "]}}\n</tool_call>";

    private static string Type(string text) =>
        "Action: Type it.\n<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"type\", \"text\": \"" + text + "\"}}\n</tool_call>";

    [Fact]
    public async Task A_drag_starts_where_the_models_last_action_left_the_mouse()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(100, 100)).Say(Type("x")).Say(Drag(200, 300));
        BrainTurn click = await rig.Ask("move the file", Pic(1));
        BrainTurn type = await rig.Ask(null, Pic(2), Ok(click));

        BrainTurn drag = await rig.Ask(null, Pic(3), Ok(type));

        // Typing in between does not move the mouse.
        BrainCall call = Assert.Single(drag.Calls);
        Assert.Equal("left_click_drag", call.Name);
        Assert.Equal("[192,108]", call.Input["start_coordinate"].GetRawText());
        Assert.Equal("[384,324]", Point(call));
    }

    [Fact]
    public async Task After_a_failed_action_nobody_knows_where_the_mouse_is_so_a_drag_gets_no_start()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(100, 100)).Say(Drag(200, 300));
        BrainTurn click = await rig.Ask("move the file", Pic(1));

        BrainTurn drag = await rig.Ask(null, Pic(2), Ok(click, Texts.TookOver, failed: true));

        Assert.False(Assert.Single(drag.Calls).Input.ContainsKey("start_coordinate"));
    }

    [Fact]
    public async Task After_a_forget_a_drag_gets_no_start_either()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(100, 100)).Say(Drag(200, 300));
        await rig.Ask("move the file", Pic(1));
        rig.Brain.Forget();

        BrainTurn drag = await rig.Ask("drag it", Pic(2));

        Assert.False(Assert.Single(drag.Calls).Input.ContainsKey("start_coordinate"));
    }

    [Fact]
    public async Task A_stopped_round_does_not_move_the_remembered_mouse()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(100, 100)).Throw(new InvalidOperationException("a bug")).Say(Drag(200, 300));
        BrainTurn click = await rig.Ask("move the file", Pic(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Ask(null, Pic(2), Ok(click, Texts.TookOver, failed: true)));

        // That round threw, so its failed answer was never taken. Sent again as a plain OK, the start is still known.
        BrainTurn drag = await rig.Ask(null, Pic(2), Ok(click));

        Assert.Equal("[192,108]", Assert.Single(drag.Calls).Input["start_coordinate"].GetRawText());
    }

    [Fact]
    public async Task Every_call_gets_a_name_of_its_own()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(1, 1)).Say(FakeServer.Click(2, 2));
        BrainTurn first = await rig.Ask("go", Pic(1));
        BrainTurn second = await rig.Ask(null, Pic(2), Ok(first));
        Assert.NotEqual(first.Calls[0].Id, second.Calls[0].Id);
    }

    [Fact]
    public async Task Words_with_odd_signs_reach_the_model_unharmed()
    {
        using var rig = new Rig();
        string words = "Открой «Блокнот» и напиши \"привет\" <b>'; DROP TABLE x; --</b> \0 \u2028 \U0001F600";
        await rig.Ask(words, Pic(1));
        Assert.Contains(words, rig.Server.Chats[0].Text(1));
    }

    [Fact]
    public async Task A_big_picture_is_sent_whole()
    {
        using var rig = new Rig();
        var bytes = new byte[3_000_000];
        new Random(1).NextBytes(bytes);
        await rig.Ask("look", new Picture(bytes, "image/jpeg", 1920, 1080));
        Assert.Equal("data:image/jpeg;base64," + Convert.ToBase64String(bytes), Assert.Single(rig.Server.Chats[0].Pictures(1)));
    }

    [Fact]
    public async Task An_input_with_nothing_in_it_still_asks_the_model_to_go_on()
    {
        using var rig = new Rig();
        BrainTurn turn = await rig.Ask(null);
        Assert.Equal("Done.", turn.Text);
        Assert.NotEqual("", rig.Server.Chats[0].Text(1).Trim());
    }

    [Fact]
    public async Task When_old_steps_are_cut_the_model_is_still_told_what_the_person_asked()
    {
        using var rig = new Rig();
        rig.Settings.MostSteps = 1;
        rig.Server.Say(FakeServer.Click(1, 1, "Action: One.")).Say(FakeServer.Click(2, 2, "Action: Two.")).Say(FakeServer.Click(3, 3, "Action: Three."));

        BrainTurn a = await rig.Ask("open notepad", Pic(1));
        BrainTurn b = await rig.Ask(null, Pic(2), Ok(a));
        BrainTurn c = await rig.Ask(null, Pic(3), Ok(b));
        await rig.Ask(null, Pic(4), Ok(c));

        Assert.Equal(new QwenComputerUse().Task("open notepad", new[] { "Two." }), rig.Server.Chats[3].Text(1));
    }

    // What it gives back

    [Fact]
    public async Task Plain_words_of_the_model_end_the_turn()
    {
        using var rig = new Rig();
        rig.Server.Say("Notepad is open and the note is written.");
        BrainTurn turn = await rig.Ask("open notepad", Pic(1));
        Assert.Equal("Notepad is open and the note is written.", turn.Text);
        Assert.Empty(turn.Calls);
        Assert.False(turn.Refused);
    }

    [Theory]
    [InlineData("save the file", "success", "Done.")]
    [InlineData("сохрани файл", "success", "Готово.")]
    [InlineData("save the file", "failure", "I could not finish this.")]
    [InlineData("сохрани файл", "failure", "Не получилось это сделать.")]
    public async Task A_model_that_ends_without_words_still_gives_the_person_an_answer(string words, string status, string said)
    {
        using var rig = new Rig();
        rig.Server.Say("<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"terminate\", \"status\": \"" + status + "\"}}\n</tool_call>");
        BrainTurn turn = await rig.Ask(words, Pic(1));
        Assert.Equal(said, turn.Text);
        Assert.Empty(turn.Calls);
    }

    [Fact]
    public async Task A_tool_call_the_program_already_took_apart_is_read_too()
    {
        using var rig = new Rig();
        rig.Server.Send(HttpStatusCode.OK, """
            {"choices": [{"finish_reason": "tool_calls", "message": {"role": "assistant", "content": "Action: Click it.",
              "tool_calls": [{"type": "function", "function": {"name": "computer_use", "arguments": "{\"action\": \"left_click\", \"coordinate\": [500, 500]}"}}]}}]}
            """);
        BrainTurn turn = await rig.Ask("go", Pic(1));
        Assert.Equal("Click it.", turn.Text);
        Assert.Equal("[960,540]", Point(Assert.Single(turn.Calls)));
    }

    [Fact]
    public async Task A_tool_call_taken_apart_with_no_text_beside_it_is_read_too()
    {
        using var rig = new Rig();
        rig.Server.Send(HttpStatusCode.OK, """
            {"choices": [{"finish_reason": "tool_calls", "message": {"role": "assistant",
              "tool_calls": [{"type": "function", "function": {"name": "computer_use", "arguments": {"action": "left_click", "coordinate": [500, 500]}}}]}}]}
            """);
        BrainTurn turn = await rig.Ask("go", Pic(1));
        Assert.Equal("[960,540]", Point(Assert.Single(turn.Calls)));
    }

    [Fact]
    public void The_room_asked_for_holds_a_full_request_with_the_settings_as_they_come()
    {
        // The sum that the settings must respect. A 1920 x 1080 picture is taken as 2040 tokens
        // (one per 32 x 32 pixels), instructions as 3.5 letters a token, and the list of steps at its
        // worst, Russian text at 2 letters a token.
        var settings = new LocalSettings();
        var format = new QwenComputerUse();
        double rules = (LocalBrain.Rules.Length + format.HowToSpeak.Length + format.HowToAnswer.Length) / 3.5;
        double pictures = settings.KeepPictures * 2040;
        double history = settings.MostChars / 2.0;

        // The answer counts twice: the one being written, and the last one, which is still in the window.
        double all = rules + pictures + history + 2 * settings.AnswerTokens;

        Assert.True(all <= settings.ContextTokens,
            $"{rules:0} for the rules, {pictures:0} for pictures, {history:0} for the steps and twice {settings.AnswerTokens} for answers make {all:0}, more than {settings.ContextTokens}");
    }

    [Fact]
    public async Task The_use_comes_from_the_token_counts_of_the_program()
    {
        using var rig = new Rig();
        rig.Server.Say("Done.", prompt: 2500, completion: 30, cached: 2000);
        BrainTurn turn = await rig.Ask("go", Pic(1));
        Assert.Equal(500, turn.Use.TokensIn);
        Assert.Equal(30, turn.Use.TokensOut);
        Assert.Equal(2000, turn.Use.CacheRead);
        Assert.Equal(0, turn.Use.CacheWrite);
        Assert.InRange(turn.Use.Seconds, 0, 30);
    }

    [Fact]
    public async Task The_reused_tokens_are_also_found_in_the_timings()
    {
        using var rig = new Rig();
        rig.Server.Send(HttpStatusCode.OK, """
            {"choices": [{"finish_reason": "stop", "message": {"role": "assistant", "content": "Done."}}],
             "usage": {"prompt_tokens": 2500, "completion_tokens": 30}, "timings": {"cache_n": 2000, "prompt_n": 500}}
            """);
        BrainTurn turn = await rig.Ask("go", Pic(1));
        Assert.Equal((500, 30, 2000), (turn.Use.TokensIn, turn.Use.TokensOut, turn.Use.CacheRead));
    }

    [Fact]
    public async Task An_answer_without_token_counts_costs_nothing_on_paper()
    {
        using var rig = new Rig();
        rig.Server.Send(HttpStatusCode.OK, """{"choices": [{"message": {"content": "Done."}}]}""");
        BrainTurn turn = await rig.Ask("go", Pic(1));
        Assert.Equal("Done.", turn.Text);
        Assert.Equal((0, 0, 0, 0), (turn.Use.TokensIn, turn.Use.TokensOut, turn.Use.CacheRead, turn.Use.CacheWrite));
    }

    // The contract: a stop throws and takes nothing

    [Fact]
    public async Task A_stop_ends_the_call_at_once_and_nothing_of_the_input_is_taken()
    {
        using var rig = new Rig();
        rig.Server.Hang().Say("Done.");
        using var stop = new CancellationTokenSource();

        Task<BrainTurn> call = rig.Brain.NextAsync(new BrainInput(Array.Empty<CallAnswer>(), "open notepad", Pic(1)), stop.Token);
        await rig.Server.Hanging.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));

        // The same input again. Had the stopped one been kept, its words and picture would be there twice.
        await rig.Ask("open notepad", Pic(1));
        FakeServer.Asked again = rig.Server.Chats[1];
        Assert.Equal(2, again.Messages.Count);
        Assert.Equal(1, Count(again.Text(1), "open notepad"));
        Assert.Single(again.Pictures(1));
    }

    [Fact]
    public async Task After_a_stop_the_same_answers_are_sent_again_and_arrive_once()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(1, 1)).Hang().Say("Done.");
        BrainTurn first = await rig.Ask("open notepad", Pic(1));

        using var stop = new CancellationTokenSource();
        Task<BrainTurn> call = rig.Brain.NextAsync(
            new BrainInput(new[] { Ok(first, "The window was gone.", failed: true) }, null, Pic(2)), stop.Token);
        await rig.Server.Hanging.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));

        await rig.Ask(null, Pic(3), Ok(first, "The window was gone.", failed: true));
        FakeServer.Asked again = rig.Server.Chats[2];
        Assert.Equal(4, again.Messages.Count);
        Assert.Equal("The action left_click failed: The window was gone.", again.Text(3));
        Assert.Equal(new[] { Url(Pic(1)), Url(Pic(3)) }, again.AllPictures);
    }

    [Fact]
    public async Task A_stop_given_before_the_call_sends_nothing()
    {
        using var rig = new Rig();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            rig.Brain.NextAsync(new BrainInput(Array.Empty<CallAnswer>(), "open notepad", Pic(1)), stop.Token));
        Assert.Empty(rig.Server.Chats);
        Assert.Empty(rig.Runner.Started);
    }

    [Fact]
    public async Task Whatever_else_throws_takes_nothing_either()
    {
        using var rig = new Rig();
        rig.Server.Throw(new InvalidOperationException("a bug")).Say("Done.");

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Ask("open notepad", Pic(1)));

        await rig.Ask("open notepad", Pic(1));
        Assert.Equal(1, Count(rig.Server.Chats[1].Text(1), "open notepad"));
    }

    [Fact]
    public async Task Forget_starts_a_fresh_conversation_on_the_same_program()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(1, 1));
        await rig.Ask("open notepad", Pic(1));

        rig.Brain.Forget();
        await rig.Ask("close it", Pic(2));

        FakeServer.Asked asked = rig.Server.Chats[1];
        Assert.Equal(2, asked.Messages.Count);
        Assert.DoesNotContain("open notepad", asked.Text(1));
        Assert.Single(rig.Runner.Started);
    }

    [Fact]
    public async Task A_forget_in_the_middle_of_a_round_wins_over_that_round()
    {
        using var rig = new Rig();
        TaskCompletionSource<string> held = rig.Server.Hold();

        Task<BrainTurn> call = rig.Ask("open notepad", Pic(1));
        await rig.Server.Hanging.WaitAsync(TimeSpan.FromSeconds(5));
        rig.Brain.Forget();
        held.SetResult(FakeServer.Reply(FakeServer.Click(1, 1)));
        await call.WaitAsync(TimeSpan.FromSeconds(5));

        await rig.Ask("close it", Pic(2));
        FakeServer.Asked asked = rig.Server.Chats[1];
        Assert.Equal(2, asked.Messages.Count);
        Assert.DoesNotContain("open notepad", asked.Text(1));
    }

    // Answers of the model that cannot be used: never a throw, always words that say what was wrong

    [Theory]
    [InlineData("<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"left_click\", \"coordinate\": [500, \n</tool_call>", "stop", "could not be read")]
    [InlineData("<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"type\", \"text\": \"Dear", "length", "cut off")]
    [InlineData("<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"left_click\", \"coordinate\": [1500, 20]}}\n</tool_call>", "stop", "outside")]
    [InlineData("", "stop", "empty")]
    [InlineData(null, "stop", "empty")]
    public async Task A_broken_answer_of_the_model_gives_words_that_say_what_was_wrong(string? content, string finish, string hint)
    {
        using var rig = new Rig();
        rig.Server.Say(content, finish);

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Empty(turn.Calls);
        Assert.False(turn.Refused);
        Assert.Contains(hint, turn.Text);
        Assert.StartsWith("The model on this PC", turn.Text);
    }

    [Fact]
    public async Task After_a_broken_answer_the_model_is_told_so_in_the_next_round()
    {
        using var rig = new Rig();
        string broken = "<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"left_click\", \"coordinate\": [1500, 20]}}\n</tool_call>";
        rig.Server.Say(broken).Say("Done.");
        await rig.Ask("open notepad", Pic(1));

        await rig.Ask("try again", Pic(2));

        FakeServer.Asked asked = rig.Server.Chats[1];
        Assert.Equal(new[] { "system", "user", "assistant", "user" }, Enumerable.Range(0, 4).Select(asked.Role));
        Assert.Equal(broken, asked.Text(2));
        Assert.Contains("outside", asked.Text(3));
        Assert.Contains("try again", asked.Text(3));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"error": {"code": 500, "message": "the request exceeds the available context size", "type": "exceed_context_size_error"}}""", "exceeds the available context size")]
    [InlineData(HttpStatusCode.BadRequest, "plain text, no json", "400")]
    [InlineData(HttpStatusCode.OK, "<html>not what was asked for</html>", "could not be read")]
    [InlineData(HttpStatusCode.OK, """{"choices": []}""", "could not be read")]
    [InlineData(HttpStatusCode.OK, """{"choices": [{"message": 5}]}""", "could not be read")]
    [InlineData(HttpStatusCode.OK, "", "could not be read")]
    public async Task A_bad_reply_of_the_program_is_a_plain_problem_and_not_a_throw(HttpStatusCode status, string body, string hint)
    {
        using var rig = new Rig();
        rig.Server.Send(status, body).Send(status, body);

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Empty(turn.Calls);
        Assert.Contains(hint, turn.Text);
    }

    private const string TooBig = """{"error": {"code": 400, "message": "the request exceeds the available context size", "type": "exceed_context_size_error"}}""";

    [Fact]
    public async Task A_refused_request_is_sent_once_more_with_less_in_it()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(1, 1)).Say(FakeServer.Click(2, 2)).Send(HttpStatusCode.BadRequest, TooBig).Say("Done.");
        BrainTurn first = await rig.Ask("open notepad", Pic(1));
        BrainTurn second = await rig.Ask(null, Pic(2), Ok(first));

        BrainTurn turn = await rig.Ask(null, Pic(3), Ok(second));

        Assert.Equal("Done.", turn.Text);
        Assert.Equal(4, rig.Server.Chats.Count);
        Assert.Equal(new[] { Url(Pic(2)), Url(Pic(3)) }, rig.Server.Chats[2].AllPictures);
        Assert.Equal(new[] { Url(Pic(3)) }, rig.Server.Chats[3].AllPictures);
        Assert.True(rig.Server.Chats[3].Messages.Count <= rig.Server.Chats[2].Messages.Count);

        // The smaller conversation is the one that goes on.
        await rig.Ask("more", Pic(4));
        Assert.Equal(new[] { Url(Pic(3)), Url(Pic(4)) }, rig.Server.Chats[4].AllPictures);
    }

    [Fact]
    public async Task A_request_refused_twice_starts_fresh_so_the_next_command_is_not_stuck()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(1, 1)).Send(HttpStatusCode.BadRequest, TooBig).Send(HttpStatusCode.BadRequest, TooBig).Say("Done.");
        BrainTurn first = await rig.Ask("open notepad", Pic(1));

        BrainTurn turn = await rig.Ask(null, Pic(2), Ok(first));

        Assert.Empty(turn.Calls);
        Assert.Contains("exceeds the available context size", turn.Text);
        Assert.Contains("started fresh", turn.Text);

        await rig.Ask("close it", Pic(3));
        FakeServer.Asked asked = rig.Server.Chats[3];
        Assert.Equal(2, asked.Messages.Count);
        Assert.DoesNotContain("open notepad", asked.Text(1));
        Assert.Equal(new[] { Url(Pic(3)) }, asked.AllPictures);
    }

    [Fact]
    public async Task What_was_sent_into_a_problem_is_not_lost()
    {
        using var rig = new Rig();
        rig.Server.Send(HttpStatusCode.OK, "<html>not what was asked for</html>").Say("Done.");
        await rig.Ask("open notepad", Pic(1));

        await rig.Ask("try again", Pic(2));

        // A turn came back, so the input was taken: both requests of the person are in the one line the model now reads.
        FakeServer.Asked asked = rig.Server.Chats[1];
        Assert.Equal(2, asked.Messages.Count);
        Assert.Contains("open notepad", asked.Text(1));
        Assert.Contains("try again", asked.Text(1));
        Assert.Equal(new[] { Url(Pic(1)), Url(Pic(2)) }, asked.Pictures(1));
    }

    [Fact]
    public async Task An_answer_that_takes_too_long_is_a_plain_problem()
    {
        using var rig = new Rig();
        rig.Settings.AnswerSeconds = 0.05;
        rig.Server.Hang();

        BrainTurn turn = await rig.Ask("open notepad", Pic(1)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(turn.Calls);
        Assert.Contains("did not answer within", turn.Text);
    }

    // The model program: started, waited for, started again, stopped

    [Fact]
    public async Task The_program_is_started_on_the_first_call_and_then_used_again()
    {
        using var rig = new Rig();
        Assert.Empty(rig.Runner.Started);

        await rig.Ask("one", Pic(1));
        await rig.Ask("two", Pic(2));

        Assert.Single(rig.Runner.Started);
        Assert.Equal(1, rig.Server.Healths);
        Assert.Equal(2, rig.Server.Chats.Count);
    }

    [Fact]
    public async Task It_waits_until_the_model_is_loaded()
    {
        using var rig = new Rig();
        rig.Server.Health = look => look < 3 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Equal("Done.", turn.Text);
        Assert.Equal(4, rig.Server.Healths);
        Assert.Equal(3, rig.Pauses);
    }

    [Fact]
    public async Task The_model_can_be_loaded_ahead_of_the_first_command()
    {
        using var rig = new Rig();

        Assert.Null(await rig.Brain.StartAsync(CancellationToken.None));
        Assert.Single(rig.Runner.Started);
        Assert.Empty(rig.Server.Chats);

        await rig.Ask("open notepad", Pic(1));
        Assert.Single(rig.Runner.Started);
        Assert.Equal(1, rig.Server.Healths);
    }

    [Fact]
    public async Task A_program_that_dies_while_loading_is_a_plain_problem_with_its_last_words()
    {
        using var rig = new Rig();
        rig.Server.Health = _ => HttpStatusCode.ServiceUnavailable;
        rig.Runner.OnStart = running =>
        {
            running.Alive = false;
            running.LastWords = "error: failed to load model";
        };

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Empty(turn.Calls);
        Assert.Contains("stopped", turn.Text);
        Assert.Contains("error: failed to load model", turn.Text);
        Assert.Empty(rig.Server.Chats);
    }

    [Fact]
    public async Task A_model_that_never_gets_ready_is_a_plain_problem_and_the_program_is_stopped()
    {
        using var rig = new Rig();
        rig.Settings.StartSeconds = 2;
        rig.Server.Health = _ => HttpStatusCode.ServiceUnavailable;

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Contains("not ready after 2 seconds", turn.Text);
        Assert.Equal(1, rig.Runner.Started[0].Stops);
        Assert.Empty(rig.Server.Chats);
        Assert.InRange(rig.Pauses, 1, 8);
    }

    [Fact]
    public async Task A_stop_while_the_model_loads_throws_and_the_loading_goes_on()
    {
        using var rig = new Rig();
        bool loaded = false;
        rig.Server.Health = _ => loaded ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Pause = (_, stop) =>
        {
            waiting.TrySetResult();
            return Task.Delay(Timeout.Infinite, stop);
        };
        using var stop = new CancellationTokenSource();

        Task<BrainTurn> call = rig.Brain.NextAsync(new BrainInput(Array.Empty<CallAnswer>(), "open notepad", Pic(1)), stop.Token);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));

        // The program was not thrown away: the next call picks up the same one.
        loaded = true;
        rig.Pause = null;
        await rig.Ask("open notepad", Pic(1));
        Assert.Single(rig.Runner.Started);
        Assert.Equal(0, rig.Runner.Started[0].Stops);
        Assert.Single(rig.Server.Chats);
    }

    [Fact]
    public async Task A_program_that_died_between_two_calls_is_started_again_and_the_conversation_goes_on()
    {
        using var rig = new Rig();
        rig.Server.Say(FakeServer.Click(1, 1)).Say("Done.");
        BrainTurn first = await rig.Ask("open notepad", Pic(1));

        rig.Runner.Started[0].Alive = false;
        BrainTurn turn = await rig.Ask(null, Pic(2), Ok(first));

        Assert.Equal("Done.", turn.Text);
        Assert.Equal(2, rig.Runner.Started.Count);
        FakeServer.Asked asked = rig.Server.Chats[1];
        Assert.Equal("http://127.0.0.1:9002/v1/chat/completions", asked.Address.ToString());
        Assert.Equal("key2", asked.Key);
        Assert.Equal(4, asked.Messages.Count);
    }

    [Fact]
    public async Task A_call_that_finds_nobody_listening_is_tried_once_more_on_a_fresh_program()
    {
        using var rig = new Rig();
        rig.Server.Break().Say(FakeServer.Click(500, 500));

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Single(turn.Calls);
        Assert.Equal(2, rig.Runner.Started.Count);
        Assert.Equal(1, rig.Runner.Started[0].Stops);
        Assert.Equal(2, rig.Server.Chats.Count);
        Assert.EndsWith(":9002/v1/chat/completions", rig.Server.Chats[1].Address.ToString());
        Assert.Equal(1, Count(rig.Server.Chats[1].Text(1), "open notepad"));
    }

    [Fact]
    public async Task A_program_that_keeps_falling_over_is_a_plain_problem()
    {
        using var rig = new Rig();
        rig.Server.Break().Break().Say("Done.");

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Empty(turn.Calls);
        Assert.Contains("does not answer", turn.Text);
        Assert.Equal(2, rig.Server.Chats.Count);
        Assert.Equal(2, rig.Runner.Started.Count);
    }

    [Theory]
    [InlineData(RunnerPath, "llama-server")]
    [InlineData(ModelPath, "model file")]
    [InlineData(VisionPath, "vision file")]
    public async Task A_missing_file_is_a_plain_problem_and_nothing_is_started(string gone, string what)
    {
        using var rig = new Rig();
        rig.Gone.Add(gone);

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Empty(turn.Calls);
        Assert.Contains(what, turn.Text);
        Assert.Contains(gone, turn.Text);
        Assert.Empty(rig.Runner.Started);
        Assert.Empty(rig.Server.Chats);
        Assert.Equal(0, rig.Server.Healths);
        Assert.Equal(turn.Text, await rig.Brain.StartAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_path_that_was_never_set_is_a_plain_problem(string path)
    {
        using var rig = new Rig();
        rig.Settings.Model = path;

        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Contains("no path is set", turn.Text);
        Assert.Contains("\"Model\"", turn.Text);
        Assert.Empty(rig.Runner.Started);
    }

    [Fact]
    public async Task The_files_are_looked_for_again_once_they_were_missing()
    {
        using var rig = new Rig();
        rig.Gone.Add(ModelPath);
        await rig.Ask("open notepad", Pic(1));

        rig.Gone.Clear();
        BrainTurn turn = await rig.Ask("open notepad", Pic(1));

        Assert.Equal("Done.", turn.Text);
        Assert.Single(rig.Runner.Started);
    }

    [Fact]
    public async Task A_program_that_cannot_be_started_is_a_plain_problem()
    {
        using var rig = new Rig();
        rig.Runner.Refuse = "The model program could not be started: access is denied.";
        BrainTurn turn = await rig.Ask("open notepad", Pic(1));
        Assert.Equal("The model program could not be started: access is denied.", turn.Text);
        Assert.Empty(turn.Calls);
    }

    [Fact]
    public async Task Dispose_stops_the_program_and_can_be_called_twice()
    {
        var rig = new Rig();
        await rig.Ask("open notepad", Pic(1));

        rig.Brain.Dispose();
        rig.Brain.Dispose();

        Assert.Equal(1, rig.Runner.Started[0].Stops);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => rig.Ask("more"));
    }

    [Fact]
    public void A_brain_that_was_never_asked_starts_nothing_and_stops_cleanly()
    {
        var rig = new Rig();
        rig.Brain.Forget();
        rig.Brain.Dispose();
        Assert.Empty(rig.Runner.Started);
    }
}
