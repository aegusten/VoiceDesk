using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VoiceDesk.Local;

/// <summary>
/// The format of Qwen3-VL and the models built on it, such as GUI-Owl 1.5: one computer_use tool call
/// per answer, with points on a grid from 0 to 1000 whatever the size of the picture.
/// </summary>
public sealed class QwenComputerUse : IModelFormat
{
    /// <summary>The model names points from 0 to this number, across and down.</summary>
    public const int Grid = 1000;

    private const string Open = "<tool_call>", Close = "</tool_call>";
    private const string Unreadable = "The model's action could not be read: ";

    private static readonly IReadOnlyList<ModelAction> None = Array.Empty<ModelAction>();

    private static readonly JsonDocumentOptions Loose = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Other names models use for the same action.</summary>
    private static readonly Dictionary<string, string> Same = new()
    {
        ["click"] = "left_click", ["tap"] = "left_click", ["left_single"] = "left_click",
        ["right_single"] = "right_click",
        ["left_double"] = "double_click", ["computer_double_click"] = "double_click",
        ["move"] = "mouse_move", ["hover"] = "mouse_move",
        ["drag"] = "left_click_drag",
        ["hotkey"] = "key", ["press"] = "key",
        ["input_text"] = "type",
        ["hscroll"] = "scroll",
        ["call_user"] = "interact",
        ["stop"] = "terminate", ["done"] = "terminate", ["finished"] = "terminate",
    };

