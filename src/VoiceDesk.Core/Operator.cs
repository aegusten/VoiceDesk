using System.Text.Json;

namespace VoiceDesk.Core;

/// <summary>
/// Carries out the brain's computer actions with the real mouse and keyboard. The brain names
/// points in the picture it was sent; here they become points on the real screen.
/// </summary>
public sealed class Operator : IOperator
{
    /// <summary>A zoomed part is enlarged at most this many times. More shows no more, it only blurs.</summary>
    private const double MostZoom = 3;

    /// <summary>A zoomed part is packed at least this sharp: the brain asks for it to read small text.</summary>
    private const int ZoomQuality = 90;

    /// <summary>The longest wait the tool set allows, in seconds.</summary>
    private const int MostSeconds = 300;

    /// <summary>
    /// The wait after the press and before the release of a drag. Without it programs see a click,
    /// or miss the spot where the thing was dropped.
    /// </summary>
    internal const int DragPauseMs = 100;

    /// <summary>
    /// A drag glides this many times slower than a plain move, and never faster than the shortest
    /// time: programs ignore a drag that is too fast.
    /// </summary>
    private const int DragSlowdown = 3, ShortestDragMs = 250;

    /// <summary>
    /// How long a key press is held, and the wait before the next press of a row. Programs miss
    /// presses that are faster.
    /// </summary>
    internal const int KeyHoldMs = 20, KeyGapMs = 20;

    /// <summary>The wheel clicks of a scroll when the brain names no amount, and the most it may ask for.</summary>
    private const int UsualScroll = 3, MostScroll = 100;

    /// <summary>The most times a key press may be repeated in one action.</summary>
    private const int MostRepeat = 100;

    /// <summary>
    /// The wait after an action that may open a window: looks this far apart, until nothing has changed
    /// for that long. It ends at the longest calm wait of the options.
    /// </summary>
    internal const int OpenStepMs = 100, OpenStillMs = 400;

    /// <summary>The wait after an action that may change a window: one calm look is enough, and it ends early.</summary>
    internal const int TouchStepMs = 60, TouchMostMs = 600;

    /// <summary>What an action may do to the windows, which says how long the next one has to wait.</summary>
    private enum Stir { Little, Touch, Open }

    private static readonly IReadOnlyDictionary<string, JsonElement> NoInput = new Dictionary<string, JsonElement>();

    private readonly IScreen _screen;
    private readonly IHands _hands;
    private readonly Options _options;
    private readonly Action<int, CancellationToken> _sleep;
    private readonly Func<Frame, int, Picture> _pack;
    private readonly Action<int, int>? _pointing;
    private readonly Func<bool>? _passwordBox;

    /// <summary>What the action of the moment holds down. One action runs at a time, so one grip serves them all.</summary>
    private readonly Grip _grip;

    /// <summary>The start menu was opened and only typed into since, so what is typed makes it search.</summary>
    private bool _menu;

    /// <summary>The long wait was the last thing that happened, so the next picture need not wait once more.</summary>
    private bool _still;

    /// <param name="sleep">Waits that many ms and throws OperationCanceledException when stopped. Every wait goes through it.</param>
    /// <param name="pack">Packs a frame at a JPEG quality for sending.</param>
    /// <param name="pointing">Told the real screen point right before the mouse moves there, so the app can get its bar out of the way.</param>
    /// <param name="passwordBox">Says whether a password box has the keyboard focus right now. Asked before every action that puts text in.</param>
    public Operator(IScreen screen, IHands hands, Options options,
        Action<int, CancellationToken>? sleep = null,
        Func<Frame, int, Picture>? pack = null,
        Action<int, int>? pointing = null,
        Func<bool>? passwordBox = null)
    {
        _screen = screen;
        _hands = hands;
        _options = options;
        _sleep = sleep ?? Sleep;
        _pack = pack ?? PictureCodec.Jpeg;
        _pointing = pointing;
        _passwordBox = passwordBox;
        _grip = new Grip(hands);
    }

    public bool Changed { get; private set; }

