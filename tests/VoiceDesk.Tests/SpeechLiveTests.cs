using System.Diagnostics;
using System.Speech.Synthesis;
using VoiceDesk.Speech;
using Whisper.net.LibraryLoader;
using Xunit.Abstractions;

namespace VoiceDesk.Tests;

/// <summary>A live test that needs the speech model file. Skipped with a plain message while the file is not there.</summary>
public sealed class ModelFactAttribute : FactAttribute
{
    public ModelFactAttribute()
    {
        if (!File.Exists(SpeechLiveTests.ModelPath))
            Skip = $"The speech model file is not there yet: {SpeechLiveTests.ModelPath}";
    }
}

// Live tests of speaking and listening. They need the Windows voices and the speech model file,
// but no loudspeaker and no microphone: every sentence is spoken into memory or into nothing, and heard from memory.
//
// To hear with the processor instead of the graphics card, set VOICEDESK_SPEECH_ON=processor for the run.
// The processor needs about 18 seconds for a clip, so the whole run then takes minutes.
public sealed class SpeechLiveTests(ITestOutputHelper output, SpeechLiveTests.Ears ears) : IClassFixture<SpeechLiveTests.Ears>
{
    public static string ModelPath =>
        Environment.GetEnvironmentVariable("VOICEDESK_SPEECH_MODEL") is { Length: > 0 } path ? path : Listener.DefaultModelPath;

    private static bool OnProcessor => Environment.GetEnvironmentVariable("VOICEDESK_SPEECH_ON") == "processor";

    /// <summary>
    /// One loaded speech model for the tests here, with a listener around it.
    /// Loaded when the first test asks for it, so a missing file ends in a skip and a test that brings its own model loads no second one.
    /// </summary>
    public sealed class Ears : IAsyncLifetime
    {
        private readonly object _gate = new();
        private WhisperModel? _model;
        private Listener? _listener;

        internal WhisperModel Model
        {
            get
            {
                lock (_gate) return _model ??= WhisperModel.Load(ModelPath, graphicsCard: !OnProcessor);
            }
        }

        public Listener Listener
        {
            get
            {
                WhisperModel model = Model;
                lock (_gate) return _listener ??= new Listener(() => model);
            }
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            if (_listener != null) await _listener.DisposeAsync();
            else if (_model != null) await _model.DisposeAsync();
        }
    }

    private const string Zira = "Microsoft Zira Desktop";
    private const string Irina = "Microsoft Irina Desktop";

    /// <summary>About 16 seconds of speech. Even into nothing it takes the voice a while to get through.</summary>
    private static readonly string LongText =
        string.Join(" ", Enumerable.Repeat("This is a long sentence that takes a while to say out loud.", 40));

    /// <summary>What a voice did, in the order it happened.</summary>
    private sealed class Diary
    {
        private readonly List<string> _events = new();
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        public int Speakers;

        public void Add(string what)
        {
            lock (_events) _events.Add(what);
        }

        public string[] Events
        {
            get { lock (_events) return _events.ToArray(); }
        }

        public int Count(string start) => Events.Count(e => e.StartsWith(start));

        public double Seconds => _watch.Elapsed.TotalSeconds;
    }

    /// <summary>A voice that speaks into nothing and writes down what it does. No test may make one that can be heard.</summary>
    private static WindowsVoice Mute(Diary heard, string english = Zira, string russian = Irina) =>
        new(english, russian, speaker =>
        {
            speaker.SetOutputToNull();
            Interlocked.Increment(ref heard.Speakers);
            speaker.SpeakStarted += (_, _) => heard.Add("started");
            speaker.VoiceChange += (_, e) => heard.Add("voice " + e.Voice.Name);
            speaker.SpeakCompleted += (_, e) => heard.Add(e.Cancelled ? "cut" : e.Error != null ? "failed" : "done");
        });

    private static void WaitFor(Func<bool> until, string what, int seconds = 20)
    {
        var watch = Stopwatch.StartNew();
        while (!until())
        {
            Assert.True(watch.Elapsed.TotalSeconds < seconds, "Waited too long for: " + what);
            Thread.Sleep(5);
        }
    }