    /// <summary>
    /// The model writes key names the way pyautogui spells them. These are the ones the Operator
    /// does not know under that spelling.
    /// </summary>
    private static readonly Dictionary<string, string> KeyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrlleft"] = "ctrl", ["ctrlright"] = "ctrl",
        ["altleft"] = "alt", ["altright"] = "alt", ["optionleft"] = "alt", ["optionright"] = "alt",
        ["shiftleft"] = "shift", ["shiftright"] = "shift",
        ["winleft"] = "win", ["winright"] = "win",
        ["prtscr"] = "printscreen", ["prntscrn"] = "printscreen",
        ["arrowup"] = "up", ["arrowdown"] = "down", ["arrowleft"] = "left", ["arrowright"] = "right",
        ["add"] = "KP_Add", ["subtract"] = "KP_Subtract", ["multiply"] = "KP_Multiply",
        ["divide"] = "KP_Divide", ["decimal"] = "KP_Decimal",
    };

    // The words the model was trained on, taken unchanged from SYSTEM_PROMPT in
    // Mobile-Agent-v3.5/computer_use/utils.py of github.com/X-PLUG/MobileAgent. A test holds its checksum,
    // so it is not edited by accident. It goes out as plain instructions and the answer is read here,
    // which keeps this free of how one version of the runner treats tools.
    private const string Tool = """
        {"type": "function", "function": {"name": "computer_use", "description": "Use a mouse and keyboard to interact with a computer, and take screenshots.\n* This is an interface to a desktop GUI. You do not have access to a terminal or applications menu. You must click on desktop icons to start applications.\n* Some applications may take time to start or process actions, so you may need to wait and take successive screenshots to see the results of your actions. E.g. if you click on Firefox and a window doesn't open, try wait and taking another screenshot.\n* The screen's resolution is 1000x1000.\n* Make sure to click any buttons, links, icons, etc with the cursor tip in the center of the element. Don't click boxes on their edges unless asked.", "parameters": {"properties": {"action": {"description": "The action to perform. The available actions are:\n* `key`: Performs key down presses on the arguments passed in order, then performs key releases in reverse order.\n* `type`: Type a string of text on the keyboard.\n* `mouse_move`: Move the cursor to a specified (x, y) pixel coordinate on the screen.\n* `left_click`: Click the left mouse button at a specified (x, y) pixel coordinate on the screen.\n* `left_click_drag`: Click and drag the cursor to a specified (x, y) pixel coordinate on the screen.\n* `right_click`: Click the right mouse button at a specified (x, y) pixel coordinate on the screen.\n* `middle_click`: Click the middle mouse button at a specified (x, y) pixel coordinate on the screen.\n* `double_click`: Double-click the left mouse button at a specified (x, y) pixel coordinate on the screen.\n* `triple_click`: Triple-click the left mouse button at a specified (x, y) pixel coordinate on the screen.\n* `scroll`: Performs a scroll of the mouse scroll wheel.\n* `hscroll`: Performs a horizontal scroll.\n* `wait`: Wait specified seconds for the change to happen.\n* `terminate`: Terminate the current task and report its completion status.\n* `answer`: Answer a question.\n* `interact`: Resolve the blocking window by interacting with the user.", "enum": ["key", "type", "mouse_move", "left_click", "left_click_drag", "right_click", "middle_click", "double_click", "triple_click", "scroll", "hscroll", "wait", "terminate", "answer", "interact"], "type": "string"}, "keys": {"description": "Required only by `action=key`.", "type": "array"}, "text": {"description": "Required only by `action=type`, `action=answer` and `action=interact`.", "type": "string"}, "coordinate": {"description": "(x, y): The x (pixels from the left edge) and y (pixels from the top edge) coordinates to move the mouse to. Required only by `action=mouse_move` and `action=left_click_drag`.", "type": "array"}, "pixels": {"description": "The amount of scrolling to perform. Positive values scroll up, negative values scroll down. Required only by `action=scroll` and `action=hscroll`.", "type": "number"}, "time": {"description": "The seconds to wait. Required only by `action=wait`.", "type": "number"}, "status": {"description": "The status of the task. Required only by `action=terminate`.", "type": "string", "enum": ["success", "failure"]}}, "required": ["action"], "type": "object"}}}
        """;

    private const string How =
        "# Tools\n" +
        "\n" +
        "You may call one or more functions to assist with the user query.\n" +
        "\n" +
        "You are provided with function signatures within <tools></tools> XML tags:\n" +
        "<tools>\n" +
        Tool +
        "\n" +
        "</tools>\n" +
        "\n" +
        "For each function call, return a json object with function name and arguments within <tool_call></tool_call> XML tags:\n" +
        "<tool_call>\n" +
        "{\"name\": <function-name>, \"arguments\": <args-json-object>}\n" +
        "</tool_call>\n" +
        "\n" +
        "# Response format\n" +
        "\n" +
        "Response format for every step:\n" +
        "1) Action: a short imperative describing what to do in the UI.\n" +
        "2) A single <tool_call>...</tool_call> block containing only the JSON: {\"name\": <function-name>, \"arguments\": <args-json-object>}.\n" +
        "\n" +
        "Rules:\n" +
        "- Output exactly in the order: Action, <tool_call>.\n" +
        "- Be brief: one for Action.\n" +
        "- Do not output anything else outside those two parts.\n" +
        "- If finishing, use action=terminate in the tool call.";

    public string HowToAnswer => How;

    public string HowToSpeak =>
        "- To ask the person something, use action=interact with your question in text.\n" +
        "- To tell the person the result when the job is done, use action=answer with your words in text.";

    // The wording of build_messages in the same file of the model's repository. Later rounds carry only
    // a picture, so this is all the model ever reads about the task.
    public string Task(string request, IReadOnlyList<string> steps) =>
        "Please generate the next move according to the UI screenshot, instruction and previous actions.\n\n" +
        $"Instruction: {request}\n\n" +
        "Previous actions:\n" +
        (steps.Count == 0 ? "None" : string.Join("\n", steps.Select((step, i) => $"Step {i + 1}: {step}")));

    public ModelAnswer Read(string? content, bool cutOff, int pictureWidth, int pictureHeight, IReadOnlyList<double>? mouse)
    {
        ModelAnswer answer = Understood(content, cutOff, pictureWidth, pictureHeight, mouse);

        // Words that end the turn with a question mark wait for the person, whichever way they were said.
        return answer.Problem == null && answer.Actions.Count == 0 && answer.Finished == null
            && answer.Text.TrimEnd().EndsWith('?') ? answer with { Asks = true } : answer;
    }

    private static ModelAnswer Understood(string? content, bool cutOff, int pictureWidth, int pictureHeight, IReadOnlyList<double>? mouse)
    {
        string all = (content ?? "").Trim();
        if (all.Length == 0) return Bad(all, "The model gave an empty answer.");

        string before, json, keep = all;
        int open = all.IndexOf(Open, StringComparison.OrdinalIgnoreCase);
        if (open >= 0)
        {
            int from = open + Open.Length;
            int close = all.IndexOf(Close, from, StringComparison.OrdinalIgnoreCase);
            before = all[..open];
            json = close >= 0 ? all[from..close] : all[from..];

            // Anything after the first call is dropped: one action, then a fresh look.
            if (close >= 0) keep = all[..(close + Close.Length)];
        }
        else
        {
            // No tags: plain words for the person, or the call written bare.
            int brace = all.IndexOf('{');
            if (brace < 0 || !IsCall(all[brace..])) return new ModelAnswer(Words(all), None, all);
            before = all[..brace];
            json = all[brace..];
        }

        using JsonDocument? call = Parse(json);
        if (call == null)
            return Bad(keep, cutOff ? "The model's answer was cut off in the middle of an action." : Unreadable + "it is not valid JSON.");

        try
        {
            return Act(call.RootElement, Words(before), keep, pictureWidth, pictureHeight, mouse);
        }
        catch (Exception e)
        {
            // Whatever the model wrote, reading it must not bring the brain down.
            return Bad(keep, Unreadable + e.Message);
        }
    }

    private static ModelAnswer Bad(string keep, string problem) => new("", None, keep, problem);

    private static ModelAnswer Act(JsonElement root, string words, string keep, int width, int height, IReadOnlyList<double>? mouse)
    {
        JsonElement arguments = root;
        if (root.TryGetProperty("arguments", out JsonElement inner))
        {
            if (inner.ValueKind == JsonValueKind.Object) arguments = inner;
            else if (inner.ValueKind == JsonValueKind.String)
            {
                // Some models write the arguments as JSON inside a string.
                using JsonDocument? again = Parse(inner.GetString() ?? "");
                if (again == null) return Bad(keep, Unreadable + "its arguments are not valid JSON.");
                arguments = again.RootElement.Clone();
            }
        }

        var given = new Arguments(arguments, width, height);
        string? name = Arguments.AsText(root, "name");
        string? said = given.Text("action") ?? (name != null && !name.Equals("computer_use", StringComparison.OrdinalIgnoreCase) ? name : null);
        if (string.IsNullOrWhiteSpace(said)) return Bad(keep, Unreadable + "it names no action.");

        string spelled = said.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        string action = Same.GetValueOrDefault(spelled, spelled);
        var input = new Dictionary<string, JsonElement>();

        switch (action)
        {
            case "left_click" or "right_click" or "middle_click" or "double_click" or "triple_click" or "mouse_move":
                given.Point(input, "coordinate", "coordinate");
                break;

            case "left_click_drag":
                // The model was taught to name only the end: the drag starts where the mouse is.
                // Other models name a start and an end, or two points where the first is the start.
                bool second = given.Has("coordinate2") || given.Has("end_coordinate") || given.Has("endCoordinate");
                if (second)
                {
                    given.Point(input, "start_coordinate", "start_coordinate", "startCoordinate", "coordinate1", "coordinate");
                    given.Point(input, "coordinate", "coordinate2", "end_coordinate", "endCoordinate");
                }
                else
                {
                    given.Point(input, "start_coordinate", "start_coordinate", "startCoordinate");
                    given.Point(input, "coordinate", "coordinate");
                    if (!input.ContainsKey("start_coordinate") && input.ContainsKey("coordinate") && mouse is { Count: 2 })
                        given.Place(input, "start_coordinate", mouse[0], mouse[1]);
                }
                break;

            case "scroll":
                given.Point(input, "coordinate", "coordinate");
                Scroll(given, input, sideways: spelled == "hscroll");
                break;

            case "type":
                if (given.Text("text", "content") is { } typed) input["text"] = Json(typed);
                break;

            case "key":
                if (KeyText(given) is { Length: > 0 } keys) input["text"] = Json(keys);
                break;

            case "wait":
                input["duration"] = Json(Math.Max(0, given.Number("time", "duration", "seconds") ?? 2));
                break;

            case "screenshot":
                break;

            case "answer":
                return new ModelAnswer(Spoken(given.Text("text", "content", "answer"), words), None, keep);

            case "interact":
                // The model's own way to hand a step to the person. The task goes on with what they say.
                return new ModelAnswer(Spoken(given.Text("text", "content"), words), None, keep, Asks: true);

            case "terminate":
                bool gaveUp = given.Text("status") is { } status
                    && (status.StartsWith("fail", StringComparison.OrdinalIgnoreCase) || status.StartsWith("infeasible", StringComparison.OrdinalIgnoreCase));
                // The words beside it are the model's own work note, not a result for the person. The trained
                // tool has no text for terminate, so mostly the brain ends with a ready sentence.
                return new ModelAnswer(given.Text("text", "answer")?.Trim() ?? "", None, keep, null, !gaveUp);

            default:
                // Not an action this reader knows. The Operator may know it, or it says what is wrong.
                foreach (JsonProperty property in arguments.EnumerateObject())
                {
                    if (property.Name == "action") continue;
                    if (property.Name is "coordinate" or "start_coordinate" or "coordinate1" or "coordinate2") given.Point(input, property.Name, property.Name);
                    else input[property.Name] = property.Value.Clone();
                }
                break;
        }

        return given.Problem != null
            ? Bad(keep, given.Problem)
            : new ModelAnswer(words, new[] { new ModelAction(action, input) }, keep, Mouse: given.Pointed);
    }

    private static string Spoken(string? text, string words) => string.IsNullOrWhiteSpace(text) ? words : text.Trim();

    /// <summary>Turns "pixels" (plus is up) or a direction and an amount into wheel notches.</summary>
    private static void Scroll(Arguments given, Dictionary<string, JsonElement> input, bool sideways)
    {
        double? pixels = given.Number("pixels");
        string? direction = given.Text("scroll_direction", "direction")?.Trim().ToLowerInvariant();
        if (direction is not ("up" or "down" or "left" or "right"))
            direction = sideways ? (pixels is < 0 ? "left" : "right") : (pixels is > 0 ? "up" : "down");

        double amount = given.Number("scroll_amount", "amount") ?? 0;
        if (amount <= 0 && pixels is { } p && p != 0)
        {
            // Small numbers are turns of the wheel. Big ones are what Windows counts, 120 a turn.
            double size = Math.Abs(p);
            amount = size >= 50 ? size / 120 : size;
        }
        if (amount <= 0) amount = 3;

        input["scroll_direction"] = Json(direction);
        input["scroll_amount"] = Json((int)Math.Clamp(Math.Round(amount, MidpointRounding.AwayFromZero), 1, 20));
    }

    /// <summary>A key list such as ["ctrl", "s"] as the one text the Operator takes: "ctrl+s".</summary>
    private static string? KeyText(Arguments given)
    {
        if (given.Element("keys") is { ValueKind: JsonValueKind.Array } list)
        {
            return string.Join("+", list.EnumerateArray()
                .Where(k => k.ValueKind == JsonValueKind.String)
                .Select(k => KeyName(k.GetString()!))
                .Where(k => k.Length > 0));
        }

        string? text = given.Text("keys", "key", "text");
        return text == null ? null : Regex.Replace(text.Trim(), @"\s*\+\s*", "+");
    }

    private static string KeyName(string name)
    {
        string key = name.Replace(" ", "");
        if (KeyNames.TryGetValue(key, out string? known)) return known;

        // num0 to num9 are the keys of the number pad.
        return key.Length == 4 && key.StartsWith("num", StringComparison.OrdinalIgnoreCase) && char.IsAsciiDigit(key[3])
            ? "KP_" + key[3]
            : key;
    }

    /// <summary>The words around a tool call, without the model's labels and its thinking.</summary>
    private static string Words(string text)
    {
        var kept = new List<string>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal)) continue;
            if (line.StartsWith("Thought:", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("Action:", StringComparison.OrdinalIgnoreCase)) line = line["Action:".Length..].Trim();
            if (line.Length > 0) kept.Add(line);
        }
        return string.Join(" ", kept);
    }

    private static bool IsCall(string text)
    {
        using JsonDocument? doc = Parse(text);
        return doc != null && (doc.RootElement.TryGetProperty("action", out _) || doc.RootElement.TryGetProperty("arguments", out _));
    }

    /// <summary>The JSON object in a text, from its first brace to its last. Null when there is none.</summary>
    private static JsonDocument? Parse(string text)
    {
        int from = text.IndexOf('{');
        if (from < 0) return null;
        int to = text.LastIndexOf('}');
        try
        {
            return JsonDocument.Parse(to > from ? text[from..(to + 1)] : text[from..], Loose);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value);

    /// <summary>The arguments of one call, read with patience for how models write them.</summary>
    private sealed class Arguments(JsonElement element, int width, int height)
    {
        /// <summary>The first thing wrong with a point, in plain words.</summary>
        public string? Problem { get; private set; }

        /// <summary>The last point that was read, on the model's grid. That is where the mouse ends up.</summary>
        public IReadOnlyList<double>? Pointed { get; private set; }

        public bool Has(string name) => Element(name) != null;

        public JsonElement? Element(string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind != JsonValueKind.Null ? value : null;

        public static string? AsText(JsonElement from, string name) =>
            from.ValueKind != JsonValueKind.Object || !from.TryGetProperty(name, out JsonElement value) ? null
            : value.ValueKind == JsonValueKind.String ? value.GetString()
            : value.ValueKind == JsonValueKind.Number ? value.GetRawText()
            : null;

        public string? Text(params string[] names) =>
            names.Select(n => AsText(element, n)).FirstOrDefault(t => t != null);

        public double? Number(params string[] names)
        {
            foreach (string name in names)
                if (Element(name) is { } value && AsNumber(value) is { } number) return number;
            return null;
        }

        /// <summary>Puts the first of the named points into the input, as pixels of the picture.</summary>
        public void Point(Dictionary<string, JsonElement> input, string to, params string[] names)
        {
            JsonElement? found = names.Select(Element).FirstOrDefault(e => e != null);
            if (found is not { } value) return;

            double[]? numbers = Numbers(value);
            if (numbers is { Length: 4 })
                numbers = new[] { (numbers[0] + numbers[2]) / 2, (numbers[1] + numbers[3]) / 2 };
            if (numbers is not { Length: 2 })
            {
                Problem ??= $"The model named a point that is not two numbers: {Short(value.GetRawText())}.";
                return;
            }

            if (Place(input, to, numbers[0], numbers[1])) Pointed = numbers;
        }

        /// <summary>Puts a point of the grid into the input as pixels. False, with the problem kept, when it cannot be.</summary>
        public bool Place(Dictionary<string, JsonElement> input, string to, double x, double y)
        {
            if (x < 0 || x > Grid || y < 0 || y > Grid)
            {
                Problem ??= $"The model pointed outside the screen picture: [{x:0.##}, {y:0.##}]. Points go from 0 to {Grid}.";
                return false;
            }

            if (width <= 0 || height <= 0)
            {
                Problem ??= "The model pointed at the screen, but it was given no screen picture.";
                return false;
            }

            input[to] = Json(new[] { Pixel(x, width), Pixel(y, height) });
            return true;
        }

        /// <summary>0 is the first pixel and the end of the grid is the last one.</summary>
        private static int Pixel(double grid, int size) =>
            (int)Math.Round(grid * (size - 1) / Grid, MidpointRounding.AwayFromZero);

        private static double[]? Numbers(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Array:
                    var list = new List<double>();
                    foreach (JsonElement item in value.EnumerateArray())
                    {
                        if (AsNumber(item) is not { } number) return null;
                        list.Add(number);
                    }
                    return list.ToArray();

                case JsonValueKind.String:
                    return Regex.Matches(value.GetString() ?? "", @"-?\d+(\.\d+)?")
                        .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();

                case JsonValueKind.Object:
                    return value.TryGetProperty("x", out JsonElement x) && value.TryGetProperty("y", out JsonElement y)
                        && AsNumber(x) is { } left && AsNumber(y) is { } top ? new[] { left, top } : null;

                default:
                    return null;
            }
        }

        private static double? AsNumber(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out double number) && double.IsFinite(number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                && double.IsFinite(number) => number,
            _ => null,
        };

        private static string Short(string text) => text.Length <= 60 ? text : text[..60] + "...";
    }
}