    public ActionResult Do(string action, IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        try
        {
            stop.ThrowIfCancellationRequested();
            return Run(action, input ?? NoInput, stop);
        }
        catch (Exception problem) when (problem is not OperationCanceledException)
        {
            // A wrong input, or hands or a screen that failed. The brain is told why and can try something else.
            // A stop is not caught here: it is no result, it goes up to the caller.
            return ActionResult.Fail("Error: " + problem.Message);
        }
        finally
        {
            // Whatever ended the action, nothing it pressed stays down. After a normal end this finds nothing to do.
            _grip.Release();
        }
    }

    public Picture Look(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        View view = ViewNow();
        if (Changed && !_still) Calm.Wait(_screen, _options, _sleep, stop);

        Frame frame = _screen.Grab(view.Screen, view.Width, view.Height);
        Picture picture = _pack(frame, _options.JpegQuality);
        Changed = false;
        return picture;
    }

    public void LetGo() => _hands.LetGo();

    // The 17 actions.

    private ActionResult Run(string action, IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop) =>
        action switch
        {
            "screenshot" => ActionResult.Seen(Look(stop)),
            "zoom" => Zoom(input, stop),
            "left_click" => Click(MouseButton.Left, 1, action, input, stop),
            "right_click" => Click(MouseButton.Right, 1, action, input, stop),
            "middle_click" => Click(MouseButton.Middle, 1, action, input, stop),
            "double_click" => Click(MouseButton.Left, 2, action, input, stop),
            "triple_click" => Click(MouseButton.Left, 3, action, input, stop),
            "left_click_drag" => Drag(input, stop),
            "mouse_move" => MoveTo(input, stop),
            "left_mouse_down" => ButtonDown(stop),
            "left_mouse_up" => ButtonUp(stop),
            "cursor_position" => Where(),
            "scroll" => Scroll(input, stop),
            "type" => Type(input, stop),
            "key" => Press(input, stop),
            "hold_key" => HoldKey(input, stop),
            "wait" => Wait(input, stop),
            _ => throw new Wrong($"Unknown action: {action}. It is not one this computer can carry out."),
        };

    // Each action checks all of its input before it touches anything: a wrong input must not leave
    // half an action behind. Changed is set before the first touch, so an action that fails or is
    // stopped halfway still makes the next picture wait for a calm screen.

    private ActionResult Zoom(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        View view = ViewNow();
        int[] corners = Region(input, view);

        // Changed stays as it is: the brain sees only a part here, so the next whole picture must still wait for calm.
        if (Changed && !_still) Calm.Wait(_screen, _options, _sleep, stop);

        // Taken at the real pixels of the screen, not from the smaller picture, so small text gets readable.
        ScreenBox area = view.ToScreen(corners[0], corners[1], corners[2], corners[3]);
        double grow = Math.Min(MostZoom, Math.Min((double)view.Width / area.Width, (double)view.Height / area.Height));
        int width = Math.Clamp((int)Math.Round(area.Width * grow), 1, view.Width);
        int height = Math.Clamp((int)Math.Round(area.Height * grow), 1, view.Height);

        Frame frame = _screen.Grab(area, width, height);
        return ActionResult.Seen(_pack(frame, Math.Max(_options.JpegQuality, ZoomQuality)));
    }

    private ActionResult Click(MouseButton button, int times, string action,
        IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        (int X, int Y)? spot = SpotIfGiven(input, "coordinate", ViewNow());
        int[] keys = Modifiers(input, action);

        Touched();
        if (spot is { } to) Glide(to, _options.GlideMs, stop);
        else Here();
        KeysDown(keys, stop);
        _hands.Click(button, times);
        return Settle(stop, times == 2 ? Stir.Open : Stir.Touch);
    }

    private ActionResult Drag(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        View view = ViewNow();
        (int X, int Y) from = Spot(input, "start_coordinate", view);
        (int X, int Y) to = Spot(input, "coordinate", view);
        int[] keys = Modifiers(input, "left_click_drag");

        Touched();
        Glide(from, _options.GlideMs, stop);
        KeysDown(keys, stop);
        _grip.Button(MouseButton.Left);
        Pause(DragPauseMs, stop);
        Glide(to, Math.Max(ShortestDragMs, _options.GlideMs * DragSlowdown), stop);
        Pause(DragPauseMs, stop);
        return Settle(stop);
    }

