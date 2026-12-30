using NAudio.Wave;

namespace VoiceDesk.Speech;

/// <summary>Something Windows does to the sound of a stream before it hands it over, and whether it does it now.</summary>
public sealed record AudioEffect(Guid Id, bool On)
{
    // The numbers are those of ksmedia.h, AUDIO_EFFECT_TYPE_*.
    public static readonly Guid EchoCancelling = new("6f64adbe-8211-11e2-8c70-2c27d7f001fa");
    public static readonly Guid NoiseSuppression = new("6f64adbf-8211-11e2-8c70-2c27d7f001fa");
    public static readonly Guid GainControl = new("6f64adc0-8211-11e2-8c70-2c27d7f001fa");
    public static readonly Guid Beamforming = new("6f64adc1-8211-11e2-8c70-2c27d7f001fa");
    public static readonly Guid DeepNoiseSuppression = new("6f64add0-8211-11e2-8c70-2c27d7f001fa");

    public override string ToString() => Name + (On ? " on" : " off");

    private string Name =>
        Id == EchoCancelling ? "echo cancelling"
        : Id == NoiseSuppression ? "noise suppression"
        : Id == DeepNoiseSuppression ? "deep noise suppression"
        : Id == GainControl ? "gain control"
        : Id == Beamforming ? "beamforming"
        : Id.ToString();
}

/// <summary>An open stream of a microphone. It is opened, used and let go on one thread.</summary>
internal interface ICaptureStream : IDisposable
{
    /// <summary>Set whenever there is new sound.</summary>
    WaitHandle Ready { get; }

    /// <summary>What Windows does to this stream, or null when it does not tell.</summary>
    IReadOnlyList<AudioEffect>? Effects();

    void Start();

    /// <summary>The next packet, or null when there is none for now.</summary>
    byte[]? Read();
}

/// <summary>A microphone that knows whether the sound of the loudspeaker is taken out of what it hears.</summary>
internal interface IEchoCancelling
{
    bool EchoCancelled { get; }
}

/// <summary>
/// The default microphone, opened as a stream for speech: only then does Windows take the sound of the loudspeaker out
/// of it, on a PC that can. When that stream cannot be opened, the microphone is opened the plain way.
/// All events come on the microphone's own thread.
/// </summary>
public sealed class SpeechMicrophone : IWaveIn, IEchoCancelling
{
    /// <summary>One recording. Its thread looks only at this, so one that was given up cannot disturb a later one.</summary>
    private sealed class Run
    {
        // Not disposed: the thread may still look at it after the microphone was let go.
        public readonly ManualResetEvent Stop = new(false);
        public readonly TaskCompletionSource Opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Thread? Thread;
        public volatile IReadOnlyList<AudioEffect>? Effects;
    }

    private readonly Func<WaveFormat, ICaptureStream> _open;
    private readonly Func<IWaveIn> _plain;
    private readonly Action<string>? _told;
    private Run? _run;
    private IWaveIn? _old;

    /// <param name="told">Gets one line for the log at each start: what Windows does to the sound, or why the plain way is used.</param>
    public SpeechMicrophone(Action<string>? told = null)
        : this(format => new WasapiSpeechStream(format), Recorder.OpenDefault, told) { }

    /// <summary>For tests: how the stream and the plain microphone are opened.</summary>
    internal SpeechMicrophone(Func<WaveFormat, ICaptureStream> open, Func<IWaveIn> plain, Action<string>? told = null) =>
        (_open, _plain, _told) = (open, plain, told);

    public WaveFormat WaveFormat { get; set; } = new(Sound.Rate, 16, 1);

    public event EventHandler<WaveInEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    /// <summary>What Windows says it does to the sound right now. Null when it does not tell.</summary>
    public IReadOnlyList<AudioEffect>? Effects => _run?.Effects;

    /// <summary>True only while Windows says that echo cancelling is on for this stream. That it is said does not prove that it works.</summary>
    public bool EchoCancelled => Effects?.Any(effect => effect.Id == AudioEffect.EchoCancelling && effect.On) == true;

    /// <summary>Why the plain way is used. Null when the stream for speech is.</summary>
    public string? FellBack { get; private set; }

