using System.Buffers.Binary;
using NAudio.Wave;

namespace VoiceDesk.Speech;

/// <summary>
/// Plays clips on the default loudspeaker of Windows. It is opened for each clip and let go after it,
/// so a loudspeaker that was changed in the sound settings is used from the next sentence on.
/// </summary>
public sealed class Loudspeaker : IPlayer
{
    /// <summary>Windows takes -1 as "the loudspeaker picked in the sound settings".</summary>
    private const int DefaultDevice = -1;

    private readonly Func<IWavePlayer> _open;

    public Loudspeaker() : this(() => new WaveOut { DeviceNumber = DefaultDevice }) { }

    /// <summary>For tests: how the loudspeaker is opened.</summary>
    internal Loudspeaker(Func<IWavePlayer> open) => _open = open;

    /// <summary>How much longer than the clip itself to wait for the news that it has ended.</summary>
    internal int LateMs { get; set; } = 3000;

    /// <summary>Plays a clip and comes back when it has ended or was stopped.</summary>
    /// <exception cref="TimeoutException">The loudspeaker never said that the clip has ended.</exception>
    public void Play(Clip clip, CancellationToken stop)
    {
        if (clip.Samples.Length == 0 || stop.IsCancellationRequested) return;

        // Not disposed: a late word from the device may still come in, and it must not hit something that is gone.
        var ended = new ManualResetEvent(false);
        Exception? failure = null;

        // Opened here and not in the constructor: the device sends its news to the window of the thread it was made on,
        // and a busy window would hold it back.
        using IWavePlayer device = _open();
        device.PlaybackStopped += (_, end) =>
        {
            failure = end.Exception;
            ended.Set();
        };
        byte[] sound = To16Bit(clip.Samples);
        device.Init(new RawSourceWaveStream(sound, 0, sound.Length, new WaveFormat(clip.Rate, 16, 1)));
        device.Play();

        int most = (int)Math.Min(int.MaxValue, clip.Samples.Length * 1000L / clip.Rate + LateMs);
        int woken = WaitHandle.WaitAny([stop.WaitHandle, ended], most);
        if (woken == 1)
        {
            if (failure != null) throw failure;
            return;
        }
        // Only a stop of the device throws away the sound it has taken already.
        device.Stop();
        if (woken != 0) throw new TimeoutException("The loudspeaker did not say that the sound has ended.");
    }

    private static byte[] To16Bit(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            float sample = float.IsNaN(samples[i]) ? 0 : Math.Clamp(samples[i], -1f, 1f);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)MathF.Round(sample * short.MaxValue, MidpointRounding.AwayFromZero));
        }
        return bytes;
    }
}