    private ActionResult MoveTo(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        (int X, int Y) to = Spot(input, "coordinate", ViewNow());

        Touched();
        Glide(to, _options.GlideMs, stop);
        return Settle(stop);
    }

    private ActionResult ButtonDown(CancellationToken stop)
    {
        Touched();
        _grip.Button(MouseButton.Left);
        Pause(_options.AfterActionMs, stop);

        // The brain lets go itself, with left_mouse_up. Only a stop or a failure before this line lets go here.
        _grip.Keep();
        return ActionResult.Ok();
    }

    private ActionResult ButtonUp(CancellationToken stop)
    {
        Touched();
        _hands.Up(MouseButton.Left);
        return Settle(stop, Stir.Touch);
    }

    private ActionResult Where()
    {
        (int x, int y) = _hands.Where();
        (int pictureX, int pictureY) = ViewNow().ToPicture(x, y);
        return ActionResult.Ok($"X={pictureX}, Y={pictureY}");
    }

    /// <summary>The mouse acts where it already is. Our own window may be right under it, so it is told as well.</summary>
    private void Here()
    {
        if (_pointing == null) return;
        (int x, int y) = _hands.Where();
        _pointing(x, y);
    }

    private ActionResult Scroll(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        (int X, int Y)? spot = SpotIfGiven(input, "coordinate", ViewNow());
        (int sign, bool sideways) = Direction(input);
        int clicks = Count(input, "scroll_amount", UsualScroll, 1, MostScroll);
        int[] keys = Modifiers(input, "scroll");

        Touched();
        if (spot is { } to) Glide(to, _options.GlideMs, stop);
        else Here();
        KeysDown(keys, stop);
        _hands.Wheel(sign * clicks, sideways);
        return Settle(stop);
    }

    private ActionResult Type(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        string text = Text(input, "text", "the text to type");
        if (InPasswordBox()) return ActionResult.Fail(Texts.PasswordBox);

        bool menu = _menu;
        Touched();
        _menu = menu;
        _hands.Type(text, stop);
        return Settle(stop, menu || text.EndsWith('\n') ? Stir.Open : Stir.Little);
    }

    private ActionResult Press(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        List<int[]> presses = Presses(input);
        int repeat = Count(input, "repeat", 1, 1, MostRepeat);
        if (presses.Any(PutsTextIn) && InPasswordBox()) return ActionResult.Fail(Texts.PasswordBox);

        Touched();
        bool first = true;
        for (int round = 0; round < repeat; round++)
        {
            foreach (int[] keys in presses)
            {
                if (!first) Pause(KeyGapMs, stop);
                first = false;

                KeysDown(keys, stop);
                Pause(KeyHoldMs, stop);
                Free();
            }
        }
        _menu = presses[^1] is [Keys.Win];
        return Settle(stop, presses.Max(StirOf));
    }

    private ActionResult HoldKey(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        List<int[]> presses = Presses(input);
        if (presses.Count != 1)
            throw new Wrong("The parameter text of hold_key must name one key or one combination, like shift or ctrl+shift. Use the key action for several presses in a row.");
        // A time too short to count in ms is still a hold.
        int ms = Math.Max(1, Millis(input, "duration", zeroAllowed: false));
        if (PutsTextIn(presses[0]) && InPasswordBox()) return ActionResult.Fail(Texts.PasswordBox);

        Touched();
        KeysDown(presses[0], stop);
        Pause(ms, stop);
        return Settle(stop);
    }

    // The lock on password boxes. The brain is told never to type a password, and this holds even when it tries.

