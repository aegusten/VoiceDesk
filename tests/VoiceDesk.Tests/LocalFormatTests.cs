using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using VoiceDesk.Local;

namespace VoiceDesk.Tests;

/// <summary>How the answers of the model on this PC are read. The picture is 1920 x 1080 unless a test says otherwise.</summary>
public class LocalFormatTests
{
    private static readonly QwenComputerUse Format = new();

    /// <summary>An answer the way the model writes it: one line of words, then one tool call.</summary>
    private static string Call(string arguments, string words = "Action: Do it.") =>
        words + "\n<tool_call>\n{\"name\": \"computer_use\", \"arguments\": " + arguments + "}\n</tool_call>";

    private static ModelAnswer Read(string? content, bool cutOff = false, int width = 1920, int height = 1080, double[]? mouse = null) =>
        Format.Read(content, cutOff, width, height, mouse);

    /// <summary>An action as one line, with its input in the order of the names.</summary>
    private static string Shown(ModelAction action) =>
        action.Name + " " + JsonSerializer.Serialize(new SortedDictionary<string, JsonElement>(
            action.Input.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal), AsWritten);

    // Without this a plus sign is shown as a code.
    private static readonly JsonSerializerOptions AsWritten = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The one tool in the instructions. The words before it name the tags too, so the last pair is taken.</summary>
    private static JsonDocument Tool()
    {
        string how = Format.HowToAnswer;
        int from = how.LastIndexOf("<tools>", StringComparison.Ordinal) + "<tools>".Length;
        return JsonDocument.Parse(how[from..how.LastIndexOf("</tools>", StringComparison.Ordinal)]);
    }

    private static string One(string arguments)
    {
        ModelAnswer answer = Read(Call(arguments));
        Assert.Null(answer.Problem);
        return Shown(Assert.Single(answer.Actions));
    }

    [Theory]
    [InlineData("""{"action": "left_click", "coordinate": [500, 500]}""", """left_click {"coordinate":[960,540]}""")]
    [InlineData("""{"action": "right_click", "coordinate": [250, 100]}""", """right_click {"coordinate":[480,108]}""")]
    [InlineData("""{"action": "middle_click", "coordinate": [100, 900]}""", """middle_click {"coordinate":[192,971]}""")]
    [InlineData("""{"action": "double_click", "coordinate": [750, 250]}""", """double_click {"coordinate":[1439,270]}""")]
    [InlineData("""{"action": "triple_click", "coordinate": [10, 10]}""", """triple_click {"coordinate":[19,11]}""")]
    [InlineData("""{"action": "mouse_move", "coordinate": [999, 1]}""", """mouse_move {"coordinate":[1917,1]}""")]
    [InlineData("""{"action": "left_click_drag", "start_coordinate": [100, 100], "coordinate": [200, 300]}""",
        """left_click_drag {"coordinate":[384,324],"start_coordinate":[192,108]}""")]
    [InlineData("""{"action": "scroll", "coordinate": [500, 500], "pixels": -5}""",
        """scroll {"coordinate":[960,540],"scroll_amount":5,"scroll_direction":"down"}""")]
    [InlineData("""{"action": "scroll", "pixels": 3}""", """scroll {"scroll_amount":3,"scroll_direction":"up"}""")]
    [InlineData("""{"action": "type", "text": "hello world"}""", """type {"text":"hello world"}""")]
    [InlineData("""{"action": "key", "keys": ["ctrl", "s"]}""", """key {"text":"ctrl+s"}""")]
    [InlineData("""{"action": "wait", "time": 2}""", """wait {"duration":2}""")]
    [InlineData("""{"action": "screenshot"}""", "screenshot {}")]
    public void Each_action_comes_out_in_the_names_and_pixels_the_operator_knows(string arguments, string expected)
    {
        Assert.Equal(expected, One(arguments));
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(1000, 1000, 1919, 1079)]
    [InlineData(1000, 0, 1919, 0)]
    [InlineData(0, 1000, 0, 1079)]
    [InlineData(1, 999, 2, 1078)]
    public void The_edges_of_the_grid_are_the_edges_of_the_picture(int gridX, int gridY, int x, int y)
    {
        string shown = One($$"""{"action": "left_click", "coordinate": [{{gridX}}, {{gridY}}]}""");
        Assert.Equal($$"""left_click {"coordinate":[{{x}},{{y}}]}""", shown);
    }

