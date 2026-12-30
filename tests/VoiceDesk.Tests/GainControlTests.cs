using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

/// <summary>
/// The limits of the cutter were tuned on a microphone without gain control. Here it gets made-up sound as gain control
/// would give it: louder speech, a room that goes down to nothing, and a gain that moves. Not measured on a real one.
/// </summary>
public class GainControlTests
{
    private readonly Random _random = new(1);
    private readonly SpeechCutter _cutter = new();
    private readonly List<float[]> _said = new();
    private int _dropped, _started;

    private static double Size(double level) => Math.Pow(10, level / 20);

    /// <summary>Sound whose level is told for each moment. A voice is a buzz in syllables of 200 ms with 80 ms between them.</summary>
    private void Feed(double seconds, Func<double, double> room, Func<double, double>? voice = null)
    {
        var sound = new float[(int)(seconds * Sound.Rate)];
        for (int i = 0; i < sound.Length; i++)
        {
            double t = i / (double)Sound.Rate, sample = (_random.NextDouble() * 2 - 1) * 1.73 * Size(room(t));
            if (voice != null && t % 0.28 < 0.2) sample += (i % 128 < 20 ? 1 : -0.18) * 2.4 * Size(voice(t));
            sound[i] = (float)Math.Clamp(sample, -1, 1);
        }
        _cutter.Feed(sound, (what, said) =>
        {
            if (what == Cut.Ended) _said.Add(said);
            if (what == Cut.Dropped) _dropped++;
            if (what == Cut.Started) _started++;
        });
    }

    [Theory]
    [InlineData(-46, -62)]
    [InlineData(-35, -62)]
    [InlineData(-20, -62)]
    [InlineData(-12, -50)]
    [InlineData(-20, -80)]
    [InlineData(-20, -100)]
    [InlineData(-46, -100)]
    public void Speech_that_is_turned_up_over_any_room_is_one_whole_utterance(double voice, double room)
    {
        // Until it has measured the room it takes -60 dB for it, so a loud one starts it once and is dropped again.
        Feed(3, _ => room);
        Assert.Empty(_said);
        _started = _dropped = 0;
        for (int i = 1; i <= 3; i++)
        {
            Feed(1.6, _ => room, _ => voice);
            Feed(1.5, _ => room);
            Assert.Equal(i, _said.Count);
            Assert.InRange(_said[^1].Length / (double)Sound.Rate, 1.6, 3);
        }
        Assert.Equal((0, 3), (_dropped, _started));
    }

    /// <summary>The gain is high after a silence and comes down in the first moment of the speech.</summary>
    [Theory]
    [InlineData(6)]
    [InlineData(12)]
    public void A_first_word_that_is_too_loud_does_not_lose_the_rest(double over)
    {
        Feed(3, _ => -60);
        Feed(2.5, _ => -60, t => -25 + over * Math.Max(0, 1 - t / 0.4));
        Feed(1.5, _ => -60);
        Assert.InRange(Assert.Single(_said).Length / (double)Sound.Rate, 2.5, 3.9);
    }

    /// <summary>In a silence the gain creeps up, and the noise of the room with it.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(5)]
    public void A_room_that_creeps_up_starts_nothing_and_the_next_words_are_heard(double seconds)
    {
        Feed(3, _ => -65);
        Feed(seconds, t => -65 + 15 * t / seconds);
        Assert.Equal(0, _started);
        Feed(1.6, _ => -50, _ => -25);
        Feed(1.5, _ => -55);
        Assert.Single(_said);
    }

    /// <summary>The gain jumps up as soon as the speech ends. The noise must not keep the utterance open for long, nor become one.</summary>
    [Fact]
    public void A_room_that_jumps_up_after_the_words_does_not_hold_the_utterance_open()
    {
        Feed(3, _ => -65);
        Feed(1.6, _ => -65, _ => -25);
        Feed(3, t => -65 + Math.Min(15, t * 30));
        Assert.InRange(Assert.Single(_said).Length / (double)Sound.Rate, 1.6, 3);
        Feed(5, _ => -50);
        Assert.Single(_said);
    }
}