    /// <summary>
    /// True when a password box has the keyboard focus. A check that breaks counts as "no": the lock is the
    /// second line behind the brain's own rule, and a broken check must not stop all typing.
    /// </summary>
    private bool InPasswordBox()
    {
        if (_passwordBox == null) return false;
        try { return _passwordBox(); }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// True for a press that puts text into a box: a letter, digit, sign or space on its own or with Shift,
    /// and the two ways to paste. Enter, Tab, the arrows and shortcuts like ctrl+a put nothing in.
    /// </summary>
    private static bool PutsTextIn(int[] keys)
    {
        bool ctrl = keys.Contains(Keys.Ctrl), alt = keys.Contains(Keys.Alt), win = keys.Contains(Keys.Win), shift = keys.Contains(Keys.Shift);
        foreach (int key in keys)
        {
            if (Keys.IsModifier(key)) continue;
            if (ctrl && !alt && !win && key == 0x56) return true;        // ctrl+v
            if (shift && !ctrl && !alt && !win && key == 0x2D) return true; // shift+insert
            if (!ctrl && !alt && !win && IsTextKey(key)) return true;
        }
        return false;
    }

    private static bool IsTextKey(int vk) =>
        vk == 0x20 || vk is >= 0x30 and <= 0x39 || vk is >= 0x41 and <= 0x5A || vk is >= 0x60 and <= 0x6F
        || vk is >= 0xBA and <= 0xC0 || vk is >= 0xDB and <= 0xDF || vk == 0xE2;

    /// <summary>
    /// What a key press may do to the windows. Return and every press with super start programs and open
    /// pages. A shortcut, Escape and the function keys move the focus or close something.
    /// </summary>
    private static Stir StirOf(int[] keys)
    {
        if (keys.Contains(Keys.Enter) || keys.Contains(Keys.Win)) return Stir.Open;
        bool shortcut = keys.Contains(Keys.Ctrl) || keys.Contains(Keys.Alt);
        return shortcut || keys.Any(key => key is 0x1B or >= 0x70 and <= 0x87) ? Stir.Touch : Stir.Little;
    }

    private ActionResult Wait(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        Pause(Millis(input, "duration", zeroAllowed: true), stop);
        _still = false;
        return ActionResult.Ok();
    }

    // What the actions share.

    /// <summary>The screen can change its size between two actions, so the mapping is made new each time.</summary>
    private View ViewNow() => new(_screen.Bounds, _options.LongestSide);

    /// <summary>Moves the mouse to a point of the real screen, after the app was told where it is about to go.</summary>
    private void Glide((int X, int Y) to, int glideMs, CancellationToken stop)
    {
        _pointing?.Invoke(to.X, to.Y);
        _hands.Move(to.X, to.Y, Math.Max(0, glideMs), stop);
    }

    /// <summary>
    /// Presses the keys to hold, in order. A stop is looked for before each key and once more after
    /// the last: a key pressed alone after a stop does harm (super opens the Start menu), and so
    /// does the click that would follow.
    /// </summary>
    private void KeysDown(int[] keys, CancellationToken stop)
    {
        foreach (int key in keys)
        {
            stop.ThrowIfCancellationRequested();
            _grip.Key(key);
        }
        stop.ThrowIfCancellationRequested();
    }

    /// <summary>Called right before the first touch of an action: the screen may be another one from here on.</summary>
    private void Touched()
    {
        Changed = true;
        _still = false;
        _menu = false;
    }

    /// <summary>
    /// The end of every action that can change the screen: let go of what was held, then give the
    /// program under the mouse a breath to keep up. After an action that may open or change a window
    /// it goes on until the screen is calm, so that the next action does not outrun the window. The
    /// wait is here and not in front of the next action, because whether the person took over and
    /// whether a password box has the focus are checked after it, right before the next touch.
    /// </summary>
    private ActionResult Settle(CancellationToken stop, Stir stir = Stir.Little)
    {
        Free();
        Pause(_options.AfterActionMs, stop);
        if (stir == Stir.Touch)
        {
            Calm.Wait(_screen, 0, TouchStepMs, 0, Math.Min(TouchMostMs, _options.CalmMostMs), _sleep, stop);
        }
        else if (stir == Stir.Open)
        {
            Calm.Wait(_screen, 0, OpenStepMs, OpenStillMs, _options.CalmMostMs, _sleep, stop);
            _still = true;
        }
        return ActionResult.Ok();
    }

    /// <summary>
    /// Lets go of what is held when all went well. A key that cannot be let go makes the action
    /// fail, so the brain knows something may still be down.
    /// </summary>
    private void Free()
    {
        if (_grip.Release() is { } stuck) throw stuck;
    }

    private void Pause(int ms, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (ms > 0) _sleep(ms, stop);
    }

    /// <summary>The wait used when none is given. A stop ends it at once.</summary>
    private static void Sleep(int ms, CancellationToken stop)
    {
        if (stop.WaitHandle.WaitOne(ms)) throw new OperationCanceledException(stop);
    }

    /// <summary>
    /// The keys and buttons an action holds down. Whatever ends the action, a stop and a failure too,
    /// they are let go again, the last one pressed first.
    /// </summary>
    private sealed class Grip(IHands hands)
    {
        private readonly List<Action> _releases = new();

        public void Key(int key)
        {
            // Noted before the press: a press that fails halfway must still be let go.
            _releases.Add(() => hands.KeyUp(key));
            hands.KeyDown(key);
        }

        public void Button(MouseButton button)
        {
            _releases.Add(() => hands.Up(button));
            hands.Down(button);
        }

        /// <summary>Forgets what is held without letting go: left_mouse_down ends with the button still down.</summary>
        public void Keep() => _releases.Clear();

        /// <summary>
        /// Lets go of everything. A release that fails does not keep the others down, and it does not
        /// throw: that would hide a stop on its way up. The first failure is given back instead.
        /// </summary>
        public Exception? Release()
        {
            Exception? failure = null;
            for (int i = _releases.Count - 1; i >= 0; i--)
            {
                try
                {
                    _releases[i]();
                }
                catch (Exception problem)
                {
                    failure ??= problem;
                }
            }
            _releases.Clear();
            return failure;
        }
    }

    // Reading what the brain sent.

    /// <summary>A wrong input from the brain. Its message goes back to the brain as the result of the action.</summary>
    private sealed class Wrong(string message) : Exception(message);

    /// <summary>True when the brain sent this parameter. A null counts as not sent.</summary>
    private static bool Given(IReadOnlyDictionary<string, JsonElement> input, string name, out JsonElement value) =>
        input.TryGetValue(name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    private static bool Number(JsonElement value, out double number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number) && double.IsFinite(number);
    }

    /// <summary>The brain may send 960.0 or 959.6 for a pixel. A number too big for a pixel stays too big.</summary>
    private static int Whole(double number) =>
        (int)Math.Clamp(Math.Round(number, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);

    /// <summary>A list of exactly that many numbers, each rounded. Null when it is anything else.</summary>
    private static int[]? Wholes(JsonElement list, int count)
    {
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() != count) return null;

        var wholes = new int[count];
        int at = 0;
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (!Number(item, out double number)) return null;
            wholes[at++] = Whole(number);
        }
        return wholes;
    }