    [Fact]
    public void A_point_is_scaled_to_the_picture_that_was_given_not_to_a_fixed_size()
    {
        ModelAnswer answer = Read(Call("""{"action": "left_click", "coordinate": [500, 1000]}"""), width: 1280, height: 720);
        Assert.Equal("""left_click {"coordinate":[640,719]}""", Shown(Assert.Single(answer.Actions)));
    }

    [Fact]
    public void A_point_with_a_fraction_or_written_as_text_is_still_read()
    {
        Assert.Equal("""left_click {"coordinate":[961,540]}""", One("""{"action": "left_click", "coordinate": [500.6, 500.2]}"""));
        Assert.Equal("""left_click {"coordinate":[960,540]}""", One("""{"action": "left_click", "coordinate": "(500, 500)"}"""));
        Assert.Equal("""left_click {"coordinate":[960,540]}""", One("""{"action": "left_click", "coordinate": {"x": 500, "y": 500}}"""));
    }

    [Fact]
    public void A_box_is_clicked_in_its_middle()
    {
        Assert.Equal("""left_click {"coordinate":[960,540]}""", One("""{"action": "left_click", "coordinate": [400, 450, 600, 550]}"""));
    }

    [Theory]
    [InlineData("[1001, 500]")]
    [InlineData("[500, -1]")]
    [InlineData("[1500, 800]")]
    public void A_point_outside_the_grid_is_a_problem_and_nothing_is_clicked(string point)
    {
        ModelAnswer answer = Read(Call($$"""{"action": "left_click", "coordinate": {{point}}}"""));
        Assert.Empty(answer.Actions);
        Assert.Contains("outside", answer.Problem);
        Assert.Contains("1000", answer.Problem);
    }

    [Theory]
    [InlineData("[500]")]
    [InlineData("[\"left\", \"top\"]")]
    [InlineData("true")]
    [InlineData("[1, 2, 3]")]
    public void A_point_that_is_not_two_numbers_is_a_problem(string point)
    {
        ModelAnswer answer = Read(Call($$"""{"action": "left_click", "coordinate": {{point}}}"""));
        Assert.Empty(answer.Actions);
        Assert.Contains("point", answer.Problem);
    }

    [Fact]
    public void A_point_without_any_picture_is_a_problem()
    {
        ModelAnswer answer = Read(Call("""{"action": "left_click", "coordinate": [500, 500]}"""), width: 0, height: 0);
        Assert.Empty(answer.Actions);
        Assert.Contains("picture", answer.Problem);
    }

