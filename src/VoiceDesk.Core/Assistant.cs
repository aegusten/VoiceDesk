using System.Text.Json;

namespace VoiceDesk.Core;

/// <summary>
/// Runs one spoken command from the person's words to the final answer: it asks the brain, carries out
/// the calls of each turn and reports back, round after round. The safety rules of the design live
/// here, so that no other part can skip them.
/// </summary>
public sealed class Assistant
{
    private const string NoPicture = "No screen picture: a window the person keeps private is open.";
    private const string ManySteps = "Not executed: paused after many steps. The person was asked whether to go on.";
    private const string OwnProblem = "May not have been executed: VoiceDesk ran into a problem of its own. Look at the screen picture before you go on.";

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase) { "stop", "стоп" };

    private static readonly HashSet<string> FreshWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "new task", "start over", "новая задача", "начни заново",
    };

    /// <summary>Said after a drawing, these mean the drawing. Else they are a task like any other.</summary>
    private static readonly HashSet<string> ClearWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "clear", "clear it", "clear that", "clear the screen", "clear the drawing",
        "убери", "убери это", "убери рисунок", "сотри", "сотри это", "очисти экран",
    };

    private readonly IBrain _brain;
    private readonly IOperator _op;

    /// <summary>Opens a program when the words are only that, and gives its name.</summary>
    private readonly Func<string, string?>? _openProgram;
    private readonly IVoice _voice;
    private readonly IGuard _guard;
    private readonly Options _options;
    private readonly Action<Note>? _tell;
    private readonly Func<DateTime> _now;

    /// <summary>Null when there is no layer to draw on.</summary>
    private readonly Drawing? _drawing;

    private readonly object _gate = new();

    /// <summary>
    /// The newest HearAsync call, ended or not. Each call waits for the one before it, so that two
    /// commands never run side by side and their notes never mix.
    /// </summary>
    private Task _newest = Task.CompletedTask;

    /// <summary>Stops the newest command, running or still waiting for its turn. Null when there is none.</summary>
    private CancellationTokenSource? _stop;

    /// <summary>How many HearAsync calls have not ended yet.</summary>
    private int _hearing;

    // The calls of the brain's last turn and the answers they have so far. The brain waits for exactly
    // one answer to each call, so these stay until it has taken them.
    private IReadOnlyList<BrainCall> _calls = Array.Empty<BrainCall>();
    private List<CallAnswer> _answers = new();

    /// <summary>When the last command ended. Null before the first one.</summary>
    private DateTime? _ended;

    /// <summary>
    /// <paramref name="tell"/> gets the lines for the bar. The lines of a command come on the thread that
    /// called HearAsync, when that thread has a queue of its own like the thread of the bar.
    /// <paramref name="now"/> is the clock, so that tests can move time.
    /// </summary>
    public Assistant(IBrain brain, IOperator op, IVoice voice, IGuard guard, Options options,
                     Action<Note>? tell = null, Func<DateTime>? now = null, Func<string, string?>? openProgram = null,
                     Drawing? drawing = null)
    {
        _brain = brain ?? throw new ArgumentNullException(nameof(brain));
        _op = op ?? throw new ArgumentNullException(nameof(op));
        _voice = voice ?? throw new ArgumentNullException(nameof(voice));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _tell = tell;
        _openProgram = openProgram;
        _drawing = drawing;
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>True when the last answer was a question, so the next words are most likely its answer.</summary>
    public bool Asked { get => _asked; private set => _asked = value; }

    private volatile bool _asked;

    /// <summary>True from the start of a HearAsync call until it has told its idle note.</summary>
    public bool Busy => Volatile.Read(ref _hearing) > 0;

    /// <summary>
    /// Runs one command to its end: the brain has nothing more to do, or it was stopped.
    /// It never throws, and its last note is always the idle one, so the caller needs no net of its own.
    /// </summary>
    /// <param name="open">
    /// The words come from a microphone that is always on, so they may not be meant for VoiceDesk. The
    /// brain is told so, and when it finds they were not, nothing is said and nothing is shown.
    /// </param>
    public async Task HearAsync(string words, bool open = false)
    {
        words ??= "";
        Interlocked.Increment(ref _hearing);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource? mine = null;
        try
        {
            Tell(NoteKind.Heard, words);

            // Three kinds of words: the word stop, nothing at all, and a command. Only a command
            // gets a stop source of its own. It is never disposed: a late Stop may still reach for
            // it, and it holds nothing that must be freed.
            string plain = Plain(words);
            bool stopWord = StopWords.Contains(plain);
            if (!stopWord && plain.Length > 0) mine = new CancellationTokenSource();

            Task before;
            CancellationTokenSource? running;
            lock (_gate)
            {
                before = _newest;
                _newest = ended.Task;
                running = _stop;
                if (mine != null) _stop = mine;
            }

            try
            {
                // The word stop, or a new command while another one is under way: that one ends first.
                if (stopWord || (mine != null && running != null)) End(running);
            }
            finally
            {
                // Also when the stop itself failed. Without this wait the next call would run next to
                // the one that is still ending.
                await before;
            }

            if (mine != null) await CommandAsync(words, plain, open, mine.Token);
        }
        catch (Exception problem)
        {
            // The last net. The caller awaits this without a net of its own.
            Tell(NoteKind.Problem, problem.Message);
        }
        finally
        {
            lock (_gate)
            {
                if (mine != null && _stop == mine) _stop = null;
            }
            Interlocked.Decrement(ref _hearing);
            Tell(NoteKind.Idle, "");
            ended.SetResult();
        }
    }

    /// <summary>
    /// Ends the running command at once. May be called from any thread and at any time: with nothing
    /// running it still lets go of the keys and hushes the voice.
    /// </summary>
    public void Stop()
    {
        CancellationTokenSource? running;
        lock (_gate) running = _stop;
        End(running);
    }

    /// <summary>Stops this command, if there is one, and makes the hands and the voice quiet and the screen clean in any case.</summary>
    private void End(CancellationTokenSource? command)
    {
        // Each step is tried even when the one before it fails: a stop does all it can.
        // Also with nothing running: a key may still be held, and the last answer may still be spoken.
        try
        {
            command?.Cancel();
        }
        finally
        {
            try
            {
                _op.LetGo();
            }
            finally
            {
                try
                {
                    _voice.Hush();
                }
                finally
                {
                    _drawing?.Clear();
                }
            }
        }
    }

    /// <summary>
    /// The words as they are compared with the fixed commands: no spaces around them, no period or
    /// exclamation mark at the end, one space between words.
    /// </summary>
    private static string Plain(string words) =>
        string.Join(' ', words.Trim().TrimEnd('.', '!').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>One command with its ending: a stop is no error, and it leaves no call without an answer.</summary>
    private async Task CommandAsync(string words, string plain, bool open, CancellationToken stop)
    {
        try
        {
            // It may have been stopped while it waited for the command before it to end.
            stop.ThrowIfCancellationRequested();

            if (!Asked && _drawing is { Latest: true } && ClearWords.Contains(plain))
            {
                _drawing.Clear();
                // Shown and not spoken: the person sees it go.
                Tell(NoteKind.Said, "Cleared.");
            }
            else if (FreshWords.Contains(plain))
            {
                _drawing?.Finish();
                Forget();
                Answer("Fresh start.", stop);
            }
            // After a question the words are its answer: "copy" may be the choice between copy and move.
            else if (!Asked && Instant.Find(words) is { } quick && (quick.Harmless || !open))
            {
                _drawing?.Finish();
                await QuickAsync(quick, stop);
            }
            else if (!Asked && _openProgram != null && await Task.Run(() => _openProgram(words), stop) is { } program)
            {
                _drawing?.Finish();
                // Shown and not spoken: the window that opens says it all.
                Tell(NoteKind.Said, "Opening " + program + ".");
            }
            else
            {
                await WorkAsync(words, open, stop);
            }
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            // The person stopped it. What was thrown on the way out does not matter.
        }
        catch (Exception problem)
        {
            // A part of VoiceDesk itself broke. The brain still gets an answer to every open call.
            FailRest(OwnProblem);
            Tell(NoteKind.Problem, problem.Message);
            Say("Something went wrong. Try again.", stop);
        }

        if (stop.IsCancellationRequested)
        {
            FailRest(Texts.StoppedByPerson);

            // An action that was still running may have pressed something after Stop let go.
            _op.LetGo();
            Tell(NoteKind.Stopped, "Stopped.");
        }

        _drawing?.LeaveLater();
        _ended = _now();
    }

    /// <summary>Starts a fresh conversation. Answers that waited for the old one have nowhere to go.</summary>
    private void Forget()
    {
        _brain.Forget();
        _calls = Array.Empty<BrainCall>();
        _answers = new List<CallAnswer>();
    }

    /// <summary>
    /// Nothing that touches the PC runs before the screen was seen. Not even the Start menu: when it is
    /// open already, the same key closes it, and what follows is typed into the window in front.
    /// </summary>
    private static bool MayRunUnseen(IReadOnlyList<BrainCall> calls) => calls.All(call => call.Name is "screenshot" or "say" or "wait" or "clear");

    /// <summary>True when the brain found that the words were not meant for VoiceDesk.</summary>
    private static bool NotForMe(BrainTurn turn) =>
        !turn.Refused && turn.Calls.Count == 0 && turn.Text.Trim().TrimEnd('.').Equals(Texts.NotForMe, StringComparison.OrdinalIgnoreCase);

    /// <summary>When words last turned out to be for VoiceDesk.</summary>
    private DateTime? _forMe;

    private static readonly HashSet<string> YesWords = new(StringComparer.OrdinalIgnoreCase) { "yes", "confirm", "да", "подтвердите", "подтверди" };

    /// <summary>True for a question, and for "Say yes to go on", which has no question mark.</summary>
    private static bool AsksSomething(string text) =>
        text.Contains('?') || System.Text.RegularExpressions.Regex.Split(text, @"\P{L}+").Any(YesWords.Contains);

    /// <summary>
    /// A small command that needs no brain: done at once, with nothing spoken. The brain sees what
    /// it did on the picture of the next command.
    /// </summary>
    private async Task QuickAsync(Instant quick, CancellationToken stop)
    {
        ActionResult result = await Task.Run(() => _op.Do(quick.Action, quick.Input, stop), stop);
        if (result.Failed) Problem(result.Text, stop);
    }

    /// <summary>The rounds with the brain: send, carry out its calls, send the answers, until it has no more calls.</summary>
    private async Task WorkAsync(string words, bool open, CancellationToken stop)
    {
        bool asked = Asked;
        Asked = false;
        // In the middle of a conversation the words are most likely for VoiceDesk, so they get the picture at once.
        bool talking = open && _forMe is DateTime last && _now() - last <= TimeSpan.FromSeconds(_options.TalkingSeconds);
        bool seen = !open || (talking && _guard.PrivateWindow() == null);
        if (!open) _drawing?.Finish();
        // Checked before anything else, so that a command that may not look still counts as the end of the silence.
        if (_ended is DateTime ended && _now() - ended > TimeSpan.FromMinutes(_options.FreshAfterMinutes)) Forget();

        // Talk in the room must not make VoiceDesk look at the screen, so words of the open microphone go
        // out alone. The brain asks for a picture when the words were for it and it needs one.
        if (!open && _guard.PrivateWindow() is string word)
        {
            Problem($"I can't look at the screen while {word} is open. Close or minimize it and ask again.", stop);
            return;
        }

        // Looking blocks until the screen is calm, so it runs off the caller's thread.
        Picture? screen = !seen ? null : await Task.Run(() => _op.Look(stop), stop);
        var input = new BrainInput(_answers.ToArray(), !open ? words : (talking ? Texts.InConversation : Texts.OpenMicrophone) + words, screen);

        for (int round = 1; ; round++)
        {
            stop.ThrowIfCancellationRequested();
            BrainTurn turn;
            try
            {
                turn = await _brain.NextAsync(input, stop);
            }
            catch (Exception failure) when (!stop.IsCancellationRequested)
            {
                // The brain took nothing of the input, so its answers stay here for the next command.
                // A timeout of the network call lands here too: it is thrown like a stop, but nobody stopped.
                Tell(NoteKind.Problem, failure.Message);
                Say("Something went wrong with the brain. Try again.", stop);
                return;
            }

            // The brain took the answers. Its new calls are the open ones from here on, also when a
            // stop came in while it was thinking. A refused turn asks for nothing.
            _calls = turn.Refused ? Array.Empty<BrainCall>() : turn.Calls;
            _answers = new List<CallAnswer>(_calls.Count);
            stop.ThrowIfCancellationRequested();

            // Talk in the room must not wipe a drawing, so these words had to be understood first.
            if (open && round == 1 && !NotForMe(turn)) _drawing?.Finish();

            if (turn.Refused)
            {
                Problem("I can't help with that one.", stop);
                return;
            }

            if (_calls.Count == 0)
            {
                if (NotForMe(turn))
                {
                    // Talk in the room answers no question: it is still open.
                    Asked = asked;
                    Tell(NoteKind.Ignored, "");
                    return;
                }
                _forMe = _now();
                // It is done and to be seen on the screen. A report nobody asked for only gets in the way.
                if (turn.Text.Trim().TrimEnd('.') == Texts.Done)
                {
                    Tell(NoteKind.Ignored, "");
                    return;
                }
                Asked = AsksSomething(turn.Text);
                Answer(turn.Text, stop);
                return;
            }

            if (!string.IsNullOrWhiteSpace(turn.Text)) Tell(NoteKind.Doing, turn.Text);

            if (round >= _options.MostRounds)
            {
                // A task that goes on and on is the person's call, not the brain's.
                FailRest(ManySteps);
                Asked = true;
                Answer("This is taking many steps. Say go on if I should continue.", stop);
                return;
            }

            // Words of the open microphone came without the checks and the picture of a usual command.
            if (!seen && _guard.PrivateWindow() is string hidden)
            {
                FailRest(NoPicture);
                Problem($"I can't look at the screen while {hidden} is open. Close or minimize it and ask again.", stop);
                return;
            }

            _forMe = _now();
            bool tookOver = false;
            bool early = !seen && !MayRunUnseen(_calls);
            if (early) FailRest(Texts.LookFirst);
            else tookOver = await CarryOutAsync(stop);
            Picture? next = await LookAgainAsync(tookOver, early, stop);
            seen |= next != null || _answers.Exists(answer => answer.Picture != null);
            input = new BrainInput(_answers.ToArray(), null, next);
        }
    }

    /// <summary>
    /// Takes the picture that shows the brain what its actions did. It rides in the last computer answer
    /// when that one can carry it. Otherwise it is given back, to go next to the answers.
    /// Calls that came too <paramref name="early"/> are told that the picture is here, so it always comes.
    /// </summary>
    private async Task<Picture?> LookAgainAsync(bool tookOver, bool early, CancellationToken stop)
    {
        int last = _answers.FindLastIndex(answer => answer.OnComputer);
        if ((last < 0 && !early) || _guard.PrivateWindow() != null) return null;
        if (last < 0) return await Task.Run(() => _op.Look(stop), stop);

        // A picture the brain has just taken itself is still good when nothing happened after it.
        // After a take-over the person may have changed anything, so that picture is old.
        CallAnswer answer = _answers[last];
        if (answer.Picture != null && !_op.Changed && !tookOver) return null;

        Picture fresh = await Task.Run(() => _op.Look(stop), stop);
        if (answer.Failed || answer.Picture != null) return fresh;

        _answers[last] = answer with { Picture = fresh };
        return null;
    }

    /// <summary>
    /// Carries out the calls of the turn in order and gives each one its answer.
    /// True when the person took over on the way.
    /// </summary>
    private async Task<bool> CarryOutAsync(CancellationToken stop)
    {
        _guard.Arm();
        foreach (BrainCall call in _calls)
        {
            stop.ThrowIfCancellationRequested();

            // The person comes first: once they touch the mouse or keyboard, no action is started.
            if (call.OnComputer && _guard.PersonActive)
            {
                await GiveWayAsync(stop);
                return true;
            }

            CallAnswer answer = call.OnComputer ? await ActAsync(call, stop) : OwnTool(call, stop);
            _answers.Add(answer);

            // They may also have moved while the action ran.
            if (call.OnComputer && _guard.PersonActive)
            {
                await GiveWayAsync(stop);
                return true;
            }

            if (answer.Failed)
            {
                // The later calls were planned for a screen that is not there now.
                FailRest(Texts.Halted);
                return false;
            }
        }
        return false;
    }

    /// <summary>The person took over: drops the rest of the turn and waits until they are still.</summary>
    private async Task GiveWayAsync(CancellationToken stop)
    {
        FailRest(Texts.TookOver);
        _op.LetGo();
        Tell(NoteKind.Paused, "You took over. Waiting until you are still.");
        await _guard.WaitStillAsync(_options.QuietMs, stop);
    }

    private async Task<CallAnswer> ActAsync(BrainCall call, CancellationToken stop)
    {
        // A private window can open in the middle of a task, so these two are checked each time.
        if (call.Name is "screenshot" or "zoom" && _guard.PrivateWindow() != null) return Failed(call, NoPicture);

        // An action can take long (typing, waiting), so it runs off the caller's thread.
        ActionResult result = await Task.Run(() => _op.Do(call.Name, call.Input, stop), stop);
        return new CallAnswer(call.Id, true, result.Text, result.Picture, result.Failed);
    }

    /// <summary>The tools that are not part of the brain's ready-made computer set: say, draw and clear.</summary>
    private CallAnswer OwnTool(BrainCall call, CancellationToken stop) => call.Name switch
    {
        "say" => SayTool(call, stop),
        "draw" or "clear" => DrawTool(call, stop),
        _ => Failed(call, $"Unknown tool: {call.Name}"),
    };

    private CallAnswer DrawTool(BrainCall call, CancellationToken stop)
    {
        if (_drawing == null) return Failed(call, "VoiceDesk cannot draw on the screen now. Say in words where it is.");
        if (call.Name == "clear")
        {
            _drawing.Clear();
            return new CallAnswer(call.Id, false, "Cleared.", null, false);
        }

        return _drawing.Draw(call.Input, stop) is string wrong
            ? Failed(call, "Nothing was drawn. " + wrong)
            : new CallAnswer(call.Id, false, "Drawn.", null, false);
    }

    private CallAnswer SayTool(BrainCall call, CancellationToken stop)
    {
        string? text = call.Input.TryGetValue("text", out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(text)) return Failed(call, "The say tool needs a text.");

        Say(text, stop);
        Tell(NoteKind.Doing, text);
        return new CallAnswer(call.Id, false, "OK", null, false);
    }

    private static CallAnswer Failed(BrainCall call, string why) => new(call.Id, call.OnComputer, why, null, true);

    /// <summary>Answers every call that has no answer yet, so that the brain never waits for one.</summary>
    private void FailRest(string why)
    {
        for (int i = _answers.Count; i < _calls.Count; i++) _answers.Add(Failed(_calls[i], why));
    }

    /// <summary>Shows and speaks the answer to the person. An empty answer is not spoken.</summary>
    private void Answer(string text, CancellationToken stop)
    {
        Tell(NoteKind.Said, text);
        if (!string.IsNullOrWhiteSpace(text)) Say(text, stop);
    }

    /// <summary>Shows and speaks why nothing was done.</summary>
    private void Problem(string why, CancellationToken stop)
    {
        Tell(NoteKind.Problem, why);
        Say(why, stop);
    }

    /// <summary>Speaks, but never after a stop. A voice that fails is told on the bar and the work goes on.</summary>
    private void Say(string text, CancellationToken stop)
    {
        if (stop.IsCancellationRequested) return;
        try
        {
            _voice.Say(text);

            // A stop at this very moment hushed the voice before the sentence got there. Hush once more.
            if (stop.IsCancellationRequested) _voice.Hush();
        }
        catch (Exception problem)
        {
            Tell(NoteKind.Problem, problem.Message);
        }
    }

    /// <summary>Gives the bar a line. A bar that fails must not break a command or a stop.</summary>
    private void Tell(NoteKind kind, string text)
    {
        try
        {
            _tell?.Invoke(new Note(kind, text));
        }
        catch (Exception)
        {
            // There is nowhere left to show it.
        }
    }
}
