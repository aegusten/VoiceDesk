using VoiceDesk.Core;

namespace VoiceDesk.Speech;

/// <summary>
/// Speaks with a speech engine that sounds like a person. What the engine cannot say goes to a second voice.
/// Safe to call from any thread. Nothing is started until <see cref="Warm"/> or the first text.
/// </summary>
/// <remarks>
/// Two threads work in a row: one makes the sentences, the other plays them, so the first sentence is heard while
/// the next is made. Sentences for the second voice stand in the same line, so the order is kept and the voices never
/// talk over each other. The engine, the player and the second voice are only called outside the lock.
/// </remarks>
public sealed class NaturalVoice : ISpeakingVoice, IDisposable
{
    /// <summary>
    /// How many sentences wait ready. Two, because a short one may be over before a long one behind it is made.
    /// Not more, because what is made ahead is thrown away at a hush.
    /// </summary>
    private const int Ahead = 2;

    /// <summary>Everything said between two hushes. A hush puts a new one in its place, and work of an old one is dropped.</summary>
    private sealed class Turn
    {
        // Not disposed: the player and the engine may still look at the token after the hush.
        public readonly CancellationTokenSource Stop = new();
        /// <summary>Texts not cut up yet and sentences not spoken yet.</summary>
        public int Open;
    }

    /// <summary>One piece in the line of the player. Without a clip it is for the second voice.</summary>
    private readonly record struct Piece(Turn Turn, string Text, Clip? Clip);

    private readonly Func<ISpeechEngine> _start;
    private readonly IPlayer _player;
    private readonly IVoice _fallback;
    private readonly ISpeakingVoice? _followed;
    private readonly RussianStress? _stress;

    private readonly object _gate = new();
    private readonly Queue<(Turn Turn, string Text)> _texts = new();
    private readonly Queue<Piece> _ready = new();
    private readonly HashSet<string> _told = new();
    private Turn _turn = new();
    private Thread? _maker;
    private Thread? _talker;
    private bool _playing;
    private bool _disposed;
    private volatile bool _speaking;

    /// <param name="start">Starts the engine. Called once, on a thread of this voice, at <see cref="Warm"/> or the first text.</param>
    /// <param name="fallback">
    /// Speaks what the engine cannot. It is not disposed here. <see cref="Speaking"/> follows it when it is a
    /// <see cref="WindowsVoice"/> or an <see cref="ISpeakingVoice"/>. Any other voice does not tell when it has ended.
    /// </param>
    /// <param name="stress">Words whose stress the engine is told. Left out, it finds every stress itself.</param>
    public NaturalVoice(Func<ISpeechEngine> start, IPlayer player, IVoice fallback, RussianStress? stress = null)
    {
        _start = start;
        _player = player;
        _fallback = fallback;
        _followed = fallback is WindowsVoice windows ? new FollowedWindowsVoice(windows) : fallback as ISpeakingVoice;
        _stress = stress;
        if (_followed != null) _followed.SpeakingChanged += OnFallbackChanged;
    }

    /// <summary>
    /// Raised on a thread of the pool when the engine, the player or the second voice fails, so the app can show why.
    /// Each of them is told once, however often it fails. What the Windows voice tells about itself does not come through here.
    /// </summary>
    public event Action<Exception>? Failed;

    /// <summary>
    /// Raised on a thread of the pool when it starts or stops being about to make sound. Read
    /// <see cref="Speaking"/> in the handler: two of these may arrive in either order.
    /// </summary>
    public event Action? SpeakingChanged;

    /// <summary>True from the moment a text is taken until the last one has been spoken or hushed, by either voice.</summary>
    public bool Speaking => _speaking;

    /// <summary>Gets the engine ready ahead of the first text, without waiting for it and without a sound.</summary>
    public void Warm()
    {
        lock (_gate)
            if (!_disposed) _maker ??= Begin(MakeAll, "VoiceDesk voice maker");
    }

    /// <summary>Speaks without waiting for the end. A new text waits for the one before it. Empty text does nothing.</summary>
    public void Say(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (_gate)
        {
            if (_disposed) return;
            _maker ??= Begin(MakeAll, "VoiceDesk voice maker");
            _talker ??= Begin(PlayAll, "VoiceDesk voice player");
            _turn.Open++;
            _texts.Enqueue((_turn, text));
            Changed();
        }
    }

    /// <summary>Stops talking at once and drops what was waiting.</summary>
    public void Hush()
    {
        Turn old;
        lock (_gate)
        {
            old = _turn;
            _turn = new Turn();
            _texts.Clear();
            _ready.Clear();
            Changed();
        }
        try
        {
            old.Stop.Cancel();
        }
        catch (AggregateException)
        {
            // An engine that trips over its own stop is still stopped.
        }
        HushFallback();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Hush();
        // The engine is let go by its own thread, because it must never be taken away in the middle of a sentence.
        _maker?.Join(2000);
        _talker?.Join(2000);
        if (_followed != null) _followed.SpeakingChanged -= OnFallbackChanged;
        lock (_gate) Changed();
    }

    private static Thread Begin(Action work, string name)
    {
        var thread = new Thread(() => work()) { IsBackground = true, Name = name };
        thread.Start();
        return thread;
    }

    // ---- Making ----

    /// <summary>The making thread: starts the engine, cuts the texts into sentences and makes them one at a time.</summary>
    private void MakeAll()
    {
        ISpeechEngine? engine = StartEngine();
        while (NextText() is var (turn, text))
        {
            if (engine == null) Line(new Piece(turn, text, null));
            else
                foreach (Sentence sentence in Sentences.Split(text))
                    if (!Line(new Piece(turn, sentence.Text, Make(engine, sentence, turn)))) break;
            Done(turn);
        }
        LetGo(engine);
    }

