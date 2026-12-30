using System.Runtime.CompilerServices;
using NAudio;
using NAudio.Wave;

namespace VoiceDesk.Speech;

/// <summary>
/// Listens all the time while it is on and hands over each thing said as one piece of sound.
/// Nothing is stored: sound outside an utterance is thrown away at once. It is held while the Talk key records, and
/// while VoiceDesk itself speaks, or it would hear itself. Only when Windows takes the loudspeaker out of the sound
/// does it listen on then, and more strictly: a person who is clearly louder than the rest of the echo gets through.
/// </summary>
public sealed class LiveEar : IDisposable
{
    /// <summary>The room still rings a moment after a hold ends, so this much sound is thrown away.</summary>
    private const int RingSamples = Sound.Rate * 3 / 10;

    private const int EndWaitMs = 1000;

    private readonly Func<IWaveIn> _open;
    private readonly object _gate = new();
    private readonly SpeechCutter _cutter;
    private readonly EarlyHearing? _early;
    private readonly HashSet<string> _holds = new();
    private readonly OwnSound? _own;
    private readonly EchoGate _echo = new();
    // What the voice was saying, by the utterance that broke into it, and gone together with it.
    private readonly ConditionalWeakTable<float[], string> _spokenOver = new();
    private bool _speaking, _through;
    private string _said = "";
    private IWaveIn? _microphone;
    private int _skip;

    /// <summary>All three come on the microphone's own thread: do not block it.</summary>
    public event Action<bool>? Hearing;
    public event Action<float[]>? Utterance;
    public event Action<string>? Problem;

    /// <summary>
    /// Somebody talks over the voice, which should now be hushed. It comes on the microphone's own thread too, or on that
    /// of <see cref="Speaking"/> when the voice starts again in the middle of it. Only hush the voice: a <see cref="Forget"/>
    /// would drop what is being said.
    /// </summary>
    public event Action? Interrupted;

    /// <param name="early">Starts the text of an utterance before its end. Ask it for the text of each <see cref="Utterance"/>.</param>
    public LiveEar(EarlyHearing? early = null) : this(Recorder.OpenDefault, early) { }

    /// <summary>An ear that can be talked to while VoiceDesk speaks, on a PC where Windows takes the echo out.</summary>
    /// <param name="own">What the voice plays through. See <see cref="Speaking"/>.</param>
    /// <param name="told">Gets one line for the log at each start: what Windows does to the sound.</param>
    public LiveEar(EarlyHearing? early, OwnSound own, Action<string>? told = null)
        : this(() => new SpeechMicrophone(told), early, own) { }

    internal LiveEar(Func<IWaveIn> open, EarlyHearing? early = null, OwnSound? own = null)
    {
        _open = open;
        _early = early;
        _own = own;
        _cutter = new SpeechCutter { Paused = OnPause };
    }

    public bool On
    {
        get { lock (_gate) return _microphone != null; }
    }

    /// <summary>Opens the microphone. False, and a <see cref="Problem"/>, when it cannot be opened.</summary>
    public bool Start()
    {
        IWaveIn? microphone = null;
        try
        {
            lock (_gate)
            {
                if (_microphone != null) return true;
                _cutter.Reset();
                Shut();
                _skip = RingSamples;
                microphone = _open();
                microphone.WaveFormat = new WaveFormat(Sound.Rate, 16, 1);
                microphone.DataAvailable += OnSound;
                microphone.RecordingStopped += OnEnded;
                _microphone = microphone;
            }
            microphone.StartRecording();
            return true;
        }
        catch (Exception problem)
        {
            lock (_gate) _microphone = null;
            microphone?.Dispose();
            Problem?.Invoke("The microphone could not be opened: " + problem.Message);
            return false;
        }
    }

    public void Stop()
    {
        IWaveIn? microphone;
        bool was;
        lock (_gate)
        {
            microphone = _microphone;
            _microphone = null;
            was = _cutter.Speaking;
            _cutter.Reset();
            _early?.Drop();
        }
        Release(microphone);
        if (was) Hearing?.Invoke(false);
    }

    /// <summary>Holds the ear for a reason, or lifts that reason. It hears again when no reason is left.</summary>
    public void Hold(string why, bool on)
    {
        bool was;
        lock (_gate)
        {
            if (!(on ? _holds.Add(why) : _holds.Remove(why))) return;
            was = _cutter.Speaking;
            _cutter.Reset();
            Shut();
            _early?.Drop();
            _skip = RingSamples;
        }
        if (was) Hearing?.Invoke(false);
    }

