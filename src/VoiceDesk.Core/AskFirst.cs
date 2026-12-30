using System.Text.Json;

namespace VoiceDesk.Core;

/// <summary>
/// The lock in front of the hands: an action that sends, deletes, pays or cannot be undone waits for
/// the person's own click on a question on the screen. What the brain says or was told does not
/// open it. The idea comes from Freefall and WinDive (both MIT).
/// </summary>
public sealed class AskFirst : IOperator
{
    private const string OnlyAClick =
        " Only the person's own click on Allow, on the screen, permits this. A spoken or typed yes does not. Do not try it another way.";

    public const string Refused = "Not done: the person was asked on the screen and said no." + OnlyAClick;
    public const string NoAnswer = "Not done: the person was asked on the screen and did not answer in time." + OnlyAClick;
    public const string WentOn = "Not done: the person was asked on the screen and did something else instead." + OnlyAClick;
    public const string CouldNotAsk = "Not done: it needs the person's yes, and VoiceDesk could not ask for it." + OnlyAClick;
    public const string Moved = "Not done: the person said yes, but by then something else was there. Look again. If it is still needed, do it again and they are asked again." + OnlyAClick;
    public const string HeldOver = "Not done: this may delete or send something, and the person cannot be asked while you hold the mouse button. Let go somewhere harmless first, then use left_click, left_click_drag or the key." + OnlyAClick;

    public const string MenuClosed = "Not done: the person said yes, but the menu closed when they answered. Open the same menu again with right_click on the same thing and click the same item within 15 seconds. It then goes through once, without another question." + OnlyAClick;

    public const string MenuLost = "Not done: the person said yes, but the menu closed when they answered, and VoiceDesk cannot tell what the menu belonged to. Do the same with a key, like Delete, or with a button outside of a menu. They are then asked again." + OnlyAClick;

    /// <summary>How long a yes for an item of a closed menu holds.</summary>
    public const int MenuMs = 15_000;

    /// <summary>How long the person has to answer. After that it is a no.</summary>
    public const int AnswerMs = 60_000;

    /// <summary>The most of an unfinished line that is remembered.</summary>
    private const int LongestLine = 4000;

    private const int Delete = 0x2E;

    private static readonly int[] Return = { Keys.Enter }, Space = { 0x20 }, Letter = { 'A' };

    /// <summary>Boxes of these programs run what is typed into them: the Run box, the address bar, the start menu.</summary>
    private static readonly HashSet<string> Runners = new() { "explorer", "searchhost", "startmenuexperiencehost", "powertoys.powerlauncher" };

    private readonly IOperator _inner;
    private readonly INames _names;
    private readonly IApprover _approver;
    private readonly Func<View> _view;
    private readonly Func<(int X, int Y)> _where;
    private readonly Action<int, int>? _pointing;
    private readonly int _answerMs;
    private readonly Func<long> _now;

    /// <summary>The brain holds the left mouse button down, so moving the mouse drags.</summary>
    private volatile bool _held;

    /// <summary>What was typed since the last Return, and whether that is all there is on the line.</summary>
    private string _line = "";
    private bool _sure = true;

    /// <summary>Where that was typed.</summary>
    private ScreenPart? _typedInto;

    /// <summary>What the right button was last pressed on, as long as nothing else was done since. Its menu may be open.</summary>
    private ScreenPart? _menuOf;

    /// <summary>A yes for an item of a menu that closed before the item could be clicked.</summary>
    private Grant? _pass;

    private sealed record Grant(ScreenPart Item, ScreenPart MenuOf, long Until);

    /// <param name="view">How the picture of the brain lies on the screen right now, the same as the operator sees it.</param>
    /// <param name="where">Where the mouse is, in real screen pixels.</param>
    /// <param name="pointing">Told the point before its name is read, so that our own pill does not answer for what is under it.</param>
    public AskFirst(IOperator inner, INames names, IApprover approver, Func<View> view, Func<(int X, int Y)> where,
        Action<int, int>? pointing = null, int answerMs = AnswerMs, Func<long>? now = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _names = names ?? throw new ArgumentNullException(nameof(names));
        _approver = approver ?? throw new ArgumentNullException(nameof(approver));
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _where = where ?? throw new ArgumentNullException(nameof(where));
        _pointing = pointing;
        _answerMs = answerMs;
        _now = now ?? (() => Environment.TickCount64);
    }

    public bool Changed => _inner.Changed;