    /// <summary>The same text from a voice picked by its exact name, to compare against.</summary>
    private static byte[] Spoken(string voice, string text)
    {
        using var speaker = new SpeechSynthesizer();
        using var wav = new MemoryStream();
        speaker.SetOutputToWaveStream(wav);
        speaker.SelectVoice(voice);
        speaker.Speak(new Prompt(text));
        speaker.SetOutputToNull();
        return wav.ToArray();
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void A_sentence_becomes_a_wav_that_holds_speech()
    {
        using var voice = new WindowsVoice(Zira, Irina);
        byte[] wav = voice.ToWav("Open Notepad and write hello");
        float[] samples = Sound.FromWav(wav);

        output.WriteLine($"{wav.Length} bytes, {samples.Length / 16000.0:F2} s, loudness {Sound.Loudness(samples):F1} dB");
        Assert.InRange(samples.Length / 16000.0, 1.0, 6.0);
        Assert.False(Sound.IsSilent(samples));
        Assert.True(Sound.Loudness(samples) > Sound.FaintBelow);
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void English_text_is_spoken_by_the_English_voice_named()
    {
        using var voice = new WindowsVoice(Zira, Irina);
        // On this PC the search by name of Windows itself gives "Microsoft Zira" for "Microsoft Zira Desktop". They sound different.
        Assert.Equal(Spoken(Zira, "Open Notepad and write hello"), voice.ToWav("Open Notepad and write hello"));
        Assert.NotEqual(Spoken("Microsoft David Desktop", "Open Notepad and write hello"), voice.ToWav("Open Notepad and write hello"));
    }

    [Theory]
    [Trait("Category", "Speech")]
    [InlineData("Открой блокнот и напиши привет")]
    [InlineData("Открой Notepad и напиши hello")]
    public void Russian_and_mixed_text_is_spoken_by_the_Russian_voice(string text)
    {
        using var voice = new WindowsVoice(Zira, Irina);
        byte[] wav = voice.ToWav(text);
        Assert.Equal(Spoken(Irina, text), wav);
        // An English voice would have left most or all of it out.
        Assert.True(Sound.FromWav(wav).Length > 2 * 16000, "too short to hold the whole sentence");
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void A_voice_that_is_not_installed_gives_way_to_one_of_the_same_language()
    {
        using var voice = new WindowsVoice("Microsoft Nobody Desktop", "Microsoft Nikto Desktop");
        Assert.False(Sound.IsSilent(Sound.FromWav(voice.ToWav("Open Notepad and write hello"))));
        Assert.False(Sound.IsSilent(Sound.FromWav(voice.ToWav("Открой блокнот и напиши привет"))));
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void Sentences_are_spoken_one_after_the_other_each_in_its_own_voice()
    {
        var heard = new Diary();
        using var voice = Mute(heard);
        voice.Say(LongText);
        voice.Say("Открываю блокнот");
        voice.Say("Done");
        voice.Say("Готово");
        WaitFor(() => heard.Count("done") == 4, "four sentences");

        Assert.Equal(new[]
        {
            "started", "voice " + Zira, "done",
            "started", "voice " + Irina, "done",
            "started", "voice " + Zira, "done",
            "started", "voice " + Irina, "done",
        }, heard.Events);
        Assert.Equal(1, heard.Speakers);
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void Say_comes_back_at_once_while_the_voice_is_still_talking()
    {
        var heard = new Diary();
        using var voice = Mute(heard);
        voice.Say(LongText);
        WaitFor(() => heard.Count("started") == 1, "the first sentence to start");

        var watch = Stopwatch.StartNew();
        voice.Say("Открываю блокнот");
        voice.Say(LongText);
        double waited = watch.Elapsed.TotalSeconds;

        // The voice needs about half a second for the long text. Say must not wait for it.
        Assert.Equal(0, heard.Count("done"));
        Assert.True(waited < 0.2, $"Say took {waited:F3} s");
        WaitFor(() => heard.Count("done") == 3, "three sentences");
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void Hush_cuts_the_sentence_and_drops_the_waiting_ones()
    {
        var heard = new Diary();
        using var voice = Mute(heard);
        voice.Say(LongText);
        voice.Say(LongText);
        voice.Say("Открываю блокнот");
        WaitFor(() => heard.Count("started") == 1, "the first sentence to start");

        double before = heard.Seconds;
        voice.Hush();
        WaitFor(() => heard.Count("cut") == 1, "the sentence to be cut");
        double took = heard.Seconds - before;

        voice.Say("After the hush");
        WaitFor(() => heard.Count("done") == 1, "the sentence after the hush");
        Thread.Sleep(200);

        output.WriteLine($"cut {took * 1000:F0} ms after Hush");
        Assert.True(took < 0.5, $"the cut took {took:F3} s");
        // The two waiting sentences never started.
        Assert.Equal(new[] { "started", "cut", "started", "done" }, heard.Events.Where(e => !e.StartsWith("voice")));
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void Hush_right_after_Say_lets_nothing_be_spoken_to_the_end()
    {
        var heard = new Diary();
        using var voice = Mute(heard);
        for (int i = 0; i < 20; i++)
        {
            voice.Say(LongText);
            voice.Say(LongText);
            voice.Hush();
        }
        Thread.Sleep(600);

        Assert.Equal(0, heard.Count("done"));
        Assert.Equal(heard.Count("started"), heard.Count("cut"));
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void Say_and_Hush_from_many_threads_never_let_two_sentences_overlap()
    {
        var heard = new Diary();
        using var voice = Mute(heard);
        Parallel.For(0, 8, thread =>
        {
            for (int i = 0; i < 10; i++)
            {
                voice.Say(thread % 2 == 0 ? "Opening Notepad" : "Открываю блокнот");
                if (i == 5 && thread == 3) voice.Hush();
            }
        });
        voice.Say("The last one");
        WaitFor(() => heard.Events.Length > 0 && heard.Events[^1] == "done" && heard.Count("started") == heard.Count("done") + heard.Count("cut"),
            "all sentences to end");
        Thread.Sleep(300);

        // A sentence starts only after the one before it has ended.
        string[] order = heard.Events.Where(e => !e.StartsWith("voice")).ToArray();
        for (int i = 0; i < order.Length; i++)
            Assert.True(i % 2 == 0 ? order[i] == "started" : order[i] is "done" or "cut", $"event {i} is {order[i]}");
        Assert.InRange(heard.Count("started"), 1, 81);
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void Letting_go_of_a_talking_voice_is_quick_and_quiet()
    {
        var heard = new Diary();
        var voice = Mute(heard);
        voice.Say(LongText);
        voice.Say(LongText);
        WaitFor(() => heard.Count("started") == 1, "the first sentence to start");

        var watch = Stopwatch.StartNew();
        voice.Dispose();
        Assert.True(watch.Elapsed.TotalSeconds < 2, $"Dispose took {watch.Elapsed.TotalSeconds:F2} s");

        voice.Say("Too late");
        voice.Hush();
        voice.Dispose();
        Thread.Sleep(300);
        Assert.Equal(1, heard.Count("started"));
        Assert.Equal(0, heard.Count("done"));
    }

    [Fact]
    [Trait("Category", "Speech")]
    public void A_voice_that_cannot_speak_says_why_and_takes_the_next_sentence()
    {
        var problems = new List<Exception>();
        var heard = new Diary();
        using var voice = new WindowsVoice(Zira, Irina, speaker =>
        {
            // A sound card that fails once, then nothing.
            if (Interlocked.Increment(ref heard.Speakers) == 1) throw new InvalidOperationException("No sound card.");
            speaker.SetOutputToNull();
            speaker.SpeakCompleted += (_, e) => heard.Add(e.Cancelled ? "cut" : "done");
        });
        voice.Failed += problem => { lock (problems) problems.Add(problem); };

        voice.Say("Opening Notepad");
        WaitFor(() => { lock (problems) return problems.Count == 1; }, "the problem to be told");
        Assert.Equal("No sound card.", problems[0].Message);

        voice.Say("Trying again");
        WaitFor(() => heard.Count("done") == 1, "the next sentence");
    }

    // ---- Listening ----
    // The loop is closed without a sound: a Windows voice speaks into memory and the listener hears it from there.

    private const string David = "Microsoft David Desktop";

    // About 3 seconds and about 10 seconds when spoken by the Windows voices.
    private const string EnglishSentence = "Open Notepad and write a note for tomorrow";
    private const string RussianSentence = "Открой блокнот и напиши заметку";
    private const string LongEnglish =
        "Open the browser and go to the weather page, look up the forecast for tomorrow, " +
        "then open Notepad and write the temperature and the chance of rain in a new note";
    private const string LongRussian =
        "Открой браузер и зайди на страницу погоды, посмотри прогноз на завтра, " +
        "открой блокнот и запиши температуру в новую заметку";

    private const string ClosedText = "The listener is closed.";

    private static readonly string[] EnglishOrRussian = ["en", "ru"];

    /// <summary>A sentence from a Windows voice, as the 16 kHz samples the listener takes.</summary>
    private static float[] Clip(string text, string english = Zira)
    {
        using var voice = new WindowsVoice(english, Irina);
        return Sound.FromWav(voice.ToWav(text));
    }

    private static float[] Tone(double seconds, double decibels, double hz = 220)
    {
        double amplitude = Math.Sqrt(2) * Math.Pow(10, decibels / 20);
        var tone = new float[(int)(seconds * Sound.Rate)];
        for (int i = 0; i < tone.Length; i++) tone[i] = (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / Sound.Rate));
        return tone;
    }

    /// <summary>The words of a sentence in lower case and without its signs, to compare what was said with what was heard.</summary>
    private static string[] Bare(string text) =>
        new string(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static double Length(float[] samples) => samples.Length / (double)Sound.Rate;

    private void Print(string clip, float[] samples, Heard heard) =>
        output.WriteLine($"{clip}: {Length(samples):F2} s of sound at {Sound.Loudness(samples):F1} dB, " +
                         $"heard in {heard.Seconds:F3} s: [{heard.Language}] \"{heard.Text}\"{(heard.Problem == null ? "" : " PROBLEM: " + heard.Problem)}");

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task An_English_sentence_comes_back_word_for_word()
    {
        foreach (string voice in new[] { Zira, David })
        {
            float[] clip = Clip(EnglishSentence, voice);
            Heard heard = await ears.Listener.HearAsync(clip);
            Print(voice, clip, heard);

            Assert.Null(heard.Problem);
            Assert.Equal(Bare(EnglishSentence), Bare(heard.Text));
            Assert.Equal("en", heard.Language);
            Assert.Equal(heard.Text.Trim(), heard.Text);
            Assert.True(heard.Seconds > 0);
        }
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task A_Russian_sentence_comes_back_word_for_word()
    {
        float[] clip = Clip(RussianSentence);
        Heard heard = await ears.Listener.HearAsync(clip);
        Print(Irina, clip, heard);

        Assert.Null(heard.Problem);
        Assert.Equal(Bare(RussianSentence), Bare(heard.Text));
        Assert.Equal("ru", heard.Language);
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task A_long_sentence_comes_back_word_for_word_in_both_languages()
    {
        foreach (var (sentence, language) in new[] { (LongEnglish, "en"), (LongRussian, "ru") })
        {
            float[] clip = Clip(sentence);
            Heard heard = await ears.Listener.HearAsync(clip);
            Print("long " + language, clip, heard);

            Assert.Equal(Bare(sentence), Bare(heard.Text));
            Assert.Equal(language, heard.Language);
        }
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task One_short_word_is_heard_in_both_languages()
    {
        foreach (var (word, language) in new[] { ("Stop", "en"), ("Стоп", "ru") })
        {
            float[] clip = Clip(word);
            Heard heard = await ears.Listener.HearAsync(clip);
            Print(word, clip, heard);

            Assert.Equal(Bare(word), Bare(heard.Text));
            Assert.Equal(language, heard.Language);
        }
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task Silence_is_not_given_to_the_model_which_would_make_up_words_for_it()
    {
        Listener listener = ears.Listener;
        var silence = new float[Sound.Rate];
        int asked = listener.Asked;
        Heard heard = await listener.HearAsync(silence);

        Assert.Equal(new Heard("", "", heard.Seconds), heard);
        Assert.Equal(asked, listener.Asked);
        // What the model says when it is asked all the same. This is why it is not asked.
        var (said, language) = await ears.Model.AskAsync(silence, null, CancellationToken.None);
        output.WriteLine($"a second of silence, given to the model all the same: [{language}] \"{said}\"");
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task A_faint_clip_without_speech_gives_empty_text()
    {
        // Loud enough to get to the model, too faint to believe a lone "Bye." or "Thank you.".
        float[] clip = Tone(0.3, -45);
        Listener listener = ears.Listener;
        Assert.False(Sound.IsSilent(clip));
        int asked = listener.Asked;

        var (said, language) = await ears.Model.AskAsync(clip, null, CancellationToken.None);
        output.WriteLine($"a faint tone of 0.3 s, as the model heard it: [{language}] \"{said}\"");
        Heard heard = await listener.HearAsync(clip);

        Assert.Equal(new Heard("", "", heard.Seconds), heard);
        Assert.True(listener.Asked > asked, "the model was not asked, so this showed nothing");
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task A_stop_before_the_start_or_in_the_middle_ends_the_listening()
    {
        float[] clip = Clip(LongEnglish);
        Listener listener = ears.Listener;
        Assert.Null(await listener.WarmAsync());

        using var before = new CancellationTokenSource();
        before.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listener.HearAsync(clip, before.Token));

        using var during = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        Task<Heard> hearing = listener.HearAsync(clip, during.Token);
        during.CancelAfter(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hearing);
        output.WriteLine($"stopped {watch.Elapsed.TotalSeconds:F3} s after the start, 0.05 s of it before the stop was asked");

        // And it still listens after that.
        Heard heard = await listener.HearAsync(clip);
        Assert.Equal(Bare(LongEnglish), Bare(heard.Text));
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task A_model_that_was_stopped_in_the_middle_can_be_let_go_at_once()
    {
        float[] clip = Clip(LongEnglish);
        for (int round = 1; round <= 3; round++)
        {
            // A model of its own, so that nothing swallows an error of letting go.
            WhisperModel model = WhisperModel.Load(ModelPath, graphicsCard: !OnProcessor);
            var watch = Stopwatch.StartNew();
            var (whole, _) = await model.AskAsync(clip, null, CancellationToken.None);
            double undisturbed = watch.Elapsed.TotalSeconds;

            using var stop = new CancellationTokenSource();
            watch.Restart();
            Task<(string Text, string Language)> asking = Task.Run(() => model.AskAsync(clip, null, stop.Token));
            stop.CancelAfter(50);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
            double stopped = watch.Elapsed.TotalSeconds;

            // Right after the stop: if the stopped pass still ran inside the model, this one would wait for it or fail.
            watch.Restart();
            var (after, _) = await model.AskAsync(clip, null, CancellationToken.None);
            double afterStop = watch.Elapsed.TotalSeconds;

            using var again = new CancellationTokenSource();
            asking = Task.Run(() => model.AskAsync(clip, null, again.Token));
            again.CancelAfter(50);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
            watch.Restart();
            await model.DisposeAsync();
            output.WriteLine($"round {round}: undisturbed {undisturbed:F3} s, stopped after {stopped:F3} s, the next clip took {afterStop:F3} s, letting go took {watch.Elapsed.TotalSeconds:F3} s");

            Assert.Equal(Bare(LongEnglish), Bare(whole));
            Assert.Equal(Bare(LongEnglish), Bare(after));
        }
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task Letting_go_of_a_listener_in_the_middle_of_a_clip_really_lets_the_model_go()
    {
        float[] clip = Clip(LongEnglish);
        WhisperModel model = WhisperModel.Load(ModelPath, graphicsCard: !OnProcessor);
        var listener = new Listener(() => model);
        Assert.Null(await listener.WarmAsync());

        Task<Heard> hearing = listener.HearAsync(clip);
        await Task.Delay(50);
        await listener.DisposeAsync();
        Heard heard = await hearing;

        Assert.Equal(new Heard("", "", heard.Seconds, ClosedText), heard);
        // A model that is gone refuses to hear. One that could not be let go would answer.
        await Assert.ThrowsAsync<ObjectDisposedException>(() => model.AskAsync(clip, null, CancellationToken.None));
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task Two_clips_at_once_are_both_heard()
    {
        float[] english = Clip(EnglishSentence);
        float[] russian = Clip(RussianSentence);
        Listener listener = ears.Listener;

        Heard[] heard = await Task.WhenAll(
            Task.Run(() => listener.HearAsync(english)),
            Task.Run(() => listener.HearAsync(russian)));

        Assert.Equal(Bare(EnglishSentence), Bare(heard[0].Text));
        Assert.Equal(Bare(RussianSentence), Bare(heard[1].Text));
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task The_model_can_be_held_to_English_or_Russian()
    {
        float[] english = Clip(EnglishSentence);
        float[] russian = Clip(RussianSentence);
        WhisperModel model = ears.Model;

        var watch = Stopwatch.StartNew();
        Assert.Equal("en", model.Pick(english, EnglishOrRussian));
        Assert.Equal("ru", model.Pick(russian, EnglishOrRussian));
        output.WriteLine($"picking the language of two clips took {watch.Elapsed.TotalSeconds:F3} s");

        var (said, language) = await model.AskAsync(russian, "ru", CancellationToken.None);
        Assert.Equal("ru", language);
        Assert.Equal(Bare(RussianSentence), Bare(said));

        // After that the model finds the language itself again.
        (said, language) = await model.AskAsync(english, null, CancellationToken.None);
        Assert.Equal("en", language);
        Assert.Equal(Bare(EnglishSentence), Bare(said));
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task The_listener_says_whether_the_graphics_card_or_the_processor_does_the_work()
    {
        Assert.Null(await ears.Listener.WarmAsync());
        output.WriteLine($"runtime: {ears.Listener.Runtime}, native part: {RuntimeOptions.LoadedLibrary}");
        Assert.Equal(OnProcessor ? SpeechRuntime.Processor : SpeechRuntime.GraphicsCard, ears.Listener.Runtime);
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task A_graphics_card_that_is_not_there_leaves_the_work_to_the_processor_and_the_listener_says_so()
    {
        // Card number 99 does not exist. The library loads all the same and quietly uses the processor.
        await using var listener = new Listener(ModelPath, graphicsCard: true, card: 99);
        Assert.Null(await listener.WarmAsync());
        Assert.Equal(SpeechRuntime.Processor, listener.Runtime);
    }

    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task A_listener_kept_off_the_graphics_card_hears_on_the_processor_until_it_is_let_go()
    {
        float[] clip = Clip(EnglishSentence);
        var listener = new Listener(ModelPath, graphicsCard: false);
        Assert.Null(listener.Runtime);

        // Not warmed: the first recording loads the model.
        Heard heard = await listener.HearAsync(clip);
        Print("on the processor, with the load", clip, heard);
        Assert.Equal(SpeechRuntime.Processor, listener.Runtime);
        Assert.Equal(Bare(EnglishSentence), Bare(heard.Text));

        await listener.DisposeAsync();
        await listener.DisposeAsync();
        Heard after = await listener.HearAsync(clip);
        Assert.Equal(new Heard("", "", after.Seconds, ClosedText), after);
    }

    [Fact]
    [Trait("Category", "Speech")]
    public async Task A_file_that_is_not_a_speech_model_gives_one_plain_problem_that_names_the_path()
    {
        string junk = Path.Combine(Path.GetTempPath(), $"voicedesk-not-a-model-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(junk, new byte[4096]);
        try
        {
            await using var listener = new Listener(junk);
            string? problem = await listener.WarmAsync();
            Heard heard = await listener.HearAsync(Tone(1, -20));

            Assert.Equal($"The speech model could not be loaded. The file may be damaged or not a speech model: {junk}", problem);
            Assert.Equal(new Heard("", "", heard.Seconds, problem), heard);
            Assert.Null(listener.Runtime);
        }
        finally
        {
            File.Delete(junk);
        }
    }

    /// <summary>
    /// Measures and prints. Run it alone, or the other tests keep the PC busy and the numbers are worse:
    /// dotnet test tests/VoiceDesk.Tests --filter "FullyQualifiedName~SpeechLiveTests.Timings"
    /// </summary>
    [ModelFact]
    [Trait("Category", "Speech")]
    public async Task Timings()
    {
        var clips = new[] { ("English", EnglishSentence), ("Russian", RussianSentence), ("English long", LongEnglish), ("Russian long", LongRussian) }
            .Select(clip => (Name: clip.Item1, Text: clip.Item2, Samples: Clip(clip.Item2)))
            .ToArray();
        Assert.All(clips.Take(2), clip => Assert.InRange(Length(clip.Samples), 2.5, 3.5));
        Assert.All(clips.Skip(2), clip => Assert.InRange(Length(clip.Samples), 9.0, 11.0));

        await using var listener = new Listener(ModelPath, graphicsCard: !OnProcessor);
        var watch = Stopwatch.StartNew();
        Assert.Null(await listener.WarmAsync());
        output.WriteLine($"model load: {watch.Elapsed.TotalSeconds:F2} s on the {listener.Runtime}, native part {RuntimeOptions.LoadedLibrary}");

        // The first clip of round 1 is the first use of the model in this listener. The processor is slow, so it gets fewer rounds.
        for (int round = 1; round <= (OnProcessor ? 2 : 3); round++)
        {
            foreach (var (name, text, samples) in clips)
            {
                Heard heard = await listener.HearAsync(samples);
                Print($"round {round}, {name}", samples, heard);
                Assert.Equal(Bare(text), Bare(heard.Text));
            }
        }
    }
}
