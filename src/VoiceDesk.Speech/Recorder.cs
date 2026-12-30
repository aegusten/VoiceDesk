using NAudio;
using NAudio.Wave;

namespace VoiceDesk.Speech;

/// <summary>The microphone is missing or could not be started. The message is plain enough to show to the person.</summary>
public sealed class MicrophoneException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Records from the default microphone while the Talk key is held, in the form the speech model takes:
/// 16 kHz, one channel, 16 bit. The microphone is only open between <see cref="Start"/> and <see cref="Stop"/>.
/// </summary>
public sealed class Recorder : IDisposable
{
    /// <summary>A recording is cut here. A command is a sentence or two, and a stuck key must not fill the memory.</summary>
    public const int MostSeconds = 60;

    private const int MostSamples = MostSeconds * Sound.Rate;

    /// <summary>Windows takes -1 as "the microphone picked in the sound settings".</summary>
    private const int DefaultDevice = -1;

    private readonly Func<int> _found;
    private readonly Func<IWaveIn> _open;

    // One lock keeps Start, Stop and Dispose apart. The other guards the samples, which arrive on the microphone's own thread.
    private readonly object _control = new();
    private readonly object _gate = new();
    private readonly List<float> _samples = new();
    private readonly ManualResetEventSlim _ended = new();
    private IWaveIn? _microphone;
    private bool _disposed;

    public Recorder() : this(() => WaveIn.DeviceCount, OpenDefault) { }

    /// <summary>Makes the object for the default microphone. The device itself is opened only when a recording starts.</summary>
    internal static IWaveIn OpenDefault() => new WaveIn { DeviceNumber = DefaultDevice };

    /// <summary>For tests: how many microphones there are, and how one is opened.</summary>
    internal Recorder(Func<int> found, Func<IWaveIn> open)
    {
        _found = found;
        _open = open;
    }

    /// <summary>How long <see cref="Stop"/> waits for the microphone to hand over its last buffer.</summary>
    internal int EndWaitMs { get; set; } = 1000;

    /// <summary>Begins to record. While a recording runs, a second call changes nothing.</summary>
    /// <exception cref="MicrophoneException">No microphone is there, or it could not be started.</exception>
    public void Start()
    {
        lock (_control)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_microphone != null) return;
            if (_found() == 0)
                throw new MicrophoneException("No microphone was found. Plug one in, or turn it on in the Windows sound settings.");

            IWaveIn? microphone = null;
            try
            {
                microphone = _open();
                microphone.WaveFormat = new WaveFormat(Sound.Rate, 16, 1);
                microphone.DataAvailable += OnSound;
                microphone.RecordingStopped += OnEnded;
                lock (_gate) _samples.Clear();
                _ended.Reset();
                microphone.StartRecording();
            }
            catch (MmException problem)
            {
                Release(microphone);
                throw new MicrophoneException(
                    $"The microphone could not be started ({problem.Result}). Check that no other program holds it and that Windows lets desktop apps use it.",
                    problem);
            }
            _microphone = microphone;
        }
    }

    /// <summary>Ends the recording and gives its samples as floats from -1 to 1. Empty when nothing was recording.</summary>
    public float[] Stop()
    {
        lock (_control)
        {
            IWaveIn? microphone = _microphone;
            _microphone = null;
            if (microphone == null) return [];

            try
            {
                microphone.StopRecording();
                // The microphone hands over its last buffer on its own thread and then says that it has ended.
                // Without this wait the end of the last word would be lost.
                _ended.Wait(EndWaitMs);
            }
            catch (MmException)
            {
                // A microphone that was pulled out still leaves what it heard so far.
            }
            Release(microphone);

            lock (_gate)
            {
                float[] samples = _samples.ToArray();
                _samples.Clear();
                return samples;
            }
        }
    }

    public void Dispose()
    {
        lock (_control)
        {
            if (_disposed) return;
            Stop();
            _disposed = true;
            _ended.Dispose();
        }
    }

    private void OnSound(object? sender, WaveInEventArgs sound)
    {
        lock (_gate)
        {
            int room = MostSamples - _samples.Count;
            if (room <= 0) return;
            float[] heard = Sound.ToFloats(sound.BufferSpan);
            _samples.AddRange(heard.AsSpan(0, Math.Min(room, heard.Length)));
        }
    }

    private void OnEnded(object? sender, StoppedEventArgs e) => _ended.Set();

    private void Release(IWaveIn? microphone)
    {
        if (microphone == null) return;
        microphone.DataAvailable -= OnSound;
        microphone.RecordingStopped -= OnEnded;
        microphone.Dispose();
    }
}