    public Picture Look(CancellationToken stop)
    {
        // The brain thinks for a second or more after a look. By then the program in front has its names ready.
        _names.Wake();
        return _inner.Look(stop);
    }

    public void LetGo()
    {
        _held = false;
        _inner.LetGo();
    }

    public ActionResult Do(string action, IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        input ??= new Dictionary<string, JsonElement>();
        try
        {
            stop.ThrowIfCancellationRequested();
            if (action is not ("left_click" or "right_click" or "mouse_move" or "screenshot" or "zoom" or "wait" or "cursor_position"))
                (_menuOf, _pass) = (null, null);
            return action switch
            {
                "left_click" or "right_click" or "middle_click" or "double_click" or "triple_click" => Click(action, input, stop),
                "left_click_drag" => Drag(input, stop),
                "left_mouse_down" => ButtonDown(input, stop),
                "left_mouse_up" => ButtonUp(input, stop),
                "mouse_move" or "scroll" => Pass(action, input, stop),
                "key" => Press(input, stop),
                "hold_key" => Hold(input, stop),
                "type" => Type(input, stop),
                _ => _inner.Do(action, input, stop),
            };
        }
        catch (Exception problem) when (problem is not OperationCanceledException)
        {
            return ActionResult.Fail("Not done: " + problem.Message);
        }
    }

    // ---- The mouse ----

    private ActionResult Click(string action, IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        // A point the operator will refuse needs no question.
        if (!Point(input, "coordinate", out (int X, int Y)? at)) return _inner.Do(action, input, stop);

        // The right button pastes into a terminal, and the middle one into some.
        if (action is "right_click" or "middle_click") _sure = false;
        (ScreenPart? menuOf, Grant? pass) = (_menuOf, _pass);
        (_menuOf, _pass) = (null, null);
        bool Asks(ScreenPart part) => Risk.Click(part) && !(action == "left_click" && Passes(pass, part, menuOf));
        string of = menuOf == null ? "" : " in the menu of " + Named(menuOf);

        if (Gate(() => At(at), part => Asks(part) ? Clicking(part) + of : null, stop, out ScreenPart part, out _) is { } no)
        {
            // The click on the question closes some menus, and then the item can never be reached. A yes
            // for it holds a little longer, but only for the menu of the very same thing.
            if (no.Text != Moved || action != "left_click" || menuOf == null) return no;
            // The same yes must not fit another file, so it has to be clear what the menu belongs to.
            if (!menuOf.Read || menuOf.Whole || Risk.Clean(menuOf.Name).Length == 0 || !part.Read || Risk.Clean(part.Name).Length == 0)
                return ActionResult.Fail(MenuLost);
            _pass = new Grant(part, menuOf, _now() + MenuMs);
            return ActionResult.Fail(MenuClosed);
        }
        if (action == "right_click")
        {
            _menuOf = part;
            if (pass != null && Same(pass.MenuOf, part)) _pass = pass;
        }
        return _inner.Do(action, input, stop);
    }

    /// <summary>True when the person said yes to this very item a moment ago, and it is in the menu of the same thing again.</summary>
    private bool Passes(Grant? pass, ScreenPart part, ScreenPart? menuOf) =>
        pass != null && menuOf != null && part.Read && _now() <= pass.Until && Same(pass.MenuOf, menuOf)
        // An item of a menu is made new each time the menu opens, so its number is another one.
        && part.Name == pass.Item.Name && part.Kind == pass.Item.Kind && part.Program == pass.Item.Program && part.Window == pass.Item.Window;

    private ActionResult Drag(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        if (!Point(input, "start_coordinate", out (int X, int Y)? from) || from == null
            || !Point(input, "coordinate", out (int X, int Y)? to) || to == null)
            return _inner.Do("left_click_drag", input, stop);

        // The end first: it is where things get deleted. A drag inside one button is a click on it.
        return Gate(() => At(to), part => Risk.Drop(part) ? "Drop something on " + Named(part) : null, stop, out _, out _)
            ?? Gate(() => At(from), part => Risk.Click(part) ? "Drag from " + Named(part) : null, stop, out _, out _)
            ?? _inner.Do("left_click_drag", input, stop);
    }

    private ActionResult ButtonDown(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        if (Gate(() => At(null), part => Risk.Click(part) ? Clicking(part) : null, stop, out _, out _) is { } no) return no;
        ActionResult result = _inner.Do("left_mouse_down", input, stop);
        _held = !result.Failed;
        return result;
    }

    private ActionResult ButtonUp(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        ActionResult result = _inner.Do("left_mouse_up", input, stop);
        if (!result.Failed) _held = false;
        return result;
    }