    [Theory]
    [InlineData("""{"action": "click", "coordinate": [500, 500]}""", """left_click {"coordinate":[960,540]}""")]
    [InlineData("""{"action": "Left-Click", "coordinate": [500, 500]}""", """left_click {"coordinate":[960,540]}""")]
    [InlineData("""{"action": "hover", "coordinate": [500, 500]}""", """mouse_move {"coordinate":[960,540]}""")]
    [InlineData("""{"action": "drag", "coordinate": [100, 100], "coordinate2": [200, 300]}""",
        """left_click_drag {"coordinate":[384,324],"start_coordinate":[192,108]}""")]
    [InlineData("""{"action": "drag", "startCoordinate": [100, 100], "endCoordinate": [200, 300]}""",
        """left_click_drag {"coordinate":[384,324],"start_coordinate":[192,108]}""")]
    [InlineData("""{"action": "key", "keys": "ctrl+shift+s"}""", """key {"text":"ctrl+shift+s"}""")]
    [InlineData("""{"action": "key", "keys": ["Page Down"]}""", """key {"text":"PageDown"}""")]
    [InlineData("""{"action": "key", "keys": ["ArrowUp"]}""", """key {"text":"up"}""")]
    [InlineData("""{"action": "hotkey", "keys": ["alt", "f4"]}""", """key {"text":"alt+f4"}""")]
    [InlineData("""{"action": "key", "key": "enter"}""", """key {"text":"enter"}""")]
    [InlineData("""{"action": "wait", "duration": 0.5}""", """wait {"duration":0.5}""")]
    [InlineData("""{"action": "wait"}""", """wait {"duration":2}""")]
    [InlineData("""{"action": "computer_double_click", "coordinate": [500, 500]}""", """double_click {"coordinate":[960,540]}""")]
    [InlineData("""{"action": "right click", "coordinate": [500, 500]}""", """right_click {"coordinate":[960,540]}""")]
    [InlineData("""{"action": "drag", "coordinate1": [100, 100], "coordinate2": [200, 300]}""",
        """left_click_drag {"coordinate":[384,324],"start_coordinate":[192,108]}""")]
    [InlineData("""{"action": "scroll", "pixels": 120}""", """scroll {"scroll_amount":1,"scroll_direction":"up"}""")]
    [InlineData("""{"action": "scroll", "pixels": -360}""", """scroll {"scroll_amount":3,"scroll_direction":"down"}""")]
    [InlineData("""{"action": "hscroll", "pixels": -2}""", """scroll {"scroll_amount":2,"scroll_direction":"left"}""")]
    [InlineData("""{"action": "key", "keys": ["ctrlleft", "c"]}""", """key {"text":"ctrl+c"}""")]
    [InlineData("""{"action": "key", "keys": ["shiftright", "tab"]}""", """key {"text":"shift+tab"}""")]
    [InlineData("""{"action": "key", "keys": ["winleft"]}""", """key {"text":"win"}""")]
    [InlineData("""{"action": "key", "keys": ["altright", "f4"]}""", """key {"text":"alt+f4"}""")]
    [InlineData("""{"action": "key", "keys": ["prtscr"]}""", """key {"text":"printscreen"}""")]
    [InlineData("""{"action": "key", "keys": ["num5"]}""", """key {"text":"KP_5"}""")]
    [InlineData("""{"action": "key", "keys": ["arrowleft"]}""", """key {"text":"left"}""")]
    [InlineData("""{"action": "scroll", "scroll_direction": "left", "scroll_amount": 2}""",
        """scroll {"scroll_amount":2,"scroll_direction":"left"}""")]
    [InlineData("""{"action": "scroll", "pixels": -300}""", """scroll {"scroll_amount":3,"scroll_direction":"down"}""")]
    [InlineData("""{"action": "scroll", "pixels": 5000}""", """scroll {"scroll_amount":20,"scroll_direction":"up"}""")]
    [InlineData("""{"action": "scroll"}""", """scroll {"scroll_amount":3,"scroll_direction":"down"}""")]
    [InlineData("""{"action": "hscroll", "pixels": 2}""", """scroll {"scroll_amount":2,"scroll_direction":"right"}""")]
    public void Other_spellings_of_the_same_action_are_understood(string arguments, string expected)
    {
        Assert.Equal(expected, One(arguments));
    }

    [Fact]
    public void A_drag_names_only_its_end_and_starts_where_the_mouse_was_left()
    {
        // The model was taught to move the mouse first and then to drag to a point.
        ModelAnswer answer = Read(Call("""{"action": "left_click_drag", "coordinate": [200, 300]}"""), mouse: new double[] { 100, 100 });
        Assert.Equal("""left_click_drag {"coordinate":[384,324],"start_coordinate":[192,108]}""", Shown(Assert.Single(answer.Actions)));
    }

