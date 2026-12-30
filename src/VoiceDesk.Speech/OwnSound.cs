using System.Diagnostics;

namespace VoiceDesk.Speech;

/// <summary>What the loudspeaker gives at this moment.</summary>
/// <param name="Level">In decibels, the loudest of the last moment: the sound comes out of the loudspeaker a little late.</param>
/// <param name="Settled">False while the clip may not be heard in the room yet, so its echo cannot be measured.</param>
internal readonly record struct OwnNow(double Level, bool Settled);

/// <summary>
/// Knows what VoiceDesk itself says at each moment, how loud and in which words. It stands in front of the real player
/// and lets every clip through unchanged. Safe to call from any thread.
/// </summary>
public sealed class OwnSound : IPlayer
{
    /// <summary>How late the sound may come out of the loudspeaker and back in through the microphone. A guess on the safe side: the player has buffers of 300 ms.</summary>
    private const double LateSeconds = 0.6;

    /// <summary>
    /// After a clip its echo may still sound for this long. Then nothing is known any more: what speaks after it
    /// may be the voice of Windows, whose sound does not come through here.
    /// </summary>
    private const double TailSeconds = 0.3;

    /// <summary>The words of a clip count this long after its end, because an utterance is a little older than its first loud sound.</summary>
    private const double WordsSeconds = 1.5;

    private const double SliceSeconds = 0.02;

    private sealed record Played(double[] Levels, string Words, double From)
    {
        public double? Until;
    }

    private readonly IPlayer _player;
    private readonly Func<double> _seconds;
    private readonly object _gate = new();
    private readonly List<Played> _played = new();

    public OwnSound(IPlayer player) : this(player, () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency) { }

    /// <summary>For tests: a clock that is set by hand.</summary>
    internal OwnSound(IPlayer player, Func<double> seconds) => (_player, _seconds) = (player, seconds);

    public void Play(Clip clip, CancellationToken stop)
    {
        double[] levels = Levels(clip);
        Played one;
        lock (_gate)
        {
            double now = _seconds();
            _played.RemoveAll(old => old.Until < now - WordsSeconds);
            _played.Add(one = new Played(levels, clip.Words, now));
        }
        try
        {
            _player.Play(clip, stop);
        }
        finally
        {
            lock (_gate) one.Until = _seconds();
        }
    }

    /// <summary>What sounds now, or null when nothing is known of it.</summary>
    internal OwnNow? Now()
    {
        lock (_gate)
        {
            double now = _seconds();
            if (_played.Count == 0 || _played[^1] is var last && last.Until < now - TailSeconds) return null;
            double level = _played.Max(one => Loudest(one, now));
            return new OwnNow(level, now - last.From > LateSeconds);
        }
    }

    /// <summary>The words that are being said or were said a moment ago.</summary>
    internal string Words()
    {
        lock (_gate)
        {
            double now = _seconds();
            return string.Join(' ', _played.Where(one => !(one.Until < now - WordsSeconds)).Select(one => one.Words));
        }
    }

    private static double Loudest(Played one, double now)
    {
        double level = Sound.NoSound;
        int first = Math.Max(0, (int)((now - LateSeconds - one.From) / SliceSeconds));
        int last = Math.Min(one.Levels.Length - 1, (int)((Math.Min(now, one.Until ?? now) - one.From) / SliceSeconds));
        for (int i = first; i <= last; i++) level = Math.Max(level, one.Levels[i]);
        return level;
    }

    private static double[] Levels(Clip clip)
    {
        int slice = Math.Max(1, (int)(clip.Rate * SliceSeconds));
        return clip.Samples.Chunk(slice).Select(part => Sound.Level(part)).ToArray();
    }
}