    /// <summary>
    /// Moves of the mouse. With the button held, they end a drag that began harmless. The person cannot
    /// be asked in the middle of it: their own hand on the mouse would let go. So such a move is refused.
    /// </summary>
    private ActionResult Pass(string action, IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        if (_held && Point(input, "coordinate", out (int X, int Y)? to) && to != null && Risk.Drop(Read(() => At(to))))
            return ActionResult.Fail(HeldOver);
        return _inner.Do(action, input, stop);
    }

    // ---- The keyboard ----

    private ActionResult Press(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        // Read just as the operator reads it. What cannot be read here it refuses as well.
        if (Text(input) is not { } text || Keys.Parse(text, out _) is not { } presses || !Repeat(input, out int repeat))
            return _inner.Do("key", input, stop);

        if (!presses.Exists(Risk.MayMatter))
        {
            Lost(presses);
            return _inner.Do("key", input, stop);
        }

        // Every press may move the keyboard to another control or open a dialog. So a row of keys is
        // cut up, and what has the keyboard is read right before each press that can do harm.
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var row = new List<(string Word, int[] Keys)>();
        for (int round = 0; round < repeat; round++)
            for (int i = 0; i < words.Length; i++) row.Add((words[i], presses[i]));

        ScreenPart? before = null;
        for (int at = 0; at < row.Count;)
        {
            int end = at;
            while (end < row.Count && !Risk.MayMatter(row[end].Keys)) end++;
            if (end == at)
            {
                (string word, int[] keys) = row[at];
                int same = at + 1;
                while (same < row.Count && row[same].Word == word) same++;

                // Delete goes on doing the same thing, so a run of it is one question.
                bool deletes = keys.Contains(Delete);
                int times = deletes ? same - at : 1;
                string press = "Press " + word + (times > 1 ? $" {times} times" : "");
                if (Gate(_names.Focus, part => Pressing(keys, press, "", part), stop, out ScreenPart focus, out _) is { } no)
                    return at == 0 ? no : no with { Text = no.Text + " The keys before it were pressed." };

                // A text that took one line break and still has the keyboard takes the others too.
                bool stays = before != null && focus.Kind == PartKind.TextBox && !focus.Terminal && Same(before, focus);
                end = deletes || stays ? same : at + 1;
                before = focus;
            }

            ActionResult result = at == 0 && end == row.Count
                ? _inner.Do("key", input, stop)
                : _inner.Do("key", Input("text", string.Join(' ', row.Skip(at).Take(end - at).Select(press => press.Word))), stop);
            for (; at < end; at++) Pressed(row[at].Keys);
            if (result.Failed) return result;
        }
        return ActionResult.Ok();
    }

    private ActionResult Hold(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        if (Text(input) is { } text && Keys.Parse(text, out _) is [var keys])
        {
            if (Risk.MayMatter(keys)
                && Gate(_names.Focus, part => Pressing(keys, "Press " + text.Trim(), "", part), stop, out _, out _) is { } no) return no;
            Pressed(keys);
        }
        return _inner.Do("hold_key", input, stop);
    }

    private ActionResult Type(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        if (Text(input) is not { Length: > 0 } text) return _inner.Do("type", input, stop);

        // A line break is a press of Return and a tab a press of Tab, so a text can walk to a button and
        // press it. After every tab, and after a line break, what has the keyboard is read again.
        ScreenPart? before = null;
        for (int at = 0; at < text.Length;)
        {
            string rest = text[at..];
            int tab = rest.IndexOf('\t');
            string part = tab < 0 ? rest : rest[..(tab + 1)];
            int line = part.IndexOf('\n');
            string words = line < 0 ? part : part[..line];

            if (Gate(_names.Focus, there =>
                {
                    if (there.Terminal) return rest.LastIndexOf('\n') is >= 0 and var last ? Pressing(Return, "Type and run", rest[..last], there) : null;
                    // A dialog takes a typed letter, and a button a space, for a press. A program that is only
                    // slow must not make a question of every sentence, but after a tab nobody knows where this lands.
                    if (words.Any(char.IsLetter) && Pressing(Letter, "Type", words, there) is { } letter) return letter;
                    if (words.Contains(' ') && (there.Read || at > 0 || words.Trim().Length == 0)
                        && Pressing(Space, "Type", words, there) is { } space) return space;
                    // A text box takes all of the lines on one yes, so all of them are shown.
                    return line < 0 ? null : Pressing(Return, "Press Return", there.Kind == PartKind.TextBox ? part : words, there);
                }, stop, out ScreenPart focus, out bool asked) is { } no)
                return at == 0 ? no : no with { Text = no.Text + " The text before it was typed." };

            string piece = part;
            if (focus.Terminal) piece = rest;
            // A text that took one line break and still has the keyboard takes the others too.
            else if (line >= 0 && !(focus.Kind == PartKind.TextBox && (asked || Same(before, focus)))) piece = part[..(line + 1)];
            if (line >= 0) before = focus;

            if (Typed(piece, focus, piece.Length == text.Length ? input : Input("text", piece), stop) is { Failed: true } failed) return failed;
            at += piece.Length;
        }
        return ActionResult.Ok();
    }