    [Fact]
    public void A_drag_with_only_one_point_and_no_known_mouse_is_passed_on_so_the_operator_can_say_what_is_missing()
    {
        Assert.Equal("""left_click_drag {"coordinate":[384,324]}""", One("""{"action": "left_click_drag", "coordinate": [200, 300]}"""));
    }

    [Theory]
    [InlineData("""{"action": "left_click", "coordinate": [500, 250]}""", "500,250")]
    [InlineData("""{"action": "mouse_move", "coordinate": [1, 2]}""", "1,2")]
    [InlineData("""{"action": "left_click_drag", "start_coordinate": [100, 100], "coordinate": [200, 300]}""", "200,300")]
    [InlineData("""{"action": "scroll", "coordinate": [700, 700], "pixels": -5}""", "700,700")]
    [InlineData("""{"action": "left_click", "coordinate": [400, 450, 600, 550]}""", "500,500")]
    public void An_answer_says_where_it_leaves_the_mouse_on_the_models_grid(string arguments, string point)
    {
        ModelAnswer answer = Read(Call(arguments));
        Assert.Equal(point, string.Join(",", answer.Mouse!));
    }

    [Theory]
    [InlineData("""{"action": "type", "text": "a"}""")]
    [InlineData("""{"action": "key", "keys": ["enter"]}""")]
    [InlineData("""{"action": "wait", "time": 1}""")]
    [InlineData("""{"action": "scroll", "pixels": -5}""")]
    [InlineData("""{"action": "answer", "text": "done"}""")]
    public void An_answer_that_does_not_point_leaves_the_mouse_where_it_was(string arguments)
    {
        Assert.Null(Read(Call(arguments)).Mouse);
    }

    [Fact]
    public void Every_key_name_the_model_was_taught_becomes_one_the_operator_knows()
    {
        // The model writes key names the way pyautogui spells them. The Operator reads them with Keys.Parse.
        string[] names =
        {
            "ctrl", "ctrlleft", "ctrlright", "alt", "altleft", "altright", "shift", "shiftleft", "shiftright",
            "win", "winleft", "winright", "command", "option", "enter", "return", "esc", "escape", "tab", "space",
            "backspace", "delete", "del", "insert", "home", "end", "pageup", "pagedown", "pgup", "pgdn",
            "up", "down", "left", "right", "arrowup", "arrowdown", "arrowleft", "arrowright",
            "f1", "f5", "f12", "capslock", "numlock", "scrolllock", "pause", "printscreen", "prtsc", "prtscr", "prntscrn",
            "apps", "num0", "num9", "add", "subtract", "multiply", "divide", "decimal",
            "volumeup", "volumedown", "volumemute", "playpause", "nexttrack", "prevtrack",
            "a", "z", "0", "9", "-", "=", "[", "]", ";", "'", ",", ".", "/", "`",
        };
        foreach (string name in names)
        {
            ModelAnswer answer = Read(Call("{\"action\": \"key\", \"keys\": [\"ctrl\", " + JsonSerializer.Serialize(name) + "]}"));
            string text = Assert.Single(answer.Actions).Input["text"].GetString()!;
            Assert.True(Keys.Parse(text, out string problem) != null, $"{name} became {text}: {problem}");
        }
    }

    [Fact]
    public void A_click_without_a_point_is_a_click_where_the_mouse_is()
    {
        Assert.Equal("left_click {}", One("""{"action": "left_click"}"""));
    }

    [Fact]
    public void An_action_this_reader_does_not_know_is_passed_on_with_its_point_scaled()
    {
        Assert.Equal("""hold_key {"duration":2,"text":"shift"}""", One("""{"action": "hold_key", "text": "shift", "duration": 2}"""));
        Assert.Equal("""zoom_in {"coordinate":[960,540]}""", One("""{"action": "zoom_in", "coordinate": [500, 500]}"""));
    }