    internal int OpenWaitMs { get; set; } = 3000;

    /// <summary>An open microphone always gives sound, if only silence. After this long without any it is taken for dead.</summary>
    internal int SilentMs { get; set; } = 5000;

    /// <summary>After how many packets Windows is asked again what it does. A packet has 10 ms.</summary>
    internal int EffectsEvery { get; set; } = 100;

    public void StartRecording()
    {
        if (_run != null || _old != null) throw new InvalidOperationException("The microphone is already open.");
        FellBack = null;
        var run = new Run();
        run.Thread = new Thread(() => Record(run)) { IsBackground = true, Name = "VoiceDesk microphone" };
        run.Thread.Start();
        try
        {
            if (!run.Opened.Task.Wait(OpenWaitMs) && !Late(run)) throw new TimeoutException("Windows did not open it in time.");
        }
        catch (Exception problem)
        {
            FellBack = ((problem as AggregateException)?.InnerException ?? problem).Message;
            _told?.Invoke("The microphone is open without echo cancelling, because the stream for speech could not be opened: " + FellBack);
            StartPlain();
            return;
        }
        _run = run;
        _told?.Invoke("The microphone is open for speech. Windows says: " + (run.Effects switch
        {
            null => "nothing about what it does to the sound.",
            { Count: 0 } => "it does nothing to the sound.",
            var effects => string.Join(", ", effects) + ".",
        }));
    }

    /// <summary>Gives a slow opening up. True when it got ready in that very moment, so it is used after all.</summary>
    private static bool Late(Run run)
    {
        run.Stop.Set();
        if (run.Opened.TrySetCanceled()) return false;
        run.Opened.Task.GetAwaiter().GetResult();
        run.Stop.Reset();
        return true;
    }

    private void StartPlain()
    {
        IWaveIn old = _plain();
        try
        {
            old.WaveFormat = WaveFormat;
            old.DataAvailable += (_, sound) => DataAvailable?.Invoke(this, sound);
            old.RecordingStopped += (_, end) => RecordingStopped?.Invoke(this, end);
            old.StartRecording();
        }
        catch
        {
            old.Dispose();
            throw;
        }
        _old = old;
    }

    public void StopRecording()
    {
        _run?.Stop.Set();
        _old?.StopRecording();
    }

    public void Dispose()
    {
        if (_run is { } run)
        {
            run.Stop.Set();
            if (run.Thread != Thread.CurrentThread) run.Thread!.Join(1000);
            _run = null;
        }
        _old?.Dispose();
        _old = null;
    }

    private void Record(Run run)
    {
        Exception? failure = null;
        try
        {
            using ICaptureStream stream = _open(WaveFormat);
            // Given up already: starting it now would only light the microphone sign of Windows.
            if (run.Stop.WaitOne(0)) return;
            stream.Start();
            run.Effects = Ask(stream);
            if (!run.Opened.TrySetResult()) return;
            Listen(run, stream);
        }
        catch (Exception problem)
        {
            if (run.Opened.TrySetException(problem)) return;
            failure = problem;
        }
        finally
        {
            run.Effects = null;
        }
        if (run.Opened.Task.IsCompletedSuccessfully) RecordingStopped?.Invoke(this, new StoppedEventArgs(failure));
    }

    private void Listen(Run run, ICaptureStream stream)
    {
        WaitHandle[] either = [run.Stop, stream.Ready];
        int packets = 0;
        while (true)
        {
            int woken = WaitHandle.WaitAny(either, SilentMs);
            if (woken == 0) return;
            if (woken == WaitHandle.WaitTimeout) throw new TimeoutException("It gives no sound any more.");
            while (stream.Read() is { } sound)
            {
                DataAvailable?.Invoke(this, new WaveInEventArgs(sound, sound.Length));
                if (++packets % EffectsEvery == 0) run.Effects = Ask(stream);
            }
        }
    }

    private static IReadOnlyList<AudioEffect>? Ask(ICaptureStream stream)
    {
        try
        {
            return stream.Effects();
        }
        catch (Exception)
        {
            // Not told is not confirmed. The sound is still good.
            return null;
        }
    }
}