    private ActionResult Typed(string text, ScreenPart into, IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        ActionResult result;
        try
        {
            result = _inner.Do("type", input, stop);
        }
        catch (OperationCanceledException)
        {
            _sure = false; // stopped halfway, so nobody knows how much of it is on the line
            throw;
        }

        int end = text.LastIndexOf('\n');
        if (end >= 0 || !(_typedInto == null || Same(_typedInto, into) || into.Terminal)) _line = "";
        if (end >= 0) _sure = true;
        _typedInto = into;
        // In a terminal a tab fills in the rest of a word, and what it filled in is not known here.
        if (text.IndexOf('\t', end + 1) >= 0) _sure = false;
        _line += text[(end + 1)..];
        if (_line.Length > LongestLine) _line = _line[^LongestLine..];
        if (result.Failed) _sure = false;
        return result;
    }

    /// <summary>Keeps up with the line in a terminal: Return ends it, and any other key may change it unseen.</summary>
    private void Pressed(int[] keys)
    {
        if (keys is [Keys.Enter]) (_line, _sure) = ("", true);
        else if (!keys.All(Keys.IsModifier)) _sure = false;
    }

    private void Lost(List<int[]> presses) => presses.ForEach(Pressed);

    /// <summary>What to ask about this press, or null when it does no harm.</summary>
    private string? Pressing(int[] keys, string press, string typed, ScreenPart part)
    {
        if (keys.Contains(Keys.Enter) && (part.Terminal || (part.Read && Runners.Contains(part.Program)))
            && Running(part, typed) is { } command) return "Run: " + command;

        if (!Risk.Press(keys, part)) return null;
        string what = press + (part.Read && Risk.Clean(part.Name).Length == 0 ? "" : " on " + Named(part));
        if (part.DefaultButton is { Length: > 0 } button && part.Kind != PartKind.Button) what += $", which presses \"{Risk.Clean(button)}\"";
        // What was typed into the same box before goes along with it.
        if (keys.Contains(Keys.Enter) && part.Kind == PartKind.TextBox && Same(_typedInto, part)) typed = _line + typed;
        return typed.Trim().Length == 0 ? what : $"{what}: {Risk.Ends(typed)}";
    }

    /// <summary>The command a Return would run, when it needs a yes.</summary>
    private string? Running(ScreenPart part, string typed)
    {
        string line = _line + typed;
        if (Risk.Harm(line) is { } harm) return harm;
        if (!part.Terminal) return null;

        // The line may hold more than was typed: something out of the history, or pasted. A long one takes several rows.
        string[] shown = part.Lines.Where(row => !string.IsNullOrWhiteSpace(row)).ToArray();
        string seen = string.Join('\n', shown.TakeLast(_sure ? 1 : 3));
        if (Risk.Harm(seen) is { } there) return there;
        return !_sure && shown.Length == 0 ? "a command that VoiceDesk could not read" : null;
    }

    // ---- The question ----

    /// <summary>
    /// Reads what is there and asks the person when there is something to ask. Null when the action may
    /// go on: nothing to ask, or a yes and the very same thing still there.
    /// </summary>
    private ActionResult? Gate(Func<ScreenPart> read, Func<ScreenPart, string?> ask, CancellationToken stop, out ScreenPart part, out bool asked)
    {
        part = Read(read);
        asked = false;
        if (ask(part) is not { } what) return null;

        asked = true;
        // The person's click on the question would let go of what the brain is dragging.
        if (_held) return ActionResult.Fail(HeldOver);
        (int X, int Y) mouse = _where();
        Verdict? verdict = Answer(new Question(what, Risk.Clean(part.Window)), stop, out bool broke);
        if (broke) return ActionResult.Fail(CouldNotAsk);
        if (verdict != Verdict.Allowed)
            return ActionResult.Fail(verdict switch { null => NoAnswer, Verdict.TookOver => WentOn, _ => Refused });

        // The person's hand took the mouse to the question. An action without a point of its own needs it back.
        if (_where() != mouse) Back(mouse, stop);

        // A minute may have passed. The yes was for what they were shown, not for what is there now.
        ScreenPart now = Read(read);
        stop.ThrowIfCancellationRequested();
        if (!Same(part, now)) return ActionResult.Fail(Moved);
        part = now;
        return null;
    }

