using System.Collections.Concurrent;
using System.Speech.Synthesis;
using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

/// <summary>One command as it lies in a stream: the first and one past the last sample that can be heard.</summary>
internal sealed record Spoken(string Text, int Start, int End);

/// <summary>One utterance the cutter handed over. <paramref name="Arrived"/> is the end of the 50 ms of sound it came with.</summary>
internal sealed record Piece(int Start, int End, int Arrived, float[] Samples);

/// <summary>
/// Makes one long stream of a room with somebody in it, in memory, and keeps where each command truly
/// starts and ends. The voices are the ones of Windows, brought down to the level of a real microphone.
/// </summary>
internal sealed class SpokenRoom
{
    public const string Zira = "Microsoft Zira Desktop", David = "Microsoft David Desktop", Irina = "Microsoft Irina Desktop";

    /// <summary>Sound this far below the loudness of the voice is taken for the silence around the words.</summary>
    private const double AudibleBelow = 30;

    private const string Measure = "open the big window and move it to the left side of the screen";
    private const string RussianMeasure = "открой большое окно и передвинь его на левую сторону экрана";

    private static readonly ConcurrentDictionary<(string Voice, string Text), Lazy<float[]>> Clips = new();

    private readonly List<float> _stream = new();
    private readonly List<Spoken> _spoken = new();
    private readonly string _voice;
    private readonly double _loudness, _room;
    private readonly Random _random;
    private double _low;

    /// <param name="loudness">The <see cref="Sound.Loudness"/> of a sentence of this voice. One gain for all it says: a short word is not turned up.</param>
    /// <param name="room">The level of the noise of the room.</param>
    public SpokenRoom(string voice, double loudness, double room, int seed = 1)
    {
        (_voice, _loudness, _room, _random) = (voice, loudness, room, new Random(seed));
        Quiet(4);
    }

    public IReadOnlyList<Spoken> Commands => _spoken;
    public float[] Samples => _stream.ToArray();
    public double Seconds => _stream.Count / (double)Sound.Rate;

    /// <summary>The noise of the room alone.</summary>
    public SpokenRoom Quiet(double seconds)
    {
        Room((int)(seconds * Sound.Rate));
        return this;
    }

