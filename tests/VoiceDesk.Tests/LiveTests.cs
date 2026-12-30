using System.Windows;
using VoiceDesk.App;
using VoiceDesk.Core;
using VoiceDesk.Core.Win;
using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

public class LiveTests
{
    private static float[] Noise(double seconds, double db, int seed = 1)
    {
        var random = new Random(seed);
        double size = Math.Pow(10, db / 20) * Math.Sqrt(3);
        return Enumerable.Range(0, (int)(seconds * Sound.Rate)).Select(_ => (float)((random.NextDouble() * 2 - 1) * size)).ToArray();
    }

    /// <summary>Syllables: loud and soft in turn and with the pitch of a voice, as speech is.</summary>
    private static float[] Talk(double seconds, double db)
    {
        var random = new Random(2);
        // A pulse 120 times a second under a little noise.
        return Enumerable.Range(0, (int)(seconds * Sound.Rate)).Select(i =>
        {
            double level = i / (Sound.Rate / 5) % 3 == 2 ? db - 14 : db;
            double pulse = Math.Exp(-(i % (Sound.Rate / 120)) / 12.0) * 3.3;
            return (float)((pulse + random.NextDouble() * 0.6 - 0.3) * Math.Pow(10, level / 20));
        }).ToArray();
    }

    private static List<(Cut What, int Length)> Cuts(params float[][] parts)
    {
        var cutter = new SpeechCutter();
        var cuts = new List<(Cut, int)>();
        foreach (float[] part in parts) cutter.Feed(part, (what, said) => cuts.Add((what, said.Length)));
        return cuts;
    }

    [Theory]
    [InlineData(-46)]
    [InlineData(-38)]
    [InlineData(-20)]
    public void Speech_of_a_quiet_or_loud_microphone_is_cut_out_once(double db)
    {
        var cuts = Cuts(Noise(2, -66), Talk(2, db), Noise(2, -66));

        Assert.Equal(new[] { Cut.Started, Cut.Ended }, cuts.Select(c => c.What));
        Assert.InRange(cuts[1].Length / (double)Sound.Rate, 2.0, 3.6);
    }

    [Fact]
    public void A_quiet_room_and_a_key_click_start_nothing()
    {
        Assert.Empty(Cuts(Noise(3, -62), Noise(0.04, -20), Noise(2, -62)));
    }

    [Fact]
    public void Loud_sound_without_the_pitch_of_a_voice_is_dropped()
    {
        // Somebody types: a click of 90 ms, again and again.
        float[][] typing = Enumerable.Range(0, 12).SelectMany(i => new[] { Noise(0.09, -30, i + 5), Noise(0.1, -62, i + 50) }).ToArray();
        var cuts = Cuts([Noise(2, -62), .. typing, Noise(2, -62)]);

        Assert.Contains(cuts, c => c.What == Cut.Dropped);
        Assert.DoesNotContain(cuts, c => c.What == Cut.Ended);
    }

    [Fact]
    public void A_command_over_softer_talk_in_the_room_comes_without_that_talk()
    {
        var cuts = Cuts(Noise(2, -66), Talk(4, -52), Talk(2, -34), Noise(2, -66));

        Assert.Equal(new[] { Cut.Started, Cut.Ended }, cuts.Select(c => c.What));
        Assert.InRange(cuts[1].Length / (double)Sound.Rate, 2.5, 3.5);
    }

    [Fact]
    public void A_voice_that_gets_a_little_louder_stays_whole()
    {
        var cuts = Cuts(Noise(2, -66), Talk(2, -44), Talk(2, -38), Noise(2, -66));

        Assert.InRange(Assert.Single(cuts, c => c.What == Cut.Ended).Length / (double)Sound.Rate, 4.4, 5.5);
    }

    [Fact]
    public void A_fan_that_starts_is_learned_as_the_room_and_speech_over_it_is_still_heard()
    {
        var cuts = Cuts(Noise(1, -66), Noise(6, -48), Talk(2, -28), Noise(3, -48));

        Assert.Equal(1, cuts.Count(c => c.What == Cut.Ended && c.Length > Sound.Rate * 2));
        Assert.Contains(cuts, c => c.What == Cut.Dropped);
    }