    /// <summary>The person's answer. Null when none came in time. A stop goes up, also when a yes came with it.</summary>
    private Verdict? Answer(Question question, CancellationToken stop, out bool broke)
    {
        broke = false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(_answerMs);
        try
        {
            // The second wait is for a question that does not listen to the token.
            Verdict verdict = _approver.AskAsync(question, limit.Token).WaitAsync(limit.Token).GetAwaiter().GetResult();
            stop.ThrowIfCancellationRequested();
            return verdict;
        }
        catch (OperationCanceledException)
        {
            stop.ThrowIfCancellationRequested();
            return null;
        }
        catch (Exception)
        {
            stop.ThrowIfCancellationRequested();
            broke = true;
            return null;
        }
    }

    private void Back((int X, int Y) mouse, CancellationToken stop)
    {
        View view = _view();
        (int x, int y) = view.ToPicture(mouse.X, mouse.Y);
        if (view.Holds(x, y)) _inner.Do("mouse_move", Input("coordinate", new[] { x, y }), stop);
    }

    private ScreenPart At((int X, int Y)? point)
    {
        (int x, int y) = point ?? _where();
        _pointing?.Invoke(x, y);
        return _names.At(x, y);
    }

    /// <summary>Reads once more when the first try gave nothing: a program that was asleep is awake by then.</summary>
    private static ScreenPart Read(Func<ScreenPart> read)
    {
        try
        {
            ScreenPart part = read();
            return part.Read ? part : read();
        }
        catch (Exception)
        {
            return ScreenPart.Unread("");
        }
    }

    private static bool Same(ScreenPart? one, ScreenPart other)
    {
        if (one == null || one.Read != other.Read || one.Kind != other.Kind || one.Program != other.Program || one.Id != other.Id) return false;
        // The title of a window can count new mail, so it only decides when there is no number to go by.
        return one.Name == other.Name && (one.Id.Length > 0 || one.Window == other.Window);
    }

    private static string Clicking(ScreenPart part) => "Click " + Named(part);

    private static string Named(ScreenPart part)
    {
        if (!part.Read) return "something VoiceDesk could not read";
        string name = Risk.Clean(part.Name);
        if (name.Length == 0) return part.Kind == PartKind.Button ? "a button without a name" : "something without a name";
        string dialog = part.Kind == PartKind.Button && part.Dialog is { } words ? Risk.Clean(words) : "";
        return $"\"{name}\"" + (dialog.Length == 0 ? "" : $" in \"{dialog}\"");
    }

    // ---- Reading what the brain sent, by the same rules as the operator ----

    private static bool Given(IReadOnlyDictionary<string, JsonElement> input, string name, out JsonElement value) =>
        input.TryGetValue(name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    private static string? Text(IReadOnlyDictionary<string, JsonElement> input) =>
        Given(input, "text", out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Whole(JsonElement value, out int whole)
    {
        whole = 0;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number) || !double.IsFinite(number)) return false;
        whole = (int)Math.Clamp(Math.Round(number, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
        return true;
    }

    private static bool Repeat(IReadOnlyDictionary<string, JsonElement> input, out int repeat)
    {
        repeat = 1;
        return !Given(input, "repeat", out JsonElement value) || (Whole(value, out repeat) && repeat is >= 1 and <= 100);
    }

    /// <summary>The point as a spot of the real screen, null when none was named. False when the operator will refuse it.</summary>
    private bool Point(IReadOnlyDictionary<string, JsonElement> input, string name, out (int X, int Y)? spot)
    {
        spot = null;
        if (!Given(input, name, out JsonElement value)) return true;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2
            || !Whole(value[0], out int x) || !Whole(value[1], out int y)) return false;
        View view = _view();
        if (!view.Holds(x, y)) return false;
        spot = view.ToScreen(x, y);
        return true;
    }

    private static IReadOnlyDictionary<string, JsonElement> Input(string name, object value) =>
        new Dictionary<string, JsonElement> { [name] = JsonSerializer.SerializeToElement(value) };
}
