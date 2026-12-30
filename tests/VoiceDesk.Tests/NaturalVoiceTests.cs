using System.Collections.Concurrent;
using System.Diagnostics;
using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

/// <summary>What happened in a voice test, in its order: "make x", "play x", "windows x", "hush".</summary>
internal sealed class VoiceDiary
{
    private readonly List<string> _lines = new();
    public void Add(string line) { lock (_lines) _lines.Add(line); }
    public string[] Lines { get { lock (_lines) return _lines.ToArray(); } }
    public string[] Of(string kind) => Lines.Where(l => l.StartsWith(kind + " ")).Select(l => l[(kind.Length + 1)..]).ToArray();
}

/// <summary>Makes clips that are only a number, so the player can tell which sentence it got.</summary>
internal sealed class FakeEngine(VoiceDiary diary) : ISpeechEngine
{
    public readonly List<string> Texts = new();
    public readonly List<string> Languages = new();
    /// <summary>Runs inside Make: it may wait or throw.</summary>
    public Action<string, CancellationToken> During = (_, _) => { };
    public Func<string, bool> Knows = _ => true;
    public bool Mute;
    public int StartedOn, DisposedOn;

    public Action Warming = () => { };

    public void Warm() => Warming();
    public bool Speaks(string language) => Knows(language);

    public Clip Make(string sentence, string language, CancellationToken stop)
    {
        StartedOn = Environment.CurrentManagedThreadId;
        int number;
        lock (Texts)
        {
            number = Texts.Count;
            Texts.Add(sentence);
            Languages.Add(language);
        }
        diary.Add("make " + sentence);
        During(sentence, stop);
        return new Clip(Mute ? [] : [number], 24000);
    }

    public string TextOf(Clip clip) { lock (Texts) return Texts[(int)clip.Samples[0]]; }
    public void Dispose() => DisposedOn = Environment.CurrentManagedThreadId;
}

internal sealed class FakePlayer(VoiceDiary diary, FakeEngine engine) : IPlayer
{
    /// <summary>Closed: a clip goes on until it is stopped or the gate opens.</summary>
    public readonly ManualResetEventSlim Gate = new(true);
    public Action<string> During = _ => { };
    public volatile bool Sounding;

    public void Play(Clip clip, CancellationToken stop)
    {
        string text = engine.TextOf(clip);
        Sounding = true;
        diary.Add("play " + text);
        try
        {
            During(text);
            Gate.Wait(stop);
            diary.Add("end " + text);
        }
        catch (OperationCanceledException) { }
        finally { Sounding = false; }
    }
}

/// <summary>The other voice. It speaks until the test ends it.</summary>
internal sealed class FakeOtherVoice(VoiceDiary diary) : ISpeakingVoice
{
    public Action During = () => { };
    public bool EndsAlone = true;
    private volatile bool _speaking;
    public bool Speaking => _speaking;
    public event Action? SpeakingChanged;

    public void Say(string text)
    {
        diary.Add("windows " + text);
        During();
        if (!EndsAlone) _speaking = true;
    }

    public void Hush() { diary.Add("hush"); End(); }
    public void End() { _speaking = false; SpeakingChanged?.Invoke(); }
}

// The natural voice with a made-up engine, a made-up loudspeaker and a made-up second voice. Nothing can be heard.
public class NaturalVoiceTests : IDisposable
{
    private readonly VoiceDiary _diary = new();
    private readonly FakeEngine _engine;
    private readonly FakePlayer _player;
    private readonly FakeOtherVoice _other;
    private readonly ConcurrentQueue<Exception> _failures = new();
    private readonly NaturalVoice _voice;
    private Func<ISpeechEngine> _start;
    private int _starts;

    public NaturalVoiceTests()
    {
        _engine = new FakeEngine(_diary);
        _player = new FakePlayer(_diary, _engine);
        _other = new FakeOtherVoice(_diary);
        _start = () => _engine;
        _voice = new NaturalVoice(() => { Interlocked.Increment(ref _starts); return _start(); }, _player, _other);
        _voice.Failed += _failures.Enqueue;
    }

    public void Dispose()
    {
        _player.Gate.Set();
        _voice.Dispose();
    }