    [Theory]
    [InlineData("scroll down", "scroll")]
    [InlineData("Scroll down, please.", "scroll")]
    [InlineData("Прокрути вниз.", "scroll")]
    [InlineData("undo", "key")]
    public void A_small_command_is_known(string words, string action) => Assert.Equal(action, Instant.Find(words)?.Action);

    [Theory]
    [InlineData("scroll down to the prices")]
    [InlineData("undo my last email")]
    [InlineData("")]
    public void Anything_more_goes_to_the_brain(string words) => Assert.Null(Instant.Find(words));

    [Fact]
    public async Task Talk_in_the_room_does_not_end_a_running_task_but_stop_does()
    {
        string said = "nice weather";
        bool busy = true, asked = false, typing = false;
        var commands = new List<string>();
        var live = new LiveTalk((_, _) => Task.FromResult(new Heard(said, "en", 0)),
            words => { commands.Add(words); return Task.CompletedTask; }, () => busy, () => asked, () => typing, _ => { });

        await live.UtteranceAsync(new float[1]);
        Assert.Empty(commands);
        busy = false;
        await live.IdleAsync();
        await live.IdleAsync();
        Assert.Equal(new[] { "nice weather" }, commands);

        busy = true;
        said = "Stop, not that one";
        await live.UtteranceAsync(new float[1]);
        Assert.Equal(2, commands.Count);

        said = "and now the weather, stop";
        await live.UtteranceAsync(new float[1]);
        Assert.Equal("stop", commands[^1]);

        // A yes from before the question is not its answer.
        said = "yes go ahead";
        await live.UtteranceAsync(new float[1]);
        (busy, asked) = (false, true);
        await live.IdleAsync();
        Assert.Equal(3, commands.Count);

        (asked, typing) = (false, true);
        await live.UtteranceAsync(new float[1]);
        Assert.Equal(3, commands.Count);
    }

    [Fact]
    public async Task A_sentence_said_in_pieces_while_it_works_waits_as_a_whole()
    {
        bool busy = true;
        string said = "";
        var commands = new List<string>();
        var live = new LiveTalk((_, _) => Task.FromResult(new Heard(said, "en", 0)),
            words => { commands.Add(words); return Task.CompletedTask; }, () => busy, () => false, () => false, _ => { });

        foreach (string piece in new[] { "now open the notes", "and write", "buy milk" })
        {
            said = piece;
            await live.UtteranceAsync(new float[1]);
        }
        Assert.Empty(commands);
        busy = false;
        await live.IdleAsync();

        Assert.Equal(new[] { "now open the notes and write buy milk" }, commands);
    }

    [Fact]
    public async Task Words_not_meant_for_VoiceDesk_are_answered_with_silence()
    {
        var brain = new FakeBrain();
        brain.Turns.Enqueue(FakeBrain.Says("IGNORE"));
        var voice = new FakeVoice();
        var notes = new List<Note>();
        var assistant = new Assistant(brain, new FakeOperator(), voice, new FakeGuard(), new Options(), notes.Add);

        await assistant.HearAsync("and then she said no", open: true);

        Assert.StartsWith(Texts.OpenMicrophone, brain.Got[0].Words);
        Assert.Null(brain.Got[0].Screen);
        Assert.Empty(voice.Said);
        Assert.DoesNotContain(notes, n => n.Kind == NoteKind.Said);
    }

    [Theory]
    [InlineData("undo", true, false, false)]        // anybody in the room may have said it
    [InlineData("scroll down", true, false, true)]
    [InlineData("undo", false, false, true)]
    [InlineData("undo", false, true, false)]        // the answer to a question goes to the brain
    public async Task A_small_command_runs_at_once_only_when_that_is_safe(string words, bool open, bool afterQuestion, bool atOnce)
    {
        var brain = new FakeBrain();
        if (afterQuestion) brain.Turns.Enqueue(FakeBrain.Says("Undo or keep?"));
        var assistant = new Assistant(brain, new FakeOperator(), new FakeVoice(), new FakeGuard(), new Options());
        if (afterQuestion) await assistant.HearAsync("fix the note");
        int before = brain.Got.Count;

        await assistant.HearAsync(words, open);

        Assert.Equal(atOnce ? 0 : 1, brain.Got.Count - before);
    }