    /// <summary>The engine, ready to speak, or null when it cannot. Not tried again: a model that is missing now is missing later too.</summary>
    private ISpeechEngine? StartEngine()
    {
        ISpeechEngine? engine = null;
        try
        {
            engine = _start();
            engine.Warm();
            return engine;
        }
        catch (Exception problem)
        {
            Tell("engine", problem);
            LetGo(engine);
            return null;
        }
    }

    private void LetGo(ISpeechEngine? engine)
    {
        try
        {
            engine?.Dispose();
        }
        catch (Exception problem)
        {
            Tell("engine", problem);
        }
    }

    /// <summary>The next text, or null when the voice was let go.</summary>
    private (Turn Turn, string Text)? NextText()
    {
        lock (_gate)
        {
            while (!_disposed && _texts.Count == 0) Monitor.Wait(_gate);
            return _disposed ? null : _texts.Dequeue();
        }
    }

    /// <summary>The clip of a sentence, or null when the second voice has to say it.</summary>
    private Clip? Make(ISpeechEngine engine, Sentence sentence, Turn turn)
    {
        try
        {
            if (!engine.Speaks(sentence.Language)) return null;
            string text = SpokenForms.For(sentence.Text, sentence.Language);
            string words = text == sentence.Text ? text : sentence.Text + " " + text;
            if (sentence.Language == "ru" && _stress != null) text = _stress.Mark(text);
            Clip clip = engine.Make(text, sentence.Language, turn.Stop.Token);
            // The words stay out of the message, because it may end up in the log.
            if (clip.Samples.Length == 0 || clip.Rate <= 0) throw new InvalidOperationException("The voice made no sound for a sentence.");
            return clip with { Words = words };
        }
        catch (Exception problem)
        {
            if (IsNow(turn)) Tell("engine", problem);
            return null;
        }
    }

    /// <summary>Puts a piece into the line of the player and waits while that is full. False when it was hushed meanwhile.</summary>
    private bool Line(Piece piece)
    {
        lock (_gate)
        {
            while (piece.Turn == _turn && _ready.Count >= Ahead) Monitor.Wait(_gate);
            if (piece.Turn != _turn) return false;
            piece.Turn.Open++;
            _ready.Enqueue(piece);
            Changed();
            return true;
        }
    }

    // ---- Playing ----

    /// <summary>The playing thread: takes the pieces from the line and gives each to the player or to the second voice.</summary>
    private void PlayAll()
    {
        while (NextPiece() is { } piece)
        {
            if (piece.Clip is not { } clip || !Play(clip, piece.Turn)) HandOver(piece);
            lock (_gate) _playing = false;
            Done(piece.Turn);
        }
    }

    private Piece? NextPiece()
    {
        lock (_gate)
        {
            while (!_disposed && _ready.Count == 0) Monitor.Wait(_gate);
            if (_disposed) return null;
            _playing = true;
            Piece piece = _ready.Dequeue();
            Changed();
            return piece;
        }
    }

    /// <summary>False when the player could not play it.</summary>
    private bool Play(Clip clip, Turn turn)
    {
        lock (_gate)
        {
            // Woken by the news of the second voice. The limit is only a safety net.
            while (turn == _turn && _followed is { Speaking: true }) Monitor.Wait(_gate, 200);
            if (turn != _turn) return true;
        }
        try
        {
            _player.Play(clip, turn.Stop.Token);
            return true;
        }
        catch (Exception problem)
        {
            if (!IsNow(turn)) return true;
            Tell("player", problem);
            return false;
        }
    }

    private void HandOver(Piece piece)
    {
        if (!IsNow(piece.Turn)) return;
        try
        {
            _fallback.Say(piece.Text);
        }
        catch (Exception problem)
        {
            Tell("fallback", problem);
        }
        // The hush may have come just before the text got there. Later texts all pass this thread, so none of them is lost.
        if (!IsNow(piece.Turn)) HushFallback();
    }

    private void HushFallback()
    {
        try
        {
            _fallback.Hush();
        }
        catch (Exception problem)
        {
            Tell("fallback", problem);
        }
    }

    // ---- State ----

    private bool IsNow(Turn turn)
    {
        lock (_gate) return turn == _turn;
    }

    private void Done(Turn turn)
    {
        lock (_gate)
        {
            turn.Open--;
            Changed();
        }
    }

    private void OnFallbackChanged()
    {
        lock (_gate) Changed();
    }

    /// <summary>Wakes the threads and tells about <see cref="Speaking"/> when it is another than before. Called inside the lock.</summary>
    private void Changed()
    {
        Monitor.PulseAll(_gate);
        // After a hush the sound may go on for a moment, so what is playing counts even when its turn is over.
        bool now = _turn.Open > 0 || _playing || _followed is { Speaking: true };
        if (now == _speaking) return;
        _speaking = now;
        Task.Run(() => SpeakingChanged?.Invoke());
    }

    /// <summary>Tells the app about the first problem of a part, from another thread, so its code never runs inside our lock.</summary>
    private void Tell(string part, Exception problem)
    {
        lock (_gate)
            if (!_told.Add(part)) return;
        Task.Run(() => Failed?.Invoke(problem));
    }

    /// <summary>The Windows voice in the shape that tells when it speaks.</summary>
    private sealed class FollowedWindowsVoice(WindowsVoice voice) : ISpeakingVoice
    {
        public bool Speaking => voice.Speaking;

        public event Action? SpeakingChanged
        {
            add => voice.SpeakingChanged += value;
            remove => voice.SpeakingChanged -= value;
        }

        public void Say(string text) => voice.Say(text);
        public void Hush() => voice.Hush();
    }
}
