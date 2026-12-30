using System.Text.Json;
using System.Threading.Channels;
using VoiceDesk.Core;

namespace VoiceDesk.Claude;

/// <summary>
/// The brain that runs on Claude Code itself, signed in with the person's own plan. No key is used.
///
/// Claude Code drives its own loop: it asks the model, calls a tool, asks again. This class turns that
/// inside out so that it fits <see cref="IBrain"/>. The words go to one long-lived child. When the
/// child calls a tool of our own small server, that call is held open and given out as a turn.
/// The answers of the next input become the result of the held call, and the child goes on until it
/// calls again or ends its turn with the final words.
/// </summary>
public sealed class CodeBrain : IBrain, IAsyncDisposable
{
    /// <summary>Said in front of the first turn after the child ended on its own and took the conversation with it.</summary>
    public const string Lost = "The earlier conversation was lost.";

    /// <summary>Said after <see cref="Lost"/> when there are no words to go on with.</summary>
    public const string SayAgain = "Please say again what you want.";

    private const string EndedInTheMiddle = "Claude Code ended in the middle of the work. Say the command again.";

    private static readonly DeskResult Stopped = new(Texts.StoppedByPerson, []);
    private static readonly IReadOnlyDictionary<string, JsonElement> NoInput = new Dictionary<string, JsonElement>();
    private static readonly object EndMark = new();

    private readonly CodeOptions _options;
    private readonly ICodeHost _host;
    private readonly ICodeLauncher _launcher;
    private readonly DeskMcp _desk;
    private readonly TimeProvider _clock;

    /// <summary>One caller at a time talks to the child.</summary>
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>Guards which child is the current one.</summary>
    private readonly object _gate = new();

    private Session? _session;
    private volatile bool _serving;
    private bool _lost;
    private bool _disposed;
    private int _children;
    private int _calls;
    private int _requests;