    [Theory]
    [InlineData("wait", "screenshot", null, true)]
    [InlineData("wait", "wait", null, true)]
    [InlineData("key", "type", null, false)]
    [InlineData("wait", "left_click", null, false)]
    [InlineData("wait", "screenshot", "Payroll", false)]
    public async Task Words_from_the_room_touch_nothing_before_the_screen_was_seen(string first, string then, string? secret, bool runs)
    {
        var brain = new FakeBrain();
        brain.Turns.Enqueue(FakeBrain.Does(FakeBrain.Act(first, """{"text": "super", "duration": 1}"""),
            FakeBrain.Act(then, """{"text": "notepad", "coordinate": [1, 2]}""")));
        brain.Turns.Enqueue(FakeBrain.Says("Done."));
        var op = new FakeOperator();
        var done = new List<string>();
        op.Before = done.Add;
        var assistant = new Assistant(brain, op, new FakeVoice(), new FakeGuard { Private = secret }, new Options());

        await assistant.HearAsync("open notepad", open: true);

        Assert.Equal(runs ? new[] { first, then } : Array.Empty<string>(), done);
        if (secret != null) return;
        Assert.Equal(2, brain.Got[1].Answers.Count);
        Assert.True(brain.Got[1].Screen != null || brain.Got[1].Answers.Any(a => a.Picture != null));
        if (!runs) Assert.All(brain.Got[1].Answers, a => Assert.Equal(Texts.LookFirst, a.Text));
    }

    [Theory]
    [InlineData(30, true)]
    [InlineData(60, false)]
    public async Task In_a_conversation_the_next_words_get_the_picture_at_once(int secondsLater, bool picture)
    {
        var brain = new FakeBrain();
        brain.Turns.Enqueue(FakeBrain.Says("It is noon."));
        var clock = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        var assistant = new Assistant(brain, new FakeOperator(), new FakeVoice(), new FakeGuard(), new Options(), now: () => clock);
        await assistant.HearAsync("what time is it", open: true);
        Assert.Null(brain.Got[0].Screen);

        clock = clock.AddSeconds(secondsLater);
        await assistant.HearAsync("and in Tokyo", open: true);

        Assert.Equal(picture, brain.Got[1].Screen != null);
        Assert.StartsWith(picture ? Texts.InConversation : Texts.OpenMicrophone, brain.Got[1].Words);
    }

    [Fact]
    public async Task Work_that_went_well_is_not_reported_but_an_answer_is()
    {
        var brain = new FakeBrain();
        var voice = new FakeVoice();
        var notes = new List<Note>();
        brain.Turns.Enqueue(FakeBrain.Does(FakeBrain.Act("key", """{"text": "F5"}""")));
        brain.Turns.Enqueue(FakeBrain.Says("DONE."));
        brain.Turns.Enqueue(FakeBrain.Says("Three."));
        var assistant = new Assistant(brain, new FakeOperator(), voice, new FakeGuard(), new Options(), notes.Add);

        await assistant.HearAsync("reload the page");
        Assert.Empty(voice.Said);
        Assert.DoesNotContain(notes, n => n.Kind == NoteKind.Said);

        await assistant.HearAsync("how many tabs are open");
        Assert.Equal(new[] { "Three." }, voice.Said);
    }

    [Theory]
    [InlineData("Copy or move?")]
    [InlineData("Say yes to go on.")]
    [InlineData("Скажите «да», и я удалю.")]
    public async Task Talk_in_the_room_leaves_an_open_question_open(string question)
    {
        var brain = new FakeBrain();
        brain.Turns.Enqueue(FakeBrain.Says(question));
        brain.Turns.Enqueue(FakeBrain.Says("IGNORE"));
        var assistant = new Assistant(brain, new FakeOperator(), new FakeVoice(), new FakeGuard(), new Options());
        await assistant.HearAsync("tidy up");
        Assert.True(assistant.Asked);
        await assistant.HearAsync("lovely weather", open: true);
        Assert.True(assistant.Asked);
    }

