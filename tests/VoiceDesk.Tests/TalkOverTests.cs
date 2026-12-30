using NAudio.Wave;
using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

// Talking over the voice of VoiceDesk: the real ear, cutter and gate over a made-up microphone and a made-up loudspeaker.
public class TalkOverTests
{
    private sealed class Microphone : IWaveIn, IEchoCancelling
    {
        public bool EchoCancelled { get; set; } = true;
        public WaveFormat WaveFormat { get; set; } = new(44100, 16, 2);
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;
        public void StartRecording() { }
        public void StopRecording() => RecordingStopped?.Invoke(this, new StoppedEventArgs(null));
        public void Dispose() { }
        public void Hear(byte[] pcm) => DataAvailable?.Invoke(this, new WaveInEventArgs(pcm, pcm.Length));
    }

    /// <summary>Plays for as long as the test is inside of it.</summary>
    private sealed class Player : IPlayer
    {
        public Action During = () => { };
        public void Play(Clip clip, CancellationToken stop) => During();
    }

    private const string Said = "I opened your notes and wrote the three points";

    private double _now = 100;
    private readonly Player _player = new();
    private readonly OwnSound _own;
    private readonly Microphone _microphone = new();
    private readonly LiveEar _ear;
    private readonly List<float[]> _utterances = new();
    private readonly List<bool> _hearing = new();
    private int _interrupted;
    private string _text = "open the calculator";

    public TalkOverTests()
    {
        _own = new OwnSound(_player, () => _now);
        _ear = new LiveEar(() => _microphone, null, _own);
        _ear.Utterance += _utterances.Add;
        _ear.Hearing += _hearing.Add;
        _ear.Interrupted += () => _interrupted++;
        Assert.True(_ear.Start());
        Hear(Quiet(1));
    }

    private static float[] Quiet(double seconds) => new float[(int)(seconds * Sound.Rate)];

    private static float[] Voice(double seconds, float size = 0.1f) =>
        Enumerable.Range(0, (int)(seconds * Sound.Rate)).Select(i => i % 128 < 20 ? size : -size / 10).ToArray();

    /// <summary>Hands the sound over in packets of 10 ms, and the clock of the loudspeaker goes along.</summary>
    private void Hear(params float[][] parts)
    {
        foreach (float[] piece in parts.SelectMany(part => part).Chunk(Sound.Rate / 100))
        {
            _now += 0.01;
            _microphone.Hear(piece.SelectMany(s => BitConverter.GetBytes((short)(s * 32767))).ToArray());
        }
    }

    /// <summary>The voice says a long sentence, and all of <paramref name="during"/> happens while it does.</summary>
    private void Speak(Action during, bool on = true)
    {
        if (on) _ear.Speaking(true);
        _player.During = during;
        _own.Play(new Clip(Voice(60, 0.3f), Sound.Rate) { Words = Said }, CancellationToken.None);
    }

    /// <summary>Four seconds in which only a little of its own voice comes back.</summary>
    private void Learn() => Hear(Voice(4, 0.001f));

    private Task<Heard> TextOf(float[] samples) =>
        _ear.WithoutOwnWords((_, _) => Task.FromResult(new Heard(_text, "en", 0.1)))(samples, CancellationToken.None);

    [Fact]
    public async Task A_person_who_talks_over_it_hushes_it_at_once_and_is_heard_whole()
    {
        Speak(() =>
        {
            Learn();
            Assert.Equal(0, _interrupted);
            Hear(Voice(0.3));
            Assert.Equal(1, _interrupted);
            Assert.Equal([true], _hearing);
        });
        _ear.Speaking(false);
        Hear(Voice(0.7), Quiet(1));

        float[] said = Assert.Single(_utterances);
        Assert.True(said.Count(s => s > 0.05f) >= Voice(0.98).Count(s => s > 0.05f), "The start of the words is missing.");
        Assert.Equal([true, false], _hearing);
        Assert.Equal(1, _interrupted);
        Assert.Equal("open the calculator", (await TextOf(said)).Text);
    }

    [Fact]
    public void Its_own_voice_does_not_interrupt_it()
    {
        Speak(() => Hear(Voice(2, 0.01f), Quiet(0.2), Voice(2, 0.01f), Quiet(0.2), Voice(2, 0.01f)));
        Assert.Equal(0, _interrupted);
        Assert.Empty(_hearing);
        Assert.Empty(_utterances);
    }

    [Theory]
    [InlineData("not cancelled")]
    [InlineData("a plain microphone")]
    [InlineData("a voice whose sound is not known")]
    public void Without_echo_cancelling_or_without_its_own_sound_it_is_held_as_before(string why)
    {
        var plain = new EarlyHearingTests.Microphone();
        using var other = new LiveEar(() => plain, null, _own);
        int heard = 0;
        other.Interrupted += () => heard++;
        other.Utterance += _ => heard++;
        if (why == "not cancelled") _microphone.EchoCancelled = false;
        if (why == "a plain microphone")
        {
            Assert.True(other.Start());
            other.Speaking(true);
            Speak(() =>
            {
                _now += 1;
                // Little echo first: were it listening, it would now be ready to open.
                plain.Hear([.. Voice(4, 0.001f), .. Voice(2), .. Quiet(1)]);
            }, on: false);
        }
        else if (why == "not cancelled") Speak(() => { Learn(); Hear(Voice(2), Quiet(1)); });
        else
        {
            _ear.Speaking(true);
            Hear(Voice(2), Quiet(1));
        }
        Assert.Equal((0, 0, 0), (_interrupted, _utterances.Count, heard));

        _ear.Speaking(false);
        Hear(Quiet(0.4), Voice(0.6), Quiet(1));
        Assert.Single(_utterances);
        Assert.Equal(0, _interrupted);
    }

