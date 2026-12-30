using System.Buffers.Binary;

namespace VoiceDesk.Speech;

/// <summary>
/// Plain sums on sound samples. Nothing here touches a microphone, a loudspeaker or the speech model,
/// so every rule in it can be tested with made-up samples.
/// </summary>
public static class Sound
{
    /// <summary>The speech model takes 16 kHz, one channel, floats from -1 to 1.</summary>
    public const int Rate = 16000;

    /// <summary>A clip shorter than this cannot hold a word. The model would invent one.</summary>
    public const double ShortestSeconds = 0.3;

    /// <summary>The loudness of a clip with no sound at all, in decibels below full scale.</summary>
    public const double NoSound = -100;

    /// <summary>
    /// A clip quieter than this is not given to the speech model.
    /// <para>
    /// Why there is a limit: the model cannot tell a quiet clip from a loud one. Measured with this model
    /// (large-v3-turbo): a spoken test sentence gave the same words at full level and a thousand times quieter,
    /// while silence gave "Thank you.", a click gave "you", a short tone gave "Bye." and noise gave ".".
    /// So the limit has to come from the microphone, not from the model.
    /// </para>
    /// <para>
    /// Why -55: measured on a quiet real microphone. The room alone peaks at -60 dB and is quieter on
    /// average, and spoken commands came out between -46 and -38 dB. The event log holds the loudness of
    /// every recording, so the limit can be checked against another microphone.
    /// </para>
    /// </summary>
    public const double QuietBelow = -55;

    /// <summary>
    /// Below this a clip is too faint to trust a lone "Thank you." from the model.
    /// Also a guess, see <see cref="QuietBelow"/>: words said to the microphone on purpose are taken to be louder than this.
    /// </summary>
    public const double FaintBelow = -35;

    // Loudness is measured over slices of 20 ms, and a clip is as loud as its 10th loudest slice.
    private const double SliceSeconds = 0.02;
    private const int LoudSlices = 10;

    private const string BrokenHeader = "This WAV has a broken header.";

    /// <summary>16 bit samples, low byte first, as floats from -1 to 1. A stray last byte is left out.</summary>
    public static float[] ToFloats(ReadOnlySpan<byte> pcm16)
    {
        var samples = new float[pcm16.Length / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm16.Slice(i * 2, 2)) / 32768f;
        return samples;
    }

    /// <summary>
    /// The same sound at another sample rate, by drawing a straight line between neighbors.
    /// Good enough for speech that goes to the speech model. It is not meant for music.
    /// </summary>
    public static float[] Resample(float[] samples, int fromRate, int toRate = Rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fromRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(toRate);
        if (fromRate == toRate || samples.Length == 0) return samples;

        var resampled = new float[(int)Math.Round((double)samples.Length * toRate / fromRate)];
        double step = (double)fromRate / toRate;
        for (int i = 0; i < resampled.Length; i++)
        {
            double at = i * step;
            int left = (int)at;
            int right = Math.Min(left + 1, samples.Length - 1);
            resampled[i] = samples[left] + (samples[right] - samples[left]) * (float)(at - left);
        }
        return resampled;
    }

    /// <summary>The sound of a 16 bit WAV the way the speech model takes it: 16 kHz, one channel, floats.</summary>
    public static float[] FromWav(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 12 || !wav[..4].SequenceEqual("RIFF"u8) || !wav.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("These bytes are not a WAV sound.");

        int rate = 0, channels = 0;
        int at = 12;
        while (at + 8 <= wav.Length)
        {
            ReadOnlySpan<byte> name = wav.Slice(at, 4);
            // A writer that does not know the length up front may claim more than is there.
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(wav.Slice(at + 4, 4)), (uint)(wav.Length - at - 8));
            ReadOnlySpan<byte> body = wav.Slice(at + 8, size);

            if (name.SequenceEqual("fmt "u8))
            {
                if (size < 16) throw new InvalidDataException(BrokenHeader);
                int format = BinaryPrimitives.ReadInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadInt16LittleEndian(body[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                int bits = BinaryPrimitives.ReadInt16LittleEndian(body[14..]);
                if (format != 1 || bits != 16)
                    throw new NotSupportedException($"Only 16 bit PCM sound can be read. This WAV has format {format} with {bits} bits.");
                if (channels < 1 || rate < 1) throw new InvalidDataException(BrokenHeader);
            }
            else if (name.SequenceEqual("data"u8))
            {
                // The format has to come before the sound.
                if (rate == 0) throw new InvalidDataException(BrokenHeader);
                return Resample(ToMono(ToFloats(body), channels), rate);
            }

            // Chunks start on even bytes.
            at += 8 + size + (size & 1);
        }
        throw new InvalidDataException("This WAV holds no sound.");
    }

    /// <summary>
    /// How loud a clip is, in decibels below full scale: 0 is the loudest there is, <see cref="NoSound"/> is nothing.
    /// <para>
    /// It is the loudness of the 10th loudest 20 ms slice, so a clip is only as loud as a fifth of a second of it.
    /// Not the average, because one word in a long pause must still count. And not the peak, because the click
    /// of the Talk key is loud for a few milliseconds and the model hears a word in it.
    /// </para>
    /// </summary>
    public static double Loudness(ReadOnlySpan<float> samples, int rate = Rate)
    {
        int slice = (int)(rate * SliceSeconds);
        int count = samples.Length / slice;
        if (count < LoudSlices) return NoSound;

        var power = new double[count];
        for (int i = 0; i < count; i++)
        {
            double sum = 0;
            foreach (float sample in samples.Slice(i * slice, slice)) sum += (double)sample * sample;
            power[i] = sum / slice;
        }
        Array.Sort(power);
        double loud = Math.Sqrt(power[count - LoudSlices]);
        return loud <= 0 ? NoSound : Math.Max(NoSound, 20 * Math.Log10(loud));
    }

    /// <summary>The level of all the samples together, in decibels below full scale.</summary>
    internal static double Level(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float sample in samples) sum += (double)sample * sample;
        double root = Math.Sqrt(sum / samples.Length);
        // No samples give no number, which is no sound either.
        return root > 0 ? Math.Max(NoSound, 20 * Math.Log10(root)) : NoSound;
    }

    /// <summary>True when the speech model should not be asked: the clip is too short or quiet all the way.</summary>
    public static bool IsSilent(ReadOnlySpan<float> samples, int rate = Rate) =>
        samples.Length < ShortestSeconds * rate || Loudness(samples, rate) < QuietBelow;

    private static float[] ToMono(float[] samples, int channels)
    {
        if (channels == 1) return samples;
        var mono = new float[samples.Length / channels];
        for (int i = 0; i < mono.Length; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += samples[i * channels + c];
            mono[i] = sum / channels;
        }
        return mono;
    }
}
