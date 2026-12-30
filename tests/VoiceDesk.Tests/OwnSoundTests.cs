using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

public class OwnSoundTests
{
    /// <summary>A player that lets the test look around while a clip is "playing".</summary>
    private sealed class Player(Action during) : IPlayer
    {
        public void Play(Clip clip, CancellationToken stop) => during();
    }

    private static Clip Tone(double seconds, float size, string words = "") =>
        new(Enumerable.Range(0, (int)(seconds * 24000)).Select(i => i % 2 == 0 ? size : -size).ToArray(), 24000) { Words = words };

    private double _now = 100;

    private void Play(Clip clip, Action<OwnSound> during, Action<OwnSound>? after = null)
    {
        OwnSound own = null!;
        own = new OwnSound(new Player(() => during(own)), () => _now);
        own.Play(clip, CancellationToken.None);
        after?.Invoke(own);
    }

    [Fact]
    public void It_knows_how_loud_the_voice_is_at_each_moment_and_minds_that_the_loudspeaker_is_late()
    {
        Clip clip = new([.. Tone(1, 0.1f).Samples, .. Tone(2, 0.01f).Samples], 24000);
        Play(clip, own =>
        {
            _now += 0.5;
            Assert.Equal(-20, own.Now()!.Value.Level, 1);
            _now += 0.9; // 0.4 s into the soft part: the loud part may still sound in the room.
            Assert.Equal(-20, own.Now()!.Value.Level, 1);
            _now += 0.4;
            Assert.Equal(-40, own.Now()!.Value.Level, 1);
        });
    }

    [Fact]
    public void Nothing_is_to_be_learned_from_a_clip_that_may_not_be_heard_yet()
    {
        Play(Tone(3, 0.1f), own =>
        {
            _now += 0.3;
            Assert.False(own.Now()!.Value.Settled);
            _now += 0.5;
            Assert.True(own.Now()!.Value.Settled);
        });
    }

    [Fact]
    public void Without_a_clip_nothing_is_known_of_the_sound_and_a_tail_belongs_to_the_clip()
    {
        Assert.Null(new OwnSound(new Player(() => { })).Now());
        Play(Tone(1, 0.1f), _ => _now += 1, own =>
        {
            _now += 0.2;
            Assert.Equal(-20, own.Now()!.Value.Level, 1);
            _now += 0.2;
            Assert.Null(own.Now());
        });
    }

    [Fact]
    public void The_words_are_those_of_the_clip_and_of_one_that_has_just_ended()
    {
        OwnSound own = null!;
        string during = "";
        own = new OwnSound(new Player(() => { during = own.Words(); _now += 1; }), () => _now);
        own.Play(Tone(1, 0.1f, "the first"), CancellationToken.None);
        own.Play(Tone(1, 0.1f, "the second"), CancellationToken.None);
        Assert.Equal("the first the second", during);
        Assert.Equal("the first the second", own.Words());
        _now += 1;
        Assert.Equal("the second", own.Words());
        _now += 1;
        Assert.Equal("", own.Words());
    }

    [Fact]
    public void A_player_that_fails_leaves_no_clip_behind()
    {
        var own = new OwnSound(new Player(() => throw new InvalidOperationException("no loudspeaker")), () => _now);
        Assert.Throws<InvalidOperationException>(() => own.Play(Tone(9, 0.1f), CancellationToken.None));
        _now += 1;
        Assert.Null(own.Now());
    }
}

public class OwnWordsTests
{
    private const string Said = "I opened your notes and wrote the three points. Press the button when you are ready.";

    [Theory]
    [InlineData("opened your notes and wrote")]
    [InlineData("Wrote the 3 points, press the button.")]
    [InlineData("notes")]
    [InlineData("I opened the notes and wrote the points")]
    public void Text_that_is_mostly_what_was_just_said_is_its_own(string heard) =>
        Assert.True(OwnWords.Are(heard, Said + " three 3"));

    [Theory]
    [InlineData("open the calculator")]
    [InlineData("what is the weather in the evening")]
    [InlineData("button the press")]
    [InlineData("")]
    [InlineData("?!")]
    public void Other_text_is_the_persons(string heard) => Assert.False(OwnWords.Are(heard, Said));

    [Theory]
    [InlineData("stop", "Say stop to stop me.")]
    [InlineData("Stop! Stop.", "Say stop to stop me.")]
    [InlineData("нет", "Да или нет?")]
    [InlineData("wrote the three points stop", Said)]
    [InlineData("no opened your notes", Said)]
    [InlineData("yes press the button", Said)]
    public void A_stop_a_no_and_a_yes_that_it_did_not_say_get_through(string heard, string said) =>
        Assert.False(OwnWords.Are(heard, said));

    [Fact]
    public void A_yes_of_its_own_question_is_no_answer()
    {
        Assert.True(OwnWords.Are("yes", "Delete it, yes or no?"));
        Assert.True(OwnWords.Are("Yes or no?", "Delete it, yes or no?"));
    }

    [Fact]
    public void Russian_words_are_compared_as_well() =>
        Assert.True(OwnWords.Are("еще три пункта", "Я записала ещё три пункта."));

    [Fact]
    public void Nothing_was_said_so_nothing_is_its_own() => Assert.False(OwnWords.Are("notes", ""));

    [Fact]
    public void A_long_text_is_compared_quickly() =>
        Assert.True(OwnWords.Are(string.Join(' ', Enumerable.Repeat("one two three", 300)), string.Join(' ', Enumerable.Repeat("one two three", 400))));
}

public class OwnWordsOfTheVoiceTests
{
    private sealed class Player : IPlayer
    {
        public readonly System.Collections.Concurrent.BlockingCollection<Clip> Clips = new();
        public void Play(Clip clip, CancellationToken stop) => Clips.Add(clip);
    }

    [Fact]
    public void The_natural_voice_tells_the_player_the_words_as_written_and_as_spoken()
    {
        var diary = new VoiceDiary();
        var player = new Player();
        using var voice = new NaturalVoice(() => new FakeEngine(diary), player, new FakeOtherVoice(diary));
        voice.Say("I press Ctrl+S.");
        Assert.True(player.Clips.TryTake(out Clip? clip, 5000));
        Assert.Contains("Ctrl+S", clip.Words);
        Assert.Contains("Control", clip.Words);
    }
}