    /// <summary>How long a new child may take to say who it is signed in as.</summary>
    internal TimeSpan ReadyWait { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How long a call waits for its own line in the stream, so that the words before it are not missed.</summary>
    internal TimeSpan CatchUpWait { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>How long the child may take to end its turn after an interrupt.</summary>
    internal TimeSpan StopWait { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The brain on the real Claude Code of this PC.</summary>
    public CodeBrain(CodeOptions options) : this(options, new CodeHost(), new CodeLauncher(), new DeskMcp())
    {
    }

    /// <summary>The brain owns the server from here on and ends it when it is disposed.</summary>
    public CodeBrain(CodeOptions options, ICodeHost host, ICodeLauncher launcher, DeskMcp desk, TimeProvider? clock = null)
    {
        _options = options;
        _host = host;
        _launcher = launcher;
        _desk = desk;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>One child with everything that belongs to its conversation.</summary>
    private sealed class Session(ICodeChild child, int number)
    {
        public ICodeChild Child { get; } = child;
        public int Number { get; } = number;
        public string HelloId { get; } = "hello_" + number;

        /// <summary>The lines of the child and its calls, in the order they came.</summary>
        public Channel<object> Inbox { get; } = Channel.CreateUnbounded<object>();

        /// <summary>What was read from the inbox ahead of its time.</summary>
        public Queue<object> Later { get; } = new();

        public TaskCompletionSource<CodeAccount?> Hello { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public HashSet<string> SeenToolUses { get; } = new();

        /// <summary>The cost of each message of the model since the last turn was given out.</summary>
        public Dictionary<string, BrainUse> Messages { get; } = new();

        /// <summary>The cost given out since the words were written.</summary>
        public BrainUse Given = BrainUse.None;

        /// <summary>The call whose actions are being carried out right now.</summary>
        public Held? Open;

        /// <summary>Words were written and the end of that turn has not come.</summary>
        public bool TurnOpen;

        /// <summary>It took words at least once, so there is a conversation to lose.</summary>
        public bool Spoke;

        /// <summary>Its output ended.</summary>
        public volatile bool Ended;

        /// <summary>We ended it. Guarded by <see cref="Gate"/>, like <see cref="Waiting"/>.</summary>
        public volatile bool Closed;

        public object Gate { get; } = new();

        /// <summary>The calls nobody has answered yet.</summary>
        public List<Held> Waiting { get; } = new();
    }

    /// <summary>One call of the child that is held open.</summary>
    private sealed class Held(string id, DeskCall call)
    {
        public string Id { get; } = id;
        public DeskCall Call { get; } = call;
        public TaskCompletionSource<DeskResult> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>It was answered or given up. Answers that come for it now have nowhere to go.</summary>
        public volatile bool Off;
    }

    /// <summary>Starts the child ahead of the first words, so that they need not wait for it. Never throws.</summary>
    public async Task WarmAsync()
    {
        try
        {
            await _one.WaitAsync();
            try
            {
                await ServeAsync(default);
                lock (_gate)
                {
                    if (_disposed || (_session != null && !Gone(_session))) return;
                    if (_session != null) Close(_session);
                    _session = StartChild();
                }
            }
            finally
            {
                _one.Release();
            }
        }
        catch (Exception)
        {
            // The first words will say what is wrong.
        }
    }

    public async Task<BrainTurn> NextAsync(BrainInput input, CancellationToken stop)
    {
        long started = _clock.GetTimestamp();
        await _one.WaitAsync(stop);
        try
        {
            Session session = await SessionAsync(stop);

            Held? open = session.Open;

            if (input.Words is string words)
            {
                string before = "";
                if (session.TurnOpen)
                {
                    // The task before these words never came to its end: it was stopped while its
                    // actions ran, or it took too many steps. It is ended first, so that its end is
                    // not taken for the answer to the new words.
                    if (open != null) before = CutShort(open, input.Answers);
                    await EndTurnAsync(session);
                    if (Gone(session))
                    {
                        // It would not end its turn and had to go. A new child knows nothing of those actions.
                        session = await SessionAsync(stop);
                        before = "";
                    }
                }

                session.Open = null;
                Write(session, CodeStream.Words(before + words, input.Screen));
                session.TurnOpen = true;
                session.Spoke = true;
                session.Given = BrainUse.None;
                session.Messages.Clear();
            }
            else if (open != null)
            {
                session.Open = null;
                Release(session, open, Pack(open, input.Answers, input.Screen));
            }
            else
            {
                // Answers for calls that are not open any more are passed over quietly.
                session.Open = null;
                if (!session.TurnOpen) return TakeLoss(new BrainTurn("", [], false, BrainUse.None), SayAgain);
            }

            return TakeLoss(await WaitAsync(session, started, stop), "");
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Ends the child and has a new one ready for the next words. Never throws.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _lost = false;
            Session? old = _session;
            _session = null;
            if (old != null) Close(old);
            if (!_serving) return;
            try
            {
                _session = StartChild();
            }
            catch (Exception)
            {
                // The next words will say what is wrong.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Session? old;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            old = _session;
            _session = null;
        }

        if (old != null) Close(old);
        await _desk.DisposeAsync();
    }

    /// <summary>The current child, started when there is none, and checked: it must be signed in on the plan.</summary>
    private async Task<Session> SessionAsync(CancellationToken stop)
    {
        Session? session;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            session = _session;
            if (session != null && Gone(session))
            {
                // It ended on its own, and what it knew went with it.
                if (!session.Closed && session.Spoke) _lost = true;
                Close(session);
                _session = session = null;
            }
        }

        if (session == null)
        {
            await ServeAsync(stop);
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                session = _session ??= StartChild();
            }
        }

        CodeAccount? account;
        try
        {
            account = await session.Hello.Task.WaitAsync(ReadyWait, _clock, stop);
        }
        catch (TimeoutException)
        {
            End(session, lost: false);
            throw new CodeProblem("Claude Code did not get ready in time. Try again.");
        }

        if (account == null)
        {
            End(session, lost: false);
            throw new CodeProblem("Claude Code ended as soon as it was started. Try again.");
        }

        switch (account.SignIn)
        {
            case CodeSignIn.Plan:
                return session;

            case CodeSignIn.Key:
                End(session, lost: false);
                throw new CodeProblem(KeyInUse(account.ApiKeySource));

            default:
                // Ended, so that the next start sees the sign-in the person is about to do.
                End(session, lost: false);
                throw new CodeProblem(NotSignedIn());
        }
    }

    /// <summary>
    /// True when the child cannot be used any more. The child itself is asked too: the reader may not
    /// have seen the end of its output yet.
    /// </summary>
    private static bool Gone(Session session) => session.Ended || session.Closed || session.Child.HasEnded;

    private async Task ServeAsync(CancellationToken stop)
    {
        if (_serving) return;
        _desk.OnCall = OnCallAsync;
        await _desk.StartAsync(stop);
        _serving = true;
    }

    /// <summary>Starts a child with a token of its own and asks it who it is signed in as. Called under the gate.</summary>
    private Session StartChild()
    {
        string token = _desk.NewToken();
        CodePlan plan = CodeStart.Prepare(_host, _options, _desk.Url, token);

        ICodeChild child;
        try
        {
            child = _launcher.Start(plan);
        }
        catch (Exception problem) when (problem is not CodeProblem)
        {
            throw new CodeProblem($"Claude Code could not be started: {problem.Message}");
        }

        var session = new Session(child, ++_children);
        try
        {
            child.Write(CodeStream.Hello(session.HelloId));
        }
        catch (Exception)
        {
            // It has ended already. The reader below sees that and says so.
        }

        _ = Task.Run(() => PumpAsync(session));
        return session;
    }

    /// <summary>Reads the child until it ends and passes on what matters.</summary>
    private static async Task PumpAsync(Session session)
    {
        try
        {
            while (await session.Child.ReadAsync(CancellationToken.None) is string line)
            {
                switch (CodeStream.Read(line))
                {
                    case CodeLine.Other:
                        break;
                    case CodeLine.Answer answer:
                        // The answer to an interrupt needs nobody: the end of the turn comes right after it.
                        if (answer.RequestId == session.HelloId)
                            session.Hello.TrySetResult(answer.Ok ? answer.Account ?? new CodeAccount("", "", "") : null);
                        break;
                    case CodeLine read:
                        session.Inbox.Writer.TryWrite(read);
                        break;
                }
            }
        }
        catch (Exception)
        {
            // A broken pipe is an end like any other.
        }

        session.Ended = true;
        session.Hello.TrySetResult(null);
        session.Inbox.Writer.TryWrite(EndMark);
    }

    /// <summary>The child calls a tool. The call waits here until the brain's caller has the answers.</summary>
    private Task<DeskResult> OnCallAsync(DeskCall call, CancellationToken off)
    {
        Session? session;
        lock (_gate) session = _session;
        if (session == null) return Task.FromResult(Stopped);

        var held = new Held($"{session.Number}.{Interlocked.Increment(ref _calls)}", call);
        lock (session.Gate)
        {
            if (session.Closed) return Task.FromResult(Stopped);
            session.Waiting.Add(held);
        }

        // The child gave the call up: nobody reads the answer any more.
        off.Register(() => Release(session, held, Stopped));
        session.Inbox.Writer.TryWrite(held);
        return held.Answer.Task;
    }

    /// <summary>Waits for what the child does next: a call, the end of its turn, or its own end.</summary>
    private async Task<BrainTurn> WaitAsync(Session session, long started, CancellationToken stop)
    {
        var text = new List<string>();
        while (true)
        {
            object next;
            if (session.Later.Count > 0)
            {
                next = session.Later.Dequeue();
            }
            else
            {
                try
                {
                    next = await session.Inbox.Reader.ReadAsync(stop);
                }
                catch (OperationCanceledException)
                {
                    await EndTurnAsync(session);
                    throw;
                }
            }

            switch (next)
            {
                case CodeLine.Init init when init.ApiKeySource != "none":
                    End(session, lost: true);
                    throw new CodeProblem(KeyInUse(init.ApiKeySource));

                case CodeLine.Init init when !init.Tools.Contains("mcp__desk__act"):
                    // The child holds the first words until our server is connected. When that fails
                    // it goes on without the tools, and the model could only talk.
                    End(session, lost: true);
                    throw new CodeProblem("Claude Code did not get the mouse and keyboard of VoiceDesk: it could not reach VoiceDesk's own local server. Try again.");

                case CodeLine.Assistant said:
                    Take(session, said, text);
                    break;

                case Held { Off: false } held:
                    await CatchUpAsync(session, held, text);
                    session.Open = held;
                    return new BrainTurn(string.Join(" ", text), Calls(held), false, TakeUse(session, started));

                case CodeLine.Result result:
                    session.TurnOpen = false;
                    string final = result.Text.Length > 0 ? result.Text : string.Join(" ", text);

                    // A refusal is read from the stop reason, before anything else: it may be marked as
                    // an error too. That shape was not seen from the real child yet.
                    if (result.StopReason == "refusal") return new BrainTurn(final, [], true, TakeRest(session, result.Use, started));

                    if (result.ApiError == "no_credential")
                    {
                        End(session, lost: false);
                        throw new CodeProblem(NotSignedIn());
                    }

                    if (result.IsError)
                        throw new CodeProblem($"The brain could not answer: {(result.Text.Length > 0 ? result.Text : result.Subtype)}");

                    return new BrainTurn(final, [], false, TakeRest(session, result.Use, started));

                default:
                    if (ReferenceEquals(next, EndMark)) throw new CodeProblem(EndedInTheMiddle);
                    break;
            }
        }
    }

    /// <summary>
    /// The call and the stream are two channels, and the call can win the race. This waits a moment for
    /// the call's own line, so that the words the model wrote before it are part of its turn.
    /// </summary>
    private async Task CatchUpAsync(Session session, Held held, List<string> text)
    {
        if (held.Call.ToolUseId is not string id || session.SeenToolUses.Contains(id)) return;

        using var wait = new CancellationTokenSource(CatchUpWait, _clock);
        try
        {
            while (!session.SeenToolUses.Contains(id))
            {
                object next = await session.Inbox.Reader.ReadAsync(wait.Token);
                if (next is CodeLine.Assistant said) Take(session, said, text);
                else session.Later.Enqueue(next);
            }
        }
        catch (OperationCanceledException)
        {
            // Its line never came. The call counts all the same.
        }
    }

    private static void Take(Session session, CodeLine.Assistant said, List<string> text)
    {
        if (said.MessageId.Length > 0) session.Messages[said.MessageId] = said.Use;
        if (said.Text.Length > 0) text.Add(said.Text);
        foreach (string id in said.ToolUses) session.SeenToolUses.Add(id);
    }

    /// <summary>
    /// Ends the running turn: interrupts the child, lets every held call go with the stop text and reads
    /// on until the child has ended the turn. The child stays and keeps the conversation. One that does
    /// not end its turn in time is ended itself, because nobody knows what it is doing.
    /// </summary>
    private async Task EndTurnAsync(Session session)
    {
        session.Open = null;
        if (!session.TurnOpen || session.Closed || session.Ended)
        {
            ReleaseAll(session);
            return;
        }

        try
        {
            session.Child.Write(CodeStream.Interrupt($"stop_{Interlocked.Increment(ref _requests)}"));
        }
        catch (Exception)
        {
            // It has ended. The reader says so below.
        }

        ReleaseAll(session);

        using var wait = new CancellationTokenSource(StopWait, _clock);
        try
        {
            while (true)
            {
                object next = session.Later.Count > 0 ? session.Later.Dequeue() : await session.Inbox.Reader.ReadAsync(wait.Token);
                switch (next)
                {
                    case Held late:
                        Release(session, late, Stopped);
                        break;
                    case CodeLine.Init init when init.ApiKeySource != "none":
                        End(session, lost: true);
                        return;
                    case CodeLine.Result:
                        session.TurnOpen = false;
                        return;
                    default:
                        if (ReferenceEquals(next, EndMark)) return;
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            End(session, lost: true);
        }
    }

    private void Write(Session session, string line)
    {
        try
        {
            session.Child.Write(line);
        }
        catch (Exception)
        {
            throw new CodeProblem(EndedInTheMiddle);
        }
    }

    private static void Release(Session session, Held held, DeskResult result)
    {
        held.Off = true;
        held.Answer.TrySetResult(result);
        lock (session.Gate) session.Waiting.Remove(held);
    }

    private static void ReleaseAll(Session session)
    {
        Held[] waiting;
        lock (session.Gate) waiting = session.Waiting.ToArray();
        foreach (Held held in waiting) Release(session, held, Stopped);
    }

    /// <summary>Ends a child for good and lets go of every call it still waits for.</summary>
    private static void Close(Session session)
    {
        lock (session.Gate) session.Closed = true;
        ReleaseAll(session);
        try
        {
            session.Child.Kill();
        }
        catch (Exception)
        {
            // It was gone already.
        }
    }

    /// <summary>Ends a child that cannot be used, so that the next words start a new one.</summary>
    private void End(Session session, bool lost)
    {
        Close(session);
        lock (_gate)
        {
            if (_session == session) _session = null;
            if (lost && session.Spoke) _lost = true;
        }
    }

    /// <summary>Says once, in front of the turn, that the conversation before it is gone.</summary>
    private BrainTurn TakeLoss(BrainTurn turn, string whenEmpty)
    {
        lock (_gate)
        {
            if (!_lost) return turn;
            _lost = false;
        }

        string rest = turn.Text.Length > 0 ? turn.Text : whenEmpty;
        return turn with { Text = rest.Length > 0 ? $"{Lost} {rest}" : Lost };
    }

    private BrainUse TakeUse(Session session, long started)
    {
        BrainUse sum = BrainUse.None;
        foreach (BrainUse use in session.Messages.Values)
            sum = new BrainUse(sum.TokensIn + use.TokensIn, sum.TokensOut + use.TokensOut, sum.CacheRead + use.CacheRead, sum.CacheWrite + use.CacheWrite, 0);
        session.Messages.Clear();
        BrainUse given = session.Given;
        session.Given = new BrainUse(given.TokensIn + sum.TokensIn, given.TokensOut + sum.TokensOut, given.CacheRead + sum.CacheRead, given.CacheWrite + sum.CacheWrite, 0);
        return sum with { Seconds = _clock.GetElapsedTime(started).TotalSeconds };
    }

    /// <summary>The whole cost of the turn as the child counted it, less what earlier turns gave out already.</summary>
    private BrainUse TakeRest(Session session, BrainUse whole, long started)
    {
        BrainUse given = session.Given;
        session.Given = BrainUse.None;
        session.Messages.Clear();
        return new BrainUse(
            Math.Max(0, whole.TokensIn - given.TokensIn),
            Math.Max(0, whole.TokensOut - given.TokensOut),
            Math.Max(0, whole.CacheRead - given.CacheRead),
            Math.Max(0, whole.CacheWrite - given.CacheWrite),
            _clock.GetElapsedTime(started).TotalSeconds);
    }

    private static IReadOnlyList<BrainCall> Calls(Held held)
    {
        if (held.Call.Tool == "look") return [new BrainCall($"{held.Id}:0", "screenshot", true, NoInput)];
        bool onComputer = held.Call.Tool == "act";
        return held.Call.Actions.Select((action, at) => new BrainCall($"{held.Id}:{at}", action.Name, onComputer, action.Input)).ToArray();
    }

    /// <summary>
    /// The result of a held call: one line per action of a group or the words of the one answer, then the pictures. Each picture an action gave
    /// comes first, the picture of the screen as it is now comes last.
    ///
    /// On the size of a picture, as seen with Claude Code 2.1.358: pictures of 246 to 249 KB reached
    /// the model byte for byte. Pictures of 650 to 790 KB were packed again by Claude Code itself, to
    /// 476 to 507 KB at the same 1920 x 1080, and clicks stayed exact. So its limit sits somewhere
    /// between 249 KB and 650 KB, and up to about 240,000 bytes a picture is known to pass unchanged.
    /// Nothing is done about a larger one here: the size of a picture is settled where it is taken.
    /// </summary>
    private static DeskResult Pack(Held open, IReadOnlyList<CallAnswer> answers, Picture? screen)
    {
        bool look = open.Call.Tool == "look";
        bool act = open.Call.Tool == "act";
        int count = look ? 1 : open.Call.Actions.Count;
        var mine = new CallAnswer?[count];
        for (int at = 0; at < count; at++) mine[at] = answers.FirstOrDefault(answer => answer.Id == $"{open.Id}:{at}");
        bool several = mine.Count(answer => answer?.Picture != null) + (screen != null ? 1 : 0) > 1;

        var lines = new List<string>();
        var pictures = new List<Picture>();
        for (int at = 0; at < count; at++)
        {
            CallAnswer? answer = mine[at];
            string said = answer == null ? "No answer."
                : look ? (answer.Failed ? answer.Text : "The screen now.")
                : !act ? answer.Text
                : Said(answer);
            if (answer?.Picture is Picture picture)
            {
                pictures.Add(picture);
                if (several) said += $" (picture {pictures.Count})";
            }

            lines.Add(!act ? said : $"{at + 1}. {open.Call.Actions[at].Name}: {said}");
        }

        if (screen != null)
        {
            pictures.Add(screen);
            if (several) lines.Add($"Picture {pictures.Count}: the screen now.");
        }

        return new DeskResult(string.Join("\n", lines), pictures);
    }

    private static string Said(CallAnswer answer)
    {
        string text = answer.Text.Length > 0 ? answer.Text : "OK";
        bool saysItself = text.StartsWith("Not executed", StringComparison.Ordinal) || text.StartsWith("May not have been executed", StringComparison.Ordinal);
        return answer.Failed && !saysItself ? "Failed: " + text : text;
    }

    /// <summary>What became of a group that never got its answers, as a note in front of the new words.</summary>
    private static string CutShort(Held open, IReadOnlyList<CallAnswer> answers)
    {
        if (!answers.Any(answer => answer.Id.StartsWith(open.Id + ":", StringComparison.Ordinal))) return "";
        return $"(Your last group of actions was cut short. It ended like this:\n{Pack(open, answers, null).Text})\n\n";
    }

    private string NotSignedIn() =>
        $"VoiceDesk is not signed in to Claude yet. Run this once in PowerShell, sign in, then ask again: {CodeStart.SignInCommand(CodeStart.Profile(_host))}";

    private static string KeyInUse(string source) =>
        $"Claude Code would bill a key instead of the plan ({(source.Length > 0 ? $"it names {source}" : "it does not say how it pays")}). VoiceDesk never works on a key, so the child was ended.";
}