    /// <summary>The noise of the room with a level that jumps ten times a second, as with somebody moving about.</summary>
    public SpokenRoom Restless(double seconds, double spread)
    {
        for (int i = 0; i < seconds * 10; i++)
        {
            double jump = spread * Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());
            int from = Room(Sound.Rate / 10);
            for (int at = from; at < _stream.Count; at++) _stream[at] *= (float)Size(jump);
        }
        return this;
    }

    /// <summary>A command. A bar in the text is a pause of <paramref name="pause"/> seconds between two sounds that can be heard.</summary>
    public SpokenRoom Say(string text, double pause = 0.5)
    {
        int start = _stream.Count;
        string[] parts = text.Split('|', StringSplitOptions.TrimEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) Quiet(pause);
            float[] clip = At(_voice, parts[i], _loudness);
            int from = Room(clip.Length);
            Mix(clip, from);
        }
        _spoken.Add(new Spoken(text.Replace("|", ""), start, _stream.Count));
        return this;
    }

    /// <summary>Talk of somebody else, laid under what is already in the stream. It is no command.</summary>
    public SpokenRoom Behind(string voice, string text, double loudness, double from, double until)
    {
        float[] clip = At(voice, text, loudness);
        for (int at = (int)(from * Sound.Rate); at < Math.Min(_stream.Count, (int)(until * Sound.Rate)); at += clip.Length + Sound.Rate / 3)
            Mix(clip, at, (int)(until * Sound.Rate));
        return this;
    }

    /// <summary>Keys struck at an uneven typing pace: a click down and a softer one up, each a few milliseconds long.</summary>
    public SpokenRoom Typing(double from, double until, double peak = -26)
    {
        for (double at = from; at < until; at += 0.09 + _random.NextDouble() * 0.16)
        {
            Click(at, peak);
            Click(at + 0.07, peak - 8);
        }
        return this;
    }

    /// <summary>A fan that comes up over a second and a half and then runs on to the end of the stream.</summary>
    public SpokenRoom Fan(double from, double level)
    {
        double low = 0;
        for (int i = (int)(from * Sound.Rate); i < _stream.Count; i++)
        {
            double up = Math.Min(1, (i - from * Sound.Rate) / (1.5 * Sound.Rate));
            _stream[i] += (float)(Rumble(ref low) * Size(level) * up);
        }
        return this;
    }

    /// <summary>Runs the stream through a cutter in pieces of 50 ms, as the microphone gives it.</summary>
    public List<Piece> Through(SpeechCutter cutter, out int dropped)
    {
        float[] all = Samples;
        var pieces = new List<Piece>();
        int lost = 0, chunk = Sound.Rate / 20;
        for (int at = 0; at < all.Length; at += chunk)
        {
            int arrived = Math.Min(all.Length, at + chunk);
            cutter.Feed(all.AsSpan(at, arrived - at), (what, said) =>
            {
                if (what == Cut.Dropped) lost++;
                if (what != Cut.Ended) return;
                // The samples of the noise are all different, so the first few of them find the place.
                int start = all.AsSpan(0, arrived).LastIndexOf(said.AsSpan(0, 32));
                if (start < 0) throw new InvalidOperationException("The utterance is not a piece of the stream.");
                pieces.Add(new Piece(start, start + said.Length, arrived, said));
            });
        }
        dropped = lost;
        return pieces;
    }

    /// <summary>The words of a voice with the silence around them cut off, at the level Windows gives.</summary>
    public static float[] Clip(string voice, string text) => Clips.GetOrAdd((voice, text), key => new Lazy<float[]>(() =>
    {
        using var speaker = new SpeechSynthesizer();
        using var wav = new MemoryStream();
        // By its exact name, or this throws: another voice in its place would be a false measurement.
        speaker.SelectVoice(key.Voice);
        speaker.SetOutputToWaveStream(wav);
        speaker.Speak(new Prompt(key.Text));
        speaker.SetOutputToNull();
        return Trim(Sound.FromWav(wav.ToArray()));
    })).Value;

    /// <summary>The words at a level as the microphone would give them.</summary>
    public static float[] At(string voice, string text, double loudness)
    {
        double gain = Math.Pow(10, (loudness - Sound.Loudness(Clip(voice, voice == Irina ? RussianMeasure : Measure))) / 20);
        return Clip(voice, text).Select(sample => (float)(sample * gain)).ToArray();
    }

    private static float[] Trim(float[] clip)
    {
        const int step = Sound.Rate / 200; // 5 ms
        double[] levels = Enumerable.Range(0, clip.Length / step).Select(i => Level(clip.AsSpan(i * step, step))).ToArray();
        double least = levels.OrderDescending().ElementAt(Math.Min(levels.Length - 1, 40)) - AudibleBelow;
        int first = Array.FindIndex(levels, level => level > least), last = Array.FindLastIndex(levels, level => level > least);
        return clip[(first * step)..((last + 1) * step)];
    }

    private static double Level(ReadOnlySpan<float> samples)
    {
        double sum = 1e-12;
        foreach (float sample in samples) sum += (double)sample * sample;
        return 10 * Math.Log10(sum / samples.Length);
    }

    private static double Size(double db) => Math.Pow(10, db / 20);

    private void Mix(float[] clip, int from, int until = int.MaxValue)
    {
        for (int i = 0; i < clip.Length && from + i < Math.Min(until, _stream.Count); i++) _stream[from + i] += clip[i];
    }

    private void Click(double at, double peak)
    {
        int from = (int)(at * Sound.Rate);
        for (int i = 0; i < Sound.Rate / 25 && from + i < _stream.Count; i++)
            _stream[from + i] += (float)((_random.NextDouble() * 2 - 1) * Size(peak) * Math.Exp(-i / (0.006 * Sound.Rate)));
    }

    /// <summary>Adds noise of the room and gives the place it starts at. The level wanders by 1.5 dB, as a room does.</summary>
    private int Room(int samples)
    {
        int from = _stream.Count;
        for (int i = 0; i < samples; i++)
        {
            double wander = 1.5 * Math.Sin(2 * Math.PI * _stream.Count / (3.7 * Sound.Rate));
            _stream.Add((float)(Rumble(ref _low) * Size(_room + wander)));
        }
        return from;
    }

    /// <summary>Noise with a power of one that is deeper than a hiss: half of it is low, as with fans and streets.</summary>
    private double Rumble(ref double low)
    {
        const double keep = 0.9;
        double white = (_random.NextDouble() * 2 - 1) * Math.Sqrt(3);
        low = low * keep + (_random.NextDouble() * 2 - 1) * Math.Sqrt(3) * Math.Sqrt(1 - keep * keep);
        return (white + low) * Math.Sqrt(0.5);
    }
}