    private static void Until(Func<bool> true_, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!true_())
        {
            if (watch.ElapsedMilliseconds > 5000) Assert.Fail("It never happened: " + what);
            Thread.Sleep(1);
        }
    }

    private void UntilQuiet() => Until(() => !_voice.Speaking, "the voice is quiet");

    /// <summary>Long enough for a broken rule to show itself.</summary>
    private static void AWhile() => Thread.Sleep(60);

    private void SayAndWait(string text) { _voice.Say(text); UntilQuiet(); }

    // ---- Speaking in order ----

    [Fact]
    public void Sentences_are_played_one_by_one_in_their_order()
    {
        _voice.Say("One. Two.");
        _voice.Say("Три.");
        UntilQuiet();
        Assert.Equal(new[] { "play One.", "end One.", "play Two.", "end Two.", "play Три.", "end Три." },
            _diary.Lines.Where(l => !l.StartsWith("make")));
        Assert.Equal(new[] { "en", "en", "ru" }, _engine.Languages);
        Assert.Empty(_diary.Of("windows"));
        Assert.Equal(1, _starts);
    }

    [Fact]
    public void The_first_sentence_is_heard_while_the_next_is_still_being_made()
    {
        using var second = new ManualResetEventSlim();
        _engine.During = (text, _) => { if (text == "Two.") second.Wait(5000); };
        _voice.Say("One. Two.");
        Until(() => _diary.Of("end").Contains("One."), "the first sentence is heard");
        Assert.Empty(_diary.Of("play").Skip(1));
        Assert.True(_voice.Speaking);
        second.Set();
        UntilQuiet();
        Assert.Equal(new[] { "One.", "Two." }, _diary.Of("end"));
    }

    [Fact]
    public void The_next_sentence_is_made_while_the_first_is_heard_but_not_the_whole_text()
    {
        _player.Gate.Reset();
        _voice.Say("S1. S2. S3. S4. S5. S6. S7. S8.");
        Until(() => _engine.Texts.Count >= 2 && _player.Sounding, "the second is made");
        AWhile();
        Assert.InRange(_engine.Texts.Count, 2, 4);
        _player.Gate.Set();
        UntilQuiet();
        Assert.Equal(8, _diary.Of("end").Length);
    }

    [Fact]
    public void Say_and_Hush_do_not_wait_for_the_engine_or_the_loudspeaker()
    {
        using var gate = new ManualResetEventSlim();
        _start = () => { gate.Wait(5000); return _engine; };
        var watch = Stopwatch.StartNew();
        _voice.Say("Slow start.");
        Until(() => _starts == 1, "the engine starts");
        _voice.Say("More.");
        _voice.Hush();
        _voice.Say("After.");
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
        gate.Set();
        UntilQuiet();
        Assert.Equal(new[] { "After." }, _diary.Of("play"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public void Saying_nothing_does_not_even_wake_the_engine(string? text)
    {
        _voice.Say(text!);
        Assert.False(_voice.Speaking);
        AWhile();
        Assert.Equal(0, _starts);
    }

    [Fact]
    public void A_text_of_signs_only_is_over_without_a_sound_or_a_failure()
    {
        SayAndWait("...");
        AWhile();
        Assert.Empty(_diary.Lines);
        Assert.Empty(_failures);
    }

    [Fact]
    public void Many_threads_may_talk_at_once()
    {
        Parallel.For(0, 50, i => _voice.Say($"Text {i}."));
        UntilQuiet();
        Assert.Equal(50, _diary.Of("end").Distinct().Count());
    }

    // ---- Warming ----

    [Fact]
    public void Warming_makes_the_engine_ready_once_without_counting_as_speaking()
    {
        int warmed = 0;
        _engine.Warming = () => Interlocked.Increment(ref warmed);
        _voice.Warm();
        _voice.Warm();
        Until(() => warmed == 1, "it is warm");
        Assert.False(_voice.Speaking);
        SayAndWait("Hello.");
        Assert.Equal(new[] { "Hello." }, _diary.Of("end"));
        Assert.Equal((1, 1), (_starts, warmed));
    }

    [Fact]
    public void An_engine_that_cannot_get_ready_is_let_go_and_told_once_and_the_other_voice_speaks()
    {
        int warmed = 0;
        _engine.Warming = () => { Interlocked.Increment(ref warmed); throw new IOException("no model"); };
        _voice.Warm();
        Until(() => _failures.Count == 1, "the reason is told before anything is said");
        SayAndWait("Hello. There.");
        SayAndWait("Again.");
        AWhile();
        Assert.Equal(new[] { "Hello. There.", "Again." }, _diary.Of("windows"));
        Assert.Equal("no model", Assert.Single(_failures).Message);
        Assert.Equal(1, warmed);
        Assert.NotEqual(0, _engine.DisposedOn);
    }

    [Fact]
    public void Warming_after_the_end_starts_nothing()
    {
        _voice.Dispose();
        _voice.Warm();
        AWhile();
        Assert.Equal(0, _starts);
    }

    // ---- Hush ----

    [Fact]
    public void Hush_ends_the_sound_within_a_tenth_of_a_second_and_drops_the_rest()
    {
        _player.Gate.Reset();
        _voice.Say("One. Two. Three.");
        _voice.Say("Four.");
        Until(() => _player.Sounding, "it speaks");
        var watch = Stopwatch.StartNew();
        _voice.Hush();
        Until(() => !_player.Sounding, "it is silent");
        Assert.InRange(watch.ElapsedMilliseconds, 0, 100);
        UntilQuiet();
        _player.Gate.Set();
        AWhile();
        Assert.Equal(new[] { "One." }, _diary.Of("play"));
        Assert.Empty(_diary.Of("end"));
        Assert.Empty(_failures);
    }

    [Fact]
    public void A_sentence_that_was_being_made_at_the_hush_is_never_heard()
    {
        using var gate = new ManualResetEventSlim();
        _engine.During = (text, _) => { if (text == "Old.") gate.Wait(5000); };
        _voice.Say("Old. Older.");
        _voice.Say("Still waiting.");
        Until(() => _engine.Texts.Count == 1, "it is being made");
        _voice.Hush();
        // The engine is deaf to the stop here, and still the voice counts as quiet at once.
        UntilQuiet();
        _voice.Say("New.");
        gate.Set();
        UntilQuiet();
        Assert.Equal(new[] { "New." }, _diary.Of("play"));
        Assert.Equal(new[] { "Old.", "New." }, _engine.Texts);
    }

    [Fact]
    public void Hush_tells_the_engine_to_stop_making_and_that_is_no_failure()
    {
        _engine.During = (text, stop) =>
        {
            if (text != "Old.") return;
            stop.WaitHandle.WaitOne(5000);
            stop.ThrowIfCancellationRequested();
        };
        _voice.Say("Old.");
        Until(() => _engine.Texts.Count == 1, "it is being made");
        _voice.Hush();
        SayAndWait("New.");
        Assert.Equal(new[] { "New." }, _diary.Of("play"));
        Assert.Empty(_diary.Of("windows"));
        Assert.Empty(_failures);
    }

    [Fact]
    public void Hush_still_works_when_the_engine_trips_over_its_own_stop()
    {
        _engine.During = (text, stop) =>
        {
            if (text != "Old.") return;
            stop.Register(() => throw new InvalidOperationException("tripped"));
            stop.WaitHandle.WaitOne(5000);
        };
        _voice.Say("Old.");
        Until(() => _engine.Texts.Count == 1, "it is being made");
        AWhile();
        _voice.Hush();
        Assert.Contains("hush", _diary.Lines);
        SayAndWait("New.");
        Assert.Equal(new[] { "New." }, _diary.Of("play"));
    }

    [Fact]
    public void Hush_reaches_the_other_voice_too()
    {
        _start = () => throw new IOException("no model");
        _other.EndsAlone = false;
        _voice.Say("Hello.");
        Until(() => _other.Speaking, "the other voice speaks");
        _voice.Hush();
        Assert.False(_other.Speaking);
        UntilQuiet();
    }

    [Fact]
    public void A_text_handed_over_in_the_very_moment_of_the_hush_is_silenced_again()
    {
        _start = () => throw new IOException("no model");
        _other.EndsAlone = false;
        _other.During = () => { _other.During = () => { }; _voice.Hush(); };
        _voice.Say("Hello.");
        Until(() => _diary.Of("windows").Length == 1, "it was handed over");
        UntilQuiet();
        Assert.False(_other.Speaking);
    }

    // ---- Speaking ----

    [Fact]
    public void Speaking_is_true_as_soon_as_a_text_is_taken_and_does_not_flicker_between_sentences()
    {
        var seen = new ConcurrentQueue<bool>();
        _voice.SpeakingChanged += () => seen.Enqueue(_voice.Speaking);
        _player.Gate.Reset();
        _voice.Say("One. Two. Three.");
        Assert.True(_voice.Speaking);
        Until(() => seen.Count == 1, "the start is told");
        _player.Gate.Set();
        UntilQuiet();
        Until(() => seen.Count == 2, "the end is told");
        AWhile();
        Assert.Equal(new[] { true, false }, seen);
    }

    [Fact]
    public void After_a_hush_the_end_is_told_once_though_sentences_were_ready()
    {
        int told = 0;
        _voice.SpeakingChanged += () => Interlocked.Increment(ref told);
        _player.Gate.Reset();
        _voice.Say("One. Two. Three. Four.");
        Until(() => _player.Sounding && _engine.Texts.Count == 4, "sentences are ready");
        _voice.Hush();
        UntilQuiet();
        AWhile();
        Assert.Equal(2, told);
    }

    [Fact]
    public void Speaking_lasts_until_the_loudspeaker_is_really_silent_after_a_hush()
    {
        using var fading = new ManualResetEventSlim();
        _player.During = _ => fading.Wait(5000);
        _voice.Say("One.");
        Until(() => _player.Sounding, "it speaks");
        _voice.Hush();
        AWhile();
        Assert.True(_voice.Speaking);
        fading.Set();
        UntilQuiet();
        Assert.False(_player.Sounding);
    }

    [Fact]
    public void Speaking_lasts_as_long_as_the_other_voice_speaks()
    {
        _start = () => throw new IOException("no model");
        _other.EndsAlone = false;
        int told = 0;
        _voice.SpeakingChanged += () => Interlocked.Increment(ref told);
        _voice.Say("Hello.");
        Until(() => _other.Speaking, "the other voice speaks");
        AWhile();
        Assert.True(_voice.Speaking);
        Assert.Equal(1, told);
        _other.End();
        UntilQuiet();
        Until(() => told == 2, "the end is told");
    }

    [Fact]
    public void The_Windows_voice_is_followed_while_it_speaks()
    {
        using var gate = new ManualResetEventSlim();
        // It gets as far as opening its loudspeaker, waits there and then fails: no sound is made.
        using var windows = new WindowsVoice("a", "b", _ => { gate.Wait(5000); throw new IOException("no loudspeaker"); });
        using var voice = new NaturalVoice(() => throw new IOException("no model"), _player, windows);
        voice.Say("Hello.");
        Until(() => windows.Speaking, "the Windows voice has it");
        AWhile();
        Assert.True(voice.Speaking);
        gate.Set();
        Until(() => !voice.Speaking, "it is over");
    }

    // ---- Failures ----

    [Fact]
    public void When_the_engine_cannot_start_every_text_goes_whole_to_the_other_voice_and_it_is_told_once()
    {
        _start = () => throw new IOException("no model");
        SayAndWait("One. Two.");
        SayAndWait("Готово.");
        Until(() => _failures.Count > 0, "the reason is told");
        AWhile();
        Assert.Equal(new[] { "One. Two.", "Готово." }, _diary.Of("windows"));
        Assert.Equal("no model", Assert.Single(_failures).Message);
        Assert.Equal(1, _starts);
    }

    [Fact]
    public void A_sentence_the_engine_cannot_make_goes_to_the_other_voice_in_its_place()
    {
        _engine.During = (text, _) => { if (text.StartsWith("Bad")) throw new InvalidOperationException("cannot"); };
        SayAndWait("One. Bad. Three. Bad again. Five.");
        Until(() => _failures.Count > 0, "the reason is told");
        AWhile();
        Assert.Equal(new[] { "end One.", "windows Bad.", "end Three.", "windows Bad again.", "end Five." },
            _diary.Lines.Where(l => l.StartsWith("end") || l.StartsWith("windows")));
        Assert.Single(_failures);
    }

    [Fact]
    public void The_natural_voice_does_not_talk_over_the_other_one()
    {
        _other.EndsAlone = false;
        _engine.During = (text, _) => { if (text == "Bad.") throw new InvalidOperationException("cannot"); };
        _voice.Say("Bad. Good.");
        Until(() => _other.Speaking && _engine.Texts.Count == 2, "the other voice speaks");
        AWhile();
        Assert.Empty(_diary.Of("play"));
        _other.End();
        UntilQuiet();
        Assert.Equal(new[] { "Good." }, _diary.Of("end"));
    }

    [Fact]
    public void A_sentence_that_came_out_without_any_sound_is_a_failure_and_its_words_are_not_told()
    {
        _engine.Mute = true;
        SayAndWait("Secret.");
        Assert.Equal(new[] { "Secret." }, _diary.Of("windows"));
        Until(() => _failures.Count == 1, "it is told");
        Assert.IsType<InvalidOperationException>(_failures.Single());
        Assert.DoesNotContain("Secret", _failures.Single().Message);
    }

    [Fact]
    public void A_language_the_engine_does_not_speak_goes_to_the_other_voice_without_a_failure()
    {
        _engine.Knows = language => language == "en";
        SayAndWait("Готово. Done.");
        AWhile();
        Assert.Equal(new[] { "Готово." }, _diary.Of("windows"));
        Assert.Equal(new[] { "Done." }, _diary.Of("end"));
        Assert.Empty(_failures);
    }

    [Fact]
    public void When_the_loudspeaker_fails_the_other_voice_gets_the_sentence_and_it_is_told_once()
    {
        _player.During = _ => throw new IOException("no loudspeaker");
        SayAndWait("One. Two.");
        Until(() => _failures.Count > 0, "the reason is told");
        AWhile();
        Assert.Equal(new[] { "One.", "Two." }, _diary.Of("windows"));
        Assert.Equal("no loudspeaker", Assert.Single(_failures).Message);
    }

    [Fact]
    public void Broken_handlers_and_a_broken_other_voice_never_reach_the_caller_or_end_the_voice()
    {
        _voice.Failed += _ => throw new InvalidOperationException("handler");
        _voice.SpeakingChanged += () => throw new InvalidOperationException("handler");
        _other.During = () => throw new InvalidOperationException("other");
        _engine.During = (text, _) => { if (text == "Bad.") throw new InvalidOperationException("cannot"); };
        SayAndWait("Bad.");
        _voice.Hush();
        SayAndWait("Good.");
        Assert.Equal(new[] { "Good." }, _diary.Of("end"));
        Until(() => _failures.Count == 2, "both reasons are told");
    }

    // ---- Stress ----

    [Fact]
    public void The_engine_gets_the_spoken_form_and_the_other_voice_gets_the_words_as_they_were()
    {
        SayAndWait("Готово на 45%.");
        Assert.Equal(new[] { "Готово на 45 процентов." }, _engine.Texts);
        _engine.During = (_, _) => throw new InvalidOperationException("cannot");
        SayAndWait("Готово на 45%.");
        Assert.Equal(new[] { "Готово на 45%." }, _diary.Of("windows"));
    }

    [Fact]
    public void A_list_of_stressed_words_can_be_given()
    {
        using var voice = new NaturalVoice(() => _engine, _player, _other, new RussianStress(["сло\u0301во"]));
        voice.Say("Готово слово.");
        Until(() => !voice.Speaking, "it is over");
        Assert.Equal(new[] { "Готово сло\u0301во." }, _engine.Texts);
    }

    // ---- Letting go ----

    [Fact]
    public void Dispose_ends_the_sound_and_lets_go_of_the_engine_on_the_thread_that_used_it()
    {
        _player.Gate.Reset();
        _voice.Say("One. Two.");
        Until(() => _player.Sounding, "it speaks");
        _voice.Dispose();
        Assert.False(_player.Sounding);
        Assert.False(_voice.Speaking);
        Assert.NotEqual(0, _engine.DisposedOn);
        Assert.Equal(_engine.StartedOn, _engine.DisposedOn);

        int before = _diary.Of("make").Length;
        _voice.Say("Late.");
        _voice.Hush();
        _voice.Dispose();
        AWhile();
        Assert.False(_voice.Speaking);
        Assert.Equal(before, _diary.Of("make").Length);
    }

    [Fact]
    public void Dispose_before_the_first_word_starts_nothing()
    {
        _voice.Dispose();
        _voice.Say("Hello.");
        AWhile();
        Assert.Equal(0, _starts);
        Assert.False(_voice.Speaking);
    }
}