    /// <summary>A point the brain named in its picture, as a point of the real screen.</summary>
    private static (int X, int Y) Spot(IReadOnlyDictionary<string, JsonElement> input, string name, View view) =>
        SpotIfGiven(input, name, view)
        ?? throw new Wrong($"The parameter {name} is missing. Give it as [x, y] in pixels of the picture.");

    /// <summary>Like <see cref="Spot"/>, but null when the brain named no point.</summary>
    private static (int X, int Y)? SpotIfGiven(IReadOnlyDictionary<string, JsonElement> input, string name, View view)
    {
        if (!Given(input, name, out JsonElement value)) return null;

        int[]? point = Wholes(value, 2);
        if (point == null)
            throw new Wrong($"The parameter {name} must be [x, y]: two numbers in pixels of the picture.");

        if (!view.Holds(point[0], point[1]))
            throw new Wrong($"The point ({point[0]}, {point[1]}) in {name} is outside the picture. The picture is {view.Width} x {view.Height} pixels, so x runs from 0 to {view.Width - 1} and y from 0 to {view.Height - 1}.");
        return view.ToScreen(point[0], point[1]);
    }

    /// <summary>The corners of the part to zoom into, checked to lie inside the picture.</summary>
    private static int[] Region(IReadOnlyDictionary<string, JsonElement> input, View view)
    {
        const string shape = "[x0, y0, x1, y1], the top left and the bottom right corner in pixels of the picture";
        if (!Given(input, "region", out JsonElement region))
            throw new Wrong($"The parameter region is missing. Give it as {shape}.");

        int[]? corners = Wholes(region, 4);
        if (corners == null)
            throw new Wrong($"The parameter region must be four numbers: {shape}.");

        // The bottom right corner may sit on the edge itself: [0, 0, width, height] is the whole picture.
        bool inside = corners[0] >= 0 && corners[1] >= 0 && corners[2] <= view.Width && corners[3] <= view.Height;
        if (!inside || corners[0] >= corners[2] || corners[1] >= corners[3])
            throw new Wrong($"The region [{string.Join(", ", corners)}] is not a part of the picture. The picture is {view.Width} x {view.Height} pixels, and the top left corner comes first.");
        return corners;
    }