    [Fact]
    public void Typed_text_keeps_quotes_new_lines_and_russian_letters()
    {
        ModelAnswer answer = Read(Call("""{"action": "type", "text": "Привет, \"мир\"!\nline 2 <b>&amp;</b> ' ; --"}"""));
        ModelAction action = Assert.Single(answer.Actions);
        Assert.Equal("Привет, \"мир\"!\nline 2 <b>&amp;</b> ' ; --", action.Input["text"].GetString());
    }

    [Fact]
    public void The_line_before_the_action_is_the_text_for_the_person()
    {
        ModelAnswer answer = Read(Call("""{"action": "left_click", "coordinate": [1, 1]}""",
            "Thought: The menu is closed, so I open it first.\nAction: Открываю меню «Файл»."));
        Assert.Equal("Открываю меню «Файл».", answer.Text);
        Assert.Single(answer.Actions);
        Assert.Null(answer.Finished);
    }

    [Fact]
    public void An_answer_is_words_for_the_person_and_no_action()
    {
        ModelAnswer answer = Read(Call("""{"action": "answer", "text": "Should I send the email now?"}"""));
        Assert.Equal("Should I send the email now?", answer.Text);
        Assert.Empty(answer.Actions);
        Assert.Null(answer.Problem);
        Assert.Null(answer.Finished);
    }

    [Fact]
    public void Interact_is_a_question_to_the_person_and_no_action()
    {
        // The model's own way to hand a step to the person. The task goes on with what they say.
        ModelAnswer answer = Read(Call("""{"action": "interact", "text": "Should I send the email now?"}"""));
        Assert.Equal("Should I send the email now?", answer.Text);
        Assert.Empty(answer.Actions);
        Assert.Null(answer.Problem);
        Assert.Null(answer.Finished);
        Assert.True(answer.Asks);
    }

    [Fact]
    public void An_answer_or_an_action_is_not_a_question()
    {
        Assert.False(Read(Call("""{"action": "answer", "text": "It is 5 o'clock."}""")).Asks);
        Assert.False(Read(Call("""{"action": "left_click", "coordinate": [1, 1]}""")).Asks);
        Assert.False(Read(Call("""{"action": "terminate", "status": "success"}""")).Asks);
    }

    [Fact]
    public void Plain_words_that_end_in_a_question_mark_are_a_question_too()
    {
        Assert.True(Read("Which of the two files do you mean?").Asks);
        Assert.False(Read("The file is saved.").Asks);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("done")]
    public void Other_words_for_terminate_end_the_task_too(string action)
    {
        ModelAnswer answer = Read(Call($$"""{"action": "{{action}}"}"""));
        Assert.Empty(answer.Actions);
        Assert.Null(answer.Problem);
        Assert.True(answer.Finished);
    }

    [Theory]
    [InlineData("success", true)]
    [InlineData("failure", false)]
    public void Terminate_ends_the_task_without_an_action(string status, bool done)
    {
        ModelAnswer answer = Read(Call($$"""{"action": "terminate", "status": "{{status}}"}""", ""));
        Assert.Empty(answer.Actions);
        Assert.Null(answer.Problem);
        Assert.Equal(done, answer.Finished);
        Assert.Equal("", answer.Text);
    }

    [Fact]
    public void The_work_note_beside_terminate_is_not_the_answer_for_the_person()
    {
        // The trained tool has no text for terminate, and the Action line is the model's own note, not a result.
        ModelAnswer answer = Read(Call("""{"action": "terminate", "status": "success"}""", "Action: Finish the task."));
        Assert.Equal("", answer.Text);
        Assert.True(answer.Finished);
    }

    [Fact]
    public void Terminate_with_a_text_of_its_own_says_that_text()
    {
        ModelAnswer answer = Read(Call("""{"action": "terminate", "status": "success", "text": "The note is saved."}""", "Action: Finish the task."));
        Assert.Equal("The note is saved.", answer.Text);
        Assert.True(answer.Finished);
    }