    /// <summary>
    /// Tells that VoiceDesk begins or stops to speak. Without echo cancelling, or while the sound of the voice is not
    /// known, nothing is heard until it stops, as with <see cref="Hold"/>.
    /// </summary>
    public void Speaking(bool on)
    {
        bool was = false, through;
        lock (_gate)
        {
            if (_speaking == on) return;
            _speaking = on;
            // The voice was hushed because of this utterance, so it goes on, also when the voice has something new to say.
            through = _through;
            if (!through)
            {
                was = _cutter.Speaking;
                _cutter.Reset();
                _echo.Reset(midSentence: on && was);
                _early?.Drop();
                _skip = RingSamples;
            }
        }
        if (was) Hearing?.Invoke(false);
        if (on && through) Interrupted?.Invoke();
    }

    /// <summary>
    /// The same way to get the text of an utterance, but without what VoiceDesk said itself: when somebody seemed to
    /// talk over the voice and the text is mostly the words of the voice, there is no text.
    /// </summary>
    public Func<float[], CancellationToken, Task<Heard>> WithoutOwnWords(Func<float[], CancellationToken, Task<Heard>> hear) =>
        async (samples, stop) =>
        {
            Heard heard = await hear(samples, stop).ConfigureAwait(false);
            lock (_gate)
            {
                if (!_spokenOver.TryGetValue(samples, out string? said) || !OwnWords.Are(heard.Text ?? "", said)) return heard;
                _echo.WasEcho();
            }
            return heard with { Text = "" };
        };

    /// <summary>Drops what is being said right now: a stop must also end the sentence that is under way.</summary>
    public void Forget()
    {
        bool was;
        lock (_gate)
        {
            was = _cutter.Speaking;
            _cutter.Reset();
            Shut();
            _early?.Forget();
        }
        if (was) Hearing?.Invoke(false);
    }

    public void Dispose() => Stop();

    private void OnSound(object? sender, WaveInEventArgs sound)
    {
        var cuts = new List<(Cut What, float[] Said)>();
        bool interrupted = false;
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _microphone) || _holds.Count > 0) return;
            float[] samples = Sound.ToFloats(sound.BufferSpan);
            int skipped = Math.Min(_skip, samples.Length);
            _skip -= skipped;
            samples = samples[skipped..];
            if (_speaking && !_through)
            {
                if (OverTheVoice(samples) is not { } over) return;
                samples = over;
                _through = interrupted = true;
                _said = _own!.Words();
            }
            _cutter.Feed(samples, (what, said) =>
            {
                cuts.Add((what, said));
                if (what == Cut.Ended)
                {
                    _early?.End(said);
                    if (_said.Length > 0) _spokenOver.Add(said, _said);
                }
                else _early?.Drop();
                if (what != Cut.Started) _said = "";
            });
            // The utterance is over: from now on the voice has to be talked over again.
            if (_through && !_cutter.Speaking) Shut();
        }
        if (interrupted) Interrupted?.Invoke();
        foreach (var (what, said) in cuts)
        {
            Hearing?.Invoke(what == Cut.Started);
            if (what == Cut.Ended) Utterance?.Invoke(said);
        }
    }

    /// <summary>What the cutter gets while the voice speaks: nothing until a person is clearly louder, and nothing at all without echo cancelling.</summary>
    private float[]? OverTheVoice(float[] samples)
    {
        if (_microphone is IEchoCancelling { EchoCancelled: true } && _own?.Now() is { } own) return _echo.Feed(samples, own, _cutter.Room);
        _echo.Reset();
        return null;
    }

    /// <summary>Whoever got through the voice has to do it again.</summary>
    private void Shut()
    {
        _through = false;
        _said = "";
        _echo.Reset();
    }

    /// <summary>Called while the gate is held, so no stop, hold or Forget can come in between.</summary>
    private void OnPause(float[]? soFar)
    {
        if (soFar == null) _early?.Drop();
        else _early?.Begin(soFar);
    }

    /// <summary>The microphone ended by itself, for example because it was pulled out.</summary>
    private void OnEnded(object? sender, StoppedEventArgs e)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _microphone)) return;
            _microphone = null;
            _cutter.Reset();
            _early?.Drop();
        }
        Hearing?.Invoke(false);
        Problem?.Invoke("The microphone stopped" + (e.Exception == null ? "." : ": " + e.Exception.Message));
    }

    private void Release(IWaveIn? microphone)
    {
        if (microphone == null) return;
        microphone.DataAvailable -= OnSound;
        microphone.RecordingStopped -= OnEnded;
        // The microphone ends on its own thread. Closed before that, its thread would work on a device that is gone.
        using var ended = new ManualResetEventSlim();
        void Ended(object? sender, StoppedEventArgs e) => ended.Set();
        microphone.RecordingStopped += Ended;
        try
        {
            microphone.StopRecording();
            ended.Wait(EndWaitMs);
        }
        catch (MmException)
        {
            // Pulled out already.
        }
        microphone.RecordingStopped -= Ended;
        microphone.Dispose();
    }
}
