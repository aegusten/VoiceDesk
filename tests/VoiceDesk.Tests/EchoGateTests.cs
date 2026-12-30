using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

public class EchoGateTests
{
    private const double Room = -65;
    private readonly EchoGate _gate = new();
    private readonly Random _random = new(1);

    /// <summary>A buzz with a pitch as a voice has, at a level, over the noise of the room.</summary>
    private float[] Voice(double seconds, double level) => Mix(seconds, i => (i % 128 < 20 ? 1 : -0.18) * 2.4 * Size(level));

    private float[] Hiss(double seconds, double level) => Mix(seconds, _ => (_random.NextDouble() * 2 - 1) * 1.73 * Size(level));

    private float[] Mix(double seconds, Func<int, double> sound) => Enumerable.Range(0, (int)(seconds * Sound.Rate))
        .Select(i => (float)(sound(i) + (_random.NextDouble() * 2 - 1) * 1.73 * Size(Room))).ToArray();

    private static double Size(double level) => Math.Pow(10, level / 20);

    /// <summary>Feeds it as the microphone does and tells after how many seconds it opened, or null.</summary>
    private double? Opens(float[] sound, double own, bool settled = true)
    {
        for (int at = 0; at < sound.Length; at += 160)
            if (_gate.Feed(sound.AsSpan(at, Math.Min(160, sound.Length - at)), new OwnNow(own, settled), Room) != null)
                return at / (double)Sound.Rate;
        return null;
    }

    /// <summary>Four seconds of its own voice with little left of it, which is how the gate learns that echo cancelling works.</summary>
    private void Learned(double echo = -60) => Assert.Null(Opens(Voice(4, echo), -20));

    [Fact]
    public void The_voices_of_the_tests_have_the_level_they_say()
    {
        Assert.Equal(-40, Sound.Level(Voice(1, -40)), 0);
        Assert.Equal(-40, Sound.Level(Hiss(1, -40)), 0);
    }

    [Theory]
    [InlineData(-45)]
    [InlineData(-55)]
    [InlineData(-65)]
    public void What_is_left_of_the_echo_does_not_open_it(double echo)
    {
        for (int i = 0; i < 10; i++) Assert.Null(Opens([.. Voice(1.5, echo), .. Voice(0.3, -80)], -20));
    }

    [Fact]
    public void An_echo_that_is_not_taken_out_at_all_does_not_open_it() => Assert.Null(Opens(Voice(10, -35), -20));

    [Fact]
    public void A_clearly_louder_voice_opens_it_within_a_quarter_of_a_second()
    {
        Learned();
        Assert.InRange(Opens(Voice(1, -42), -20)!.Value, 0.14, 0.25);
    }

    [Fact]
    public void A_voice_only_a_little_louder_than_the_echo_does_not()
    {
        Learned(-50);
        Assert.Null(Opens(Voice(0.5, -43), -20));
    }

    [Fact]
    public void A_soft_first_sound_does_not_shut_out_the_loud_one_behind_it()
    {
        Learned(-50);
        Assert.NotNull(Opens([.. Voice(0.1, -42), .. Voice(0.4, -35)], -20));
    }

    [Fact]
    public void A_short_sound_is_not_enough_also_when_it_would_start_an_utterance_in_a_quiet_room()
    {
        Learned();
        Assert.Null(Opens([.. Voice(0.12, -35), .. Hiss(1, -70)], -20));
        var cutter = new SpeechCutter();
        bool started = false;
        cutter.Feed([.. Hiss(1, -70), .. Voice(0.12, -35)], (_, _) => started = true);
        Assert.True(started);
    }

    [Fact]
    public void A_loud_noise_without_a_voice_does_not_open_it()
    {
        Learned();
        Assert.Null(Opens(Hiss(2, -35), -20));
    }

    [Fact]
    public void A_quiet_moment_of_the_loudspeaker_does_not_make_the_room_loud()
    {
        Learned();
        Assert.Null(Opens(Voice(1, -56), -100));
    }

    [Fact]
    public void Before_the_sound_is_in_the_room_it_does_not_learn_that_there_is_no_echo()
    {
        Assert.Null(Opens(Hiss(2, -80), -20, settled: false));
        Assert.Equal(-20, _gate.Left);
        Opens(Hiss(2, -80), -20);
        Assert.True(_gate.Left < -35);
    }

    [Fact]
    public void It_gives_the_moment_before_and_all_the_rest()
    {
        Learned();
        float[] sound = Voice(1, -40);
        float[]? through = null;
        int fed = 0;
        for (; through == null; fed += 1600) through = _gate.Feed(sound.AsSpan(fed, 1600), new OwnNow(-20, true), Room);
        Assert.True(through.Length >= fed + 0.2 * Sound.Rate);
        Assert.Equal(sound[..fed], through[^fed..]);
    }

    [Fact]
    public void A_sentence_that_was_under_way_has_to_end_first()
    {
        Learned();
        _gate.Reset(midSentence: true);
        Assert.Null(Opens([.. Voice(1, -40), .. Hiss(0.3, -70), .. Voice(1, -40)], -20));
        Assert.Null(Opens(Hiss(0.6, -70), -20));
        Assert.NotNull(Opens(Voice(1, -40), -20));
    }

    [Fact]
    public void After_it_let_its_own_voice_through_it_asks_for_more()
    {
        Learned();
        double before = _gate.Left;
        _gate.WasEcho();
        Assert.Equal(before + 6, _gate.Left, 3);
        for (int i = 0; i < 30; i++) _gate.WasEcho();
        Assert.InRange(_gate.Left, before, 6);
    }

    [Fact]
    public void An_echo_that_got_through_once_does_not_get_through_again()
    {
        Learned();
        Assert.NotNull(Opens(Voice(1, -35), -20));
        _gate.WasEcho();
        Assert.InRange(_gate.Left, -16, -13);
        Assert.Null(Opens(Voice(1, -35), -20));
    }
}