    /// <summary>A text the brain sent. It may be empty.</summary>
    private static string Text(IReadOnlyDictionary<string, JsonElement> input, string name, string what)
    {
        if (!Given(input, name, out JsonElement value))
            throw new Wrong($"The parameter {name} is missing. Give {what}.");
        if (value.ValueKind != JsonValueKind.String)
            throw new Wrong($"The parameter {name} must be a string: {what}.");
        return value.GetString()!;
    }

    /// <summary>The key presses named in text, each a list of keys held together.</summary>
    private static List<int[]> Presses(IReadOnlyDictionary<string, JsonElement> input)
    {
        string text = Text(input, "text", "the key to press, like Return or ctrl+s");
        return Keys.Parse(text, out string problem) ?? throw new Wrong(problem);
    }

    /// <summary>The keys to hold during a click or a scroll. Only keys that are made for holding are taken.</summary>
    private static int[] Modifiers(IReadOnlyDictionary<string, JsonElement> input, string action)
    {
        if (!Given(input, "text", out _)) return [];

        string text = Text(input, "text", "the keys to hold, like shift or ctrl+shift");
        if (string.IsNullOrWhiteSpace(text)) return [];

        List<int[]>? presses = Keys.Parse(text, out string problem);
        if (presses == null) throw new Wrong(problem);

        int[] keys = presses.SelectMany(press => press).Distinct().ToArray();
        if (!keys.All(Keys.IsModifier))
            throw new Wrong($"The parameter text of {action} may only name keys to hold: shift, ctrl, alt, super, or several joined like ctrl+shift. Press other keys with the key action.");
        return keys;
    }

    /// <summary>Which way the wheel turns. For the hands plus is up or right, minus is down or left.</summary>
    private static (int Sign, bool Sideways) Direction(IReadOnlyDictionary<string, JsonElement> input)
    {
        const string ways = "It must be \"up\", \"down\", \"left\" or \"right\".";
        if (!Given(input, "scroll_direction", out JsonElement value))
            throw new Wrong("The parameter scroll_direction is missing. " + ways);

        string? way = value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim().ToLowerInvariant() : null;
        return way switch
        {
            "up" => (1, false),
            "down" => (-1, false),
            "right" => (1, true),
            "left" => (-1, true),
            _ => throw new Wrong("The parameter scroll_direction is not a way to scroll. " + ways),
        };
    }

    /// <summary>A whole number within limits, or the usual one when the brain sent none.</summary>
    private static int Count(IReadOnlyDictionary<string, JsonElement> input, string name, int usual, int least, int most)
    {
        if (!Given(input, name, out JsonElement value)) return usual;

        if (!Number(value, out double number) || Whole(number) < least || Whole(number) > most)
            throw new Wrong($"The parameter {name} must be a number from {least} to {most}.");
        return Whole(number);
    }

    /// <summary>A time the brain gave in seconds, as ms.</summary>
    private static int Millis(IReadOnlyDictionary<string, JsonElement> input, string name, bool zeroAllowed)
    {
        string range = zeroAllowed ? $"from 0 to {MostSeconds}" : $"above 0 and at most {MostSeconds}";
        if (!Given(input, name, out JsonElement value))
            throw new Wrong($"The parameter {name} is missing. Give a number of seconds {range}.");

        if (!Number(value, out double seconds) || seconds < 0 || seconds > MostSeconds || (seconds == 0 && !zeroAllowed))
            throw new Wrong($"The parameter {name} must be a number of seconds {range}.");
        return (int)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
    }
}