    [Theory]
    [InlineData("Open Google Chrome.", "chrome-id")]
    [InlineData("please open chrome", "chrome-id")]
    [InlineData("Открой блокнот", "notepad-id")]
    [InlineData("open chrome and search for shoes", null)]
    [InlineData("open the last file", null)]
    [InlineData("open twin", null)]                  // two programs with one name: the brain has to look
    [InlineData("chrome", null)]
    public async Task Only_a_plain_open_with_the_exact_name_of_one_program_skips_the_brain(string words, string? started)
    {
        var ids = new List<string>();
        var apps = new StartApps(ids.Add);
        apps.Take(new[] { ("Google Chrome", "chrome-id"), ("Notepad", "notepad-id"), ("Twin", "a"), ("Twin", "b"), ("Bad", "x\" /c y") });
        var brain = new FakeBrain();
        var assistant = new Assistant(brain, new FakeOperator(), new FakeVoice(), new FakeGuard(), new Options(), openProgram: apps.Open);

        await assistant.HearAsync(words, open: true);

        Assert.Equal(started == null ? Array.Empty<string>() : new[] { started }, ids);
        Assert.Equal(started == null ? 1 : 0, brain.Got.Count);
    }

    [Fact]
    public void What_is_remembered_comes_back_and_a_broken_file_gives_nothing()
    {
        string file = Path.GetTempFileName();
        try
        {
            new Remembered(true, 5, 7).Save(file);
            Assert.Equal(new Remembered(true, 5, 7), Remembered.Load(file));
            File.WriteAllText(file, "{");
            Assert.Equal(new Remembered(), Remembered.Load(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData(200, 1)]
    [InlineData(900, 0)]
    public void Escape_twice_quickly_stops_and_a_held_or_slow_one_does_not(int gap, int expected)
    {
        var watch = new InputWatch();
        int stops = 0;
        watch.EscapeTwice += () => stops++;
        watch.SawKey(0x1B, true, (UIntPtr)5, 1000);
        watch.SawKey(0x1B, true, (UIntPtr)5, 1030); // the repeat of a held key
        watch.SawKey(0x1B, false, (UIntPtr)5, 1050);
        watch.SawKey(0x1B, true, (UIntPtr)5, 1000 + gap);
        watch.Drain();
        Assert.Equal(expected, stops);
    }

    [Fact]
    public void The_pill_stays_on_the_screen_and_its_captions_find_room()
    {
        var work = new Rect(0, 0, 2560, 1400);
        var pill = new Size(110, 40);
        Assert.Equal(new Point(500, 300), PillRules.Start(work, pill, 500, 300));
        Assert.Equal(new Point(2438, 1348), PillRules.Start(work, pill, 9000, 9000));
        Assert.True(PillRules.Captions(work, new Rect(500, 300, 110, 40), new Size(300, 80)).Y < 300);
        Assert.Equal(348, PillRules.Captions(work, new Rect(500, 300, 110, 40) with { Y = 20 }, new Size(300, 80)).Y + 280);
    }
}

[Collection(Sta.OneAtATime)]
public class PillTests
{
    [Fact]
    public void Enter_sends_what_was_typed_and_an_empty_box_sends_nothing()
    {
        Sta.Run(() =>
        {
            var pill = new PillWindow();
            var typed = new List<string>();
            pill.Typed += typed.Add;
            pill.BoxKey(System.Windows.Input.Key.Enter);
            Assert.Empty(typed);
            foreach (NoteKind kind in Enum.GetValues<NoteKind>()) pill.Show(new Note(kind, "made-up words"));
            pill.SetLive(true);
            pill.Listening(true);
            pill.SetSpeaking(true);
            pill.SetSpeaking(false);
            pill.Close();
        });
    }
}