    [Fact]
    public void Plain_words_without_a_tool_call_are_spoken_as_they_are()
    {
        ModelAnswer answer = Read("The window shows three files.\nThe newest is report.txt.");
        Assert.Equal("The window shows three files. The newest is report.txt.", answer.Text);
        Assert.Empty(answer.Actions);
        Assert.Null(answer.Problem);
        Assert.Equal("The window shows three files.\nThe newest is report.txt.", answer.Keep);
    }

    [Fact]
    public void Words_with_a_brace_in_them_are_still_just_words()
    {
        ModelAnswer answer = Read("The file starts with { and ends with }.");
        Assert.Equal("The file starts with { and ends with }.", answer.Text);
        Assert.Null(answer.Problem);
    }

    [Theory]
    [InlineData("""{"name": "computer_use", "arguments": {"action": "left_click", "coordinate": [500, 500]}}""")]
    [InlineData("""Action: Click.{"name": "computer_use", "arguments": {"action": "left_click", "coordinate": [500, 500]}}""")]
    [InlineData("```json\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"left_click\", \"coordinate\": [500, 500]}}\n```")]
    [InlineData("""<tool_call>{"name": "computer_use", "arguments": {"action": "left_click", "coordinate": [500, 500]}}""")]
    [InlineData("""<tool_call>{"action": "left_click", "coordinate": [500, 500]}</tool_call>""")]
    [InlineData("""<tool_call>{"name": "left_click", "arguments": {"coordinate": [500, 500]}}</tool_call>""")]
    [InlineData("""<tool_call>{"name": "computer_use", "arguments": "{\"action\": \"left_click\", \"coordinate\": [500, 500]}"}</tool_call>""")]
    [InlineData("""<tool_call>{"name": "computer_use", "arguments": {"action": "left_click", "coordinate": [500, 500],}}</tool_call>""")]
    public void A_tool_call_written_a_little_differently_is_still_read(string content)
    {
        ModelAnswer answer = Read(content);
        Assert.Null(answer.Problem);
        Assert.Equal("""left_click {"coordinate":[960,540]}""", Shown(Assert.Single(answer.Actions)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public void An_empty_answer_is_a_problem(string? content)
    {
        ModelAnswer answer = Read(content);
        Assert.Empty(answer.Actions);
        Assert.Contains("empty", answer.Problem);
    }

    [Theory]
    [InlineData("<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"left_click\", \"coordinate\": [500, </tool_call>")]
    [InlineData("<tool_call>\nclick the button\n</tool_call>")]
    [InlineData("<tool_call></tool_call>")]
    [InlineData("<tool_call>[1, 2]</tool_call>")]
    public void A_tool_call_that_is_not_json_is_a_problem(string content)
    {
        ModelAnswer answer = Read(content);
        Assert.Empty(answer.Actions);
        Assert.Contains("could not be read", answer.Problem);
        Assert.Equal(content, answer.Keep);
    }

    [Fact]
    public void An_answer_cut_off_in_the_middle_of_an_action_says_so()
    {
        ModelAnswer answer = Read("Action: Type the note.\n<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"type\", \"text\": \"Dear", cutOff: true);
        Assert.Empty(answer.Actions);
        Assert.Contains("cut off", answer.Problem);
    }

    [Fact]
    public void A_tool_call_without_an_action_name_is_a_problem()
    {
        ModelAnswer answer = Read(Call("""{"coordinate": [500, 500]}"""));
        Assert.Empty(answer.Actions);
        Assert.Contains("action", answer.Problem);
    }

    [Fact]
    public void Only_the_first_of_several_tool_calls_is_taken_and_kept()
    {
        string first = Call("""{"action": "left_click", "coordinate": [500, 500]}""");
        string second = "\n<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"type\", \"text\": \"x\"}}\n</tool_call>";
        ModelAnswer answer = Read(first + second);
        Assert.Equal("left_click", Assert.Single(answer.Actions).Name);
        Assert.Equal(first, answer.Keep);
    }

    [Fact]
    public void A_very_long_answer_is_read_without_trouble()
    {
        string text = new string('я', 200_000);
        ModelAnswer answer = Read(Call("{\"action\": \"type\", \"text\": \"" + text + "\"}"));
        Assert.Equal(text, Assert.Single(answer.Actions).Input["text"].GetString());
    }

    [Fact]
    public void The_opening_words_are_the_ones_the_model_was_trained_on()
    {
        // build_messages in Mobile-Agent-v3.5/computer_use/utils.py of github.com/X-PLUG/MobileAgent.
        Assert.Equal(
            "Please generate the next move according to the UI screenshot, instruction and previous actions.\n\n" +
            "Instruction: open notepad\n\n" +
            "Previous actions:\nNone",
            Format.Task("open notepad", Array.Empty<string>()));
    }

    [Fact]
    public void Steps_done_before_are_listed_by_number()
    {
        string task = Format.Task("open notepad", new[] { "Click the Start button.", "Type notepad." });
        Assert.EndsWith("Previous actions:\nStep 1: Click the Start button.\nStep 2: Type notepad.", task);
        Assert.Contains("Instruction: open notepad\n\n", task);
    }

    [Fact]
    public void The_instructions_carry_one_tool_with_every_action_and_the_grid()
    {
        string how = Format.HowToAnswer;
        using JsonDocument tool = Tool();
        JsonElement function = tool.RootElement.GetProperty("function");
        Assert.Equal("computer_use", function.GetProperty("name").GetString());

        string[] actions = function.GetProperty("parameters").GetProperty("properties").GetProperty("action")
            .GetProperty("enum").EnumerateArray().Select(a => a.GetString()!).ToArray();
        string[] wanted =
        {
            "key", "type", "mouse_move", "left_click", "left_click_drag", "right_click", "middle_click",
            "double_click", "triple_click", "scroll", "hscroll", "wait", "terminate", "answer", "interact",
        };
        Assert.Equal(wanted.OrderBy(a => a), actions.OrderBy(a => a));

        Assert.Contains("1000x1000", function.GetProperty("description").GetString());
        Assert.Contains("<tool_call>", how);
        Assert.Contains("A single <tool_call>", how);
    }

    [Fact]
    public void The_instructions_are_the_words_the_model_was_trained_on_letter_for_letter()
    {
        // SYSTEM_PROMPT of Mobile-Agent-v3.5/computer_use/utils.py in github.com/X-PLUG/MobileAgent, read on 2026-12-27.
        // A model this small leans on the exact wording, so an edit by accident must show up here.
        string sum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Format.HowToAnswer))).ToLowerInvariant();
        Assert.Equal("c81ce4add7fdc174795fed0d197734479154bcade1462ac5e24781d181cb448e", sum);
        Assert.Equal(4010, Format.HowToAnswer.Length);
    }

    [Fact]
    public void The_model_is_told_which_of_its_actions_speak_to_the_person()
    {
        Assert.Contains("action=interact", Format.HowToSpeak);
        Assert.Contains("action=answer", Format.HowToSpeak);
    }

    [Fact]
    public void Every_action_the_instructions_offer_is_read()
    {
        // The guard against a tool text and a reader that drift apart.
        using JsonDocument tool = Tool();
        foreach (JsonElement name in tool.RootElement.GetProperty("function").GetProperty("parameters")
                     .GetProperty("properties").GetProperty("action").GetProperty("enum").EnumerateArray())
        {
            string action = name.GetString()!;
            ModelAnswer answer = Read(Call($$"""{"action": "{{action}}", "coordinate": [500, 500], "text": "a", "keys": ["a"], "status": "success"}"""));
            Assert.Null(answer.Problem);
            if (action is "answer" or "terminate" or "interact") Assert.Empty(answer.Actions);
            else Assert.Equal(action == "hscroll" ? "scroll" : action, Assert.Single(answer.Actions).Name);
        }
    }
}