    [Fact]
    public void Echo_cancelling_that_stops_in_the_middle_holds_the_ear_from_there_on()
    {
        Speak(() =>
        {
            Learn();
            _microphone.EchoCancelled = false;
            Hear(Voice(2), Quiet(1));
        });
        Assert.Equal(0, _interrupted);
        Assert.Empty(_utterances);
    }

    [Fact]
    public void After_the_interruption_it_is_strict_again_when_the_voice_still_speaks()
    {
        Speak(() =>
        {
            Learn();
            Hear(Voice(0.6), Quiet(1));
            Assert.Single(_utterances);
            Hear(Voice(2, 0.004f), Quiet(1));
            Assert.Single(_utterances);
            Hear(Voice(0.6), Quiet(1));
        });
        Assert.Equal(2, _utterances.Count);
        Assert.Equal(2, _interrupted);
    }

    /// <summary>A task that runs on may say its next line right after the hush.</summary>
    [Fact]
    public void A_voice_that_starts_again_is_hushed_again_and_the_person_is_heard_to_the_end()
    {
        Speak(() => { Learn(); Hear(Voice(0.4)); });
        _ear.Speaking(false);
        Hear(Voice(0.2));
        Speak(() =>
        {
            Assert.Equal(2, _interrupted);
            Hear(Voice(0.2));
        });
        _ear.Speaking(false);
        Hear(Voice(0.2), Quiet(1));

        float[] said = Assert.Single(_utterances);
        Assert.True(said.Count(s => s > 0.05f) >= Voice(0.98).Count(s => s > 0.05f), "A part of the words is missing.");
        Assert.Equal([true, false], _hearing);

        // It is over, so the next time the voice speaks nobody has talked over it yet.
        Speak(() => Hear(Voice(1, 0.001f)));
        Assert.Equal(2, _interrupted);
        Assert.Single(_utterances);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void After_a_stop_or_a_hold_nobody_talks_over_the_voice_any_more(bool stop)
    {
        Speak(() => { Learn(); Hear(Voice(0.4)); });
        if (stop) _ear.Forget();
        else _ear.Hold("typing", true);
        _ear.Speaking(false);
        _ear.Speaking(true);
        Assert.Equal(1, _interrupted);
    }

    [Theory]
    [InlineData("talk key")]
    [InlineData("typing")]
    public void Another_hold_goes_before_talking_over(string why)
    {
        Speak(() =>
        {
            Learn();
            _ear.Hold(why, true);
            Hear(Voice(1), Quiet(1));
            _ear.Hold(why, false);
            Assert.Equal(0, _interrupted);
            Hear(Quiet(0.5), Voice(0.5));
            Assert.Equal(1, _interrupted);
        });
    }

    [Fact]
    public void A_sentence_under_way_when_the_voice_begins_is_dropped_and_its_rest_does_not_interrupt()
    {
        Speak(Learn);
        _ear.Speaking(false);
        Hear(Quiet(1), Voice(0.5));
        Assert.Equal([true], _hearing);
        Speak(() =>
        {
            Assert.Equal([true, false], _hearing);
            Hear(Voice(1), Quiet(0.6));
            Assert.Equal(0, _interrupted);
            Hear(Voice(0.5));
            Assert.Equal(1, _interrupted);
        });
        Assert.Empty(_utterances);
    }

    [Fact]
    public async Task Its_own_words_that_got_through_are_dropped_and_it_asks_for_a_louder_voice()
    {
        Speak(() => { Learn(); Hear(Voice(0.6, 0.02f), Quiet(1)); });
        Assert.Equal(1, _interrupted);
        _text = "opened your notes and wrote the points";
        Heard heard = await TextOf(Assert.Single(_utterances));
        Assert.Equal(("", (string?)null), (heard.Text, heard.Problem));

        Speak(() => Hear(Voice(0.6, 0.02f), Quiet(1)), on: false);
        Assert.Equal(1, _interrupted);
    }

    [Fact]
    public async Task The_same_words_said_after_it_has_ended_are_the_persons()
    {
        Speak(Learn);
        _ear.Speaking(false);
        Hear(Quiet(0.4), Voice(0.6), Quiet(1));
        _text = "wrote the three points";
        Assert.Equal(_text, (await TextOf(Assert.Single(_utterances))).Text);
    }

    [Fact]
    public async Task A_stop_over_a_sentence_with_that_word_is_still_a_stop()
    {
        Speak(() => { Learn(); Hear(Voice(0.6), Quiet(1)); });
        _text = "Stop.";
        Assert.Equal("Stop.", (await TextOf(Assert.Single(_utterances))).Text);
    }

    [Fact]
    public void A_stop_drops_what_is_said_over_it()
    {
        Speak(() =>
        {
            Learn();
            Hear(Voice(0.4));
            _ear.Forget();
            Hear(Quiet(1));
        });
        Assert.Empty(_utterances);
        Assert.Equal([true, false], _hearing);
    }
}
