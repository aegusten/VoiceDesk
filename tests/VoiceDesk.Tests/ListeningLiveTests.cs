using System.Diagnostics;
using VoiceDesk.Speech;
using Xunit.Abstractions;

namespace VoiceDesk.Tests;

/// <summary>
/// Listens to a whole stream with somebody in a room, as the open microphone gives it, and counts what
/// goes wrong with each command. The voices of Windows speak into memory: no microphone, no loudspeaker.
/// </summary>
public sealed class ListeningLiveTests(ITestOutputHelper output, SpeechLiveTests.Ears ears) : IClassFixture<SpeechLiveTests.Ears>
{
    private static readonly double[] Loudness = [-46, -42, -38], Rooms = [-70, -62, -55]; // dB
    private static readonly string[] Voices = [SpokenRoom.Zira, SpokenRoom.David, SpokenRoom.Irina];

    private static readonly string[] English =
        ["stop", "scroll down", "open notepad and write hello", "open the browser | and go to the last page", "undo", "close this window", "open the calendar"];
    private static readonly string[] Russian =
        ["да", "стоп", "открой блокнот и напиши привет", "открой браузер | и найди погоду на завтра", "отмена", "закрой это окно", "открой календарь"];

    private static string[] Lines(string voice) => voice == SpokenRoom.Irina ? Russian : English;

    private static SpokenRoom Stream(string voice, double loudness, double room, double pause = 0.5)
    {
        var made = new SpokenRoom(voice, loudness, room);
        string[] lines = Lines(voice);
        for (int i = 0; i < lines.Length; i++)
            made.Say(lines[i], pause).Quiet(i == lines.Length - 2 ? 1.2 : 3);
        return made;
    }

    private sealed class Tally
    {
        public int Commands, Right, Missed, Split, Glued, Head, Tail, False, Dropped;
        public readonly List<double> Delays = new();
        public readonly List<string> Wrong = new();

        public void Add(Tally t)
        {
            Commands += t.Commands; Right += t.Right; Missed += t.Missed; Split += t.Split; Glued += t.Glued;
            Head += t.Head; Tail += t.Tail; False += t.False; Dropped += t.Dropped;
            Delays.AddRange(t.Delays); Wrong.AddRange(t.Wrong);
        }

        public const string Names = "| | commands | right | missed | split | glued | head lost | tail lost | extra | dropped | delay median | delay most |";

        public string Row(string name)
        {
            Delays.Sort();
            return $"| {name} | {Commands} | {Right} | {Missed} | {Split} | {Glued} | {Head} | {Tail} | {False} | {Dropped} | "
                + (Delays.Count == 0 ? "- | - |" : $"{Delays[Delays.Count / 2]:F0} | {Delays[^1]:F0} |");
        }
    }

    private static string Bare(string text) =>
        string.Join(' ', new string(text.ToLowerInvariant().Replace('ё', 'е').Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)).Replace("note pad", "notepad");

    private async Task<Tally> Measure(string name, SpokenRoom stream, SpeechCutter cutter, bool hear)
    {
        var tally = new Tally();
        List<Piece> pieces = stream.Through(cutter, out tally.Dropped);
        string[] texts = new string[pieces.Count];
        for (int i = 0; i < texts.Length; i++)
            texts[i] = hear ? (await ears.Listener.HearAsync(pieces[i].Samples, spoken: true)).Text : "";
        double Ms(int samples) => samples * 1000.0 / Sound.Rate;

        foreach (Spoken spoken in stream.Commands)
        {
            tally.Commands++;
            int[] mine = Enumerable.Range(0, pieces.Count).Where(i => pieces[i].Start < spoken.End && pieces[i].End > spoken.Start).ToArray();
            string text = string.Join(" / ", mine.Select(i => texts[i]));
            string fault = "";
            if (mine.Length == 0) { tally.Missed++; fault += " missed"; }
            else
            {
                if (mine.Length > 1) { tally.Split++; fault += " split"; }
                if (mine.Any(i => stream.Commands.Count(c => pieces[i].Start < c.End && pieces[i].End > c.Start) > 1)) { tally.Glued++; fault += " glued"; }
                if (pieces[mine[0]].Start > spoken.Start) { tally.Head++; fault += $" head-{Ms(pieces[mine[0]].Start - spoken.Start):F0}ms"; }
                if (pieces[mine[^1]].End < spoken.End) { tally.Tail++; fault += $" tail-{Ms(spoken.End - pieces[mine[^1]].End):F0}ms"; }
                tally.Delays.Add(Ms(pieces[mine[^1]].Arrived - spoken.End));
            }
            if (hear && mine.Length == 1 && Bare(text) == Bare(spoken.Text)) tally.Right++;
            else if (hear) fault += $" heard \"{text}\"";
            if (fault.Length > 0) tally.Wrong.Add($"{name}: \"{spoken.Text}\"{fault}");
        }
        for (int i = 0; i < pieces.Count; i++)
        {
            if (stream.Commands.Any(c => pieces[i].Start < c.End && pieces[i].End > c.Start)) continue;
            tally.False++;
            tally.Wrong.Add($"{name}: extra at {Ms(pieces[i].Start) / 1000:F1}-{Ms(pieces[i].End) / 1000:F1} s \"{texts[i]}\"");
        }
        return tally;
    }

    [Fact, Trait("Category", "Speech")]
    public async Task A_pause_of_half_a_second_does_not_split_a_command()
    {
        double[] pauses = [.3, .4, .5, .55, .6, .65, .7, .8];
        output.WriteLine($"splits of 36 by pause: {string.Join(' ', pauses)} | delay median, most in ms");
        foreach (int end in new[] { 40, 38, 35, 33, 32, 30, 25 })
        {
            var all = new Tally();
            var splits = new List<int>();
            foreach (double pause in pauses)
            {
                var one = new Tally();
                foreach (string voice in Voices)
                    foreach (double loudness in Loudness)
                        foreach (double room in Rooms.Where(IsUsual))
                        {
                            string[] lines = Lines(voice);
                            string second = lines[2].Replace(" and ", " | and ").Replace(" и ", " | и ");
                            var stream = new SpokenRoom(voice, loudness, room).Say(lines[3], pause).Quiet(3).Say(second, pause).Quiet(3);
                            one.Add(await Measure("", stream, new SpeechCutter { EndSlices = end }, false));
                        }
                Assert.Equal(36, one.Commands);
                splits.Add(one.Split);
                all.Add(one);
            }
            all.Delays.Sort();
            output.WriteLine($"end after {end * 20}: {string.Join(' ', splits)} | {all.Delays[all.Delays.Count / 2]:F0}, {all.Delays[^1]:F0}");
            if (end == new SpeechCutter().EndSlices) Assert.All(splits.Take(3), split => Assert.Equal(0, split));
        }
    }

    /// <summary>A room as measured on the real microphone, or a more quiet one. The loud room is only shown: a command of -46 dB is hardly above it.</summary>
    private static bool IsUsual(double room) => room < -60;

    [ModelTheory, Trait("Category", "Speech")]
    [InlineData(-46)]
    [InlineData(-42)]
    [InlineData(-38)]
    public async Task Commands_in_a_quiet_room_come_out_whole_and_one_by_one(double loudness)
    {
        var usual = new Tally();
        var wrong = new List<string>();
        output.WriteLine(Tally.Names);
        foreach (double room in Rooms)
        {
            var cell = new Tally();
            foreach (string voice in Voices)
                cell.Add(await Measure($"{voice[10..15]} {loudness}/{room}", Stream(voice, loudness, room), new SpeechCutter(), true));
            output.WriteLine(cell.Row($"{loudness} over {room}"));
            wrong.AddRange(cell.Wrong);
            if (IsUsual(room)) usual.Add(cell);
        }
        foreach (string line in wrong) output.WriteLine(line);

        Assert.Equal(42, usual.Commands);
        Assert.Equal((0, 0, 0, 0, 0, 0), (usual.Missed, usual.Split, usual.Glued, usual.Head, usual.Tail, usual.False));
        // The Russian voice of Windows says "стоп" 20 dB softer than a sentence, so that one may come out wrong.
        Assert.InRange(usual.Right, 41, 42);
        Assert.True(usual.Delays.Max() <= 750, $"An utterance ended {usual.Delays.Max():F0} ms after its last sound.");
    }

    private static IEnumerable<(string, SpokenRoom)> Nuisances(double loudness)
    {
        foreach (string voice in Voices)
        {
            string[] l = Lines(voice);
            string n = voice[10..15] + " " + loudness;
            yield return ($"typing alone {n}", new SpokenRoom(voice, loudness, -62).Quiet(8).Typing(4, 11));
            yield return ($"typing around {n}", new SpokenRoom(voice, loudness, -62).Quiet(3).Say(l[2]).Quiet(6).Say(l[0]).Quiet(3).Typing(4, 6.5).Typing(12, 14));
            var on = new SpokenRoom(voice, loudness, -62).Say(l[2]);
            double t = on.Seconds;
            yield return ($"typing on after {n}", on.Quiet(5).Typing(t + 0.3, t + 4));
            yield return ($"fan {n}", new SpokenRoom(voice, loudness, -66).Quiet(8).Say(l[2]).Quiet(3).Say(l[1]).Quiet(3).Fan(4, loudness - 12));
            yield return ($"restless room {n}", new SpokenRoom(voice, loudness, -62).Restless(20, 3));
            string other = voice == SpokenRoom.David ? SpokenRoom.Zira : SpokenRoom.David;
            var back = new SpokenRoom(voice, loudness, -66).Say(l[2]).Quiet(4).Say(l[1]).Quiet(4).Say(l[5]).Quiet(3);
            yield return ($"talk behind {n}", back.Behind(other, "and then she told me that the train was late again so we had to wait for an hour", loudness - 16, 2, back.Seconds - 1));
        }
    }

    [ModelTheory, Trait("Category", "Speech")]
    [InlineData(-46)]
    [InlineData(-42)]
    [InlineData(-38)]
    public async Task Typing_a_fan_and_steps_are_no_commands_and_hide_none(double loudness)
    {
        var all = new Tally();
        var noise = new Tally();
        output.WriteLine(Tally.Names);
        foreach (var (name, stream) in Nuisances(loudness))
        {
            var one = await Measure(name, stream, new SpeechCutter(), true);
            output.WriteLine(one.Row(name));
            all.Add(one);
            // Talk behind the person is only shown: words are words, and the brain has to tell whom they are for.
            if (!name.StartsWith("talk")) noise.Add(one);
        }
        output.WriteLine(all.Row("all"));
        foreach (string line in all.Wrong) output.WriteLine(line);

        Assert.Equal((0, 0, 0), (noise.Split, noise.Glued, noise.False));
        // The soft Russian "стоп" again, under a fan.
        Assert.InRange(noise.Missed, 0, 1);
        Assert.True(noise.Dropped > 0, "No noise got as far as the check for a voice, so this proves nothing.");
    }

    [ModelTheory, Trait("Category", "Speech")]
    [InlineData(SpokenRoom.Zira)]
    [InlineData(SpokenRoom.Irina)]
    public async Task The_early_text_is_the_same_text_and_comes_sooner(string voice)
    {
        await ears.Listener.WarmAsync();
        var stream = Stream(voice, -42, -62);
        float[] all = stream.Samples;
        int begun = 0;
        var early = new EarlyHearing((samples, stop) =>
        {
            Interlocked.Increment(ref begun);
            return ears.Listener.HearAsync(samples, stop, spoken: true);
        });
        var microphone = new EarlyHearingTests.Microphone();
        using var ear = new LiveEar(() => microphone, early);
        var watch = new Stopwatch();
        var hearing = new List<(float[] Said, double Ended, Task<(string Text, double At)> Text)>();
        ear.Utterance += said => hearing.Add((said, watch.Elapsed.TotalMilliseconds, Hear(said)));
        async Task<(string, double)> Hear(float[] said) => ((await early.HearAsync(said, default)).Text, watch.Elapsed.TotalMilliseconds);
        Assert.True(ear.Start());

        // At the pace of a real microphone, or the wait for the model would not be the real one.
        const int piece = Sound.Rate / 20;
        watch.Start();
        for (int at = 0; at < all.Length; at += piece)
        {
            int wait = (int)(Math.Min(all.Length, at + piece) * 1000.0 / Sound.Rate - watch.Elapsed.TotalMilliseconds);
            if (wait > 0) await Task.Delay(wait);
            microphone.Hear(all.AsSpan(at, Math.Min(piece, all.Length - at)).ToArray());
        }
        await Task.WhenAll(hearing.Select(h => h.Text));

        var before = new List<double>();
        var after = new List<double>();
        Assert.Equal(stream.Commands.Count, hearing.Count);
        for (int i = 0; i < hearing.Count; i++)
        {
            var (text, at) = await hearing[i].Text;
            var alone = Stopwatch.StartNew();
            string plain = (await ears.Listener.HearAsync(hearing[i].Said, spoken: true)).Text;
            double last = stream.Commands[i].End * 1000.0 / Sound.Rate;
            before.Add(hearing[i].Ended - last + alone.Elapsed.TotalMilliseconds);
            after.Add(at - last);
            output.WriteLine($"last sound to text {before[^1]:F0} -> {after[^1]:F0} ms, model {alone.Elapsed.TotalMilliseconds:F0} ms: \"{plain}\" -> \"{text}\"");
            if (Bare(stream.Commands[i].Text) != "стоп") Assert.Equal(Bare(plain), Bare(text));
        }
        output.WriteLine($"mean {before.Average():F0} -> {after.Average():F0} ms, texts begun {begun} for {hearing.Count} utterances");
        Assert.True(begun > hearing.Count, "No text was thrown away, so the pause inside a command was not tried.");
        Assert.True(after.Average() < before.Average() - 150);
    }

    [ModelFact, Trait("Category", "Speech")]
    public async Task A_text_that_was_thrown_away_hardly_holds_up_the_next_one()
    {
        await ears.Listener.WarmAsync();
        float[] clip = [.. new float[8000], .. SpokenRoom.At(SpokenRoom.Zira, "open notepad and write hello", -42), .. new float[8000]];
        async Task<double> Time()
        {
            var watch = Stopwatch.StartNew();
            await ears.Listener.HearAsync(clip, spoken: true);
            return watch.Elapsed.TotalMilliseconds;
        }
        await Time();
        // One of each in turn, and the middle of them: other programs use the graphics card too.
        const int rounds = 8;
        int[] gaps = [-1, 0, 100, 260];
        var times = gaps.ToDictionary(gap => gap, _ => new List<double>());
        for (int round = 0; round < rounds; round++)
            foreach (int gap in gaps)
            {
                if (gap >= 0)
                {
                    using var stop = new CancellationTokenSource();
                    Task thrown = ears.Listener.HearAsync(clip, stop.Token, spoken: true);
                    await Task.Delay(40 + round * 50);
                    stop.Cancel();
                    await thrown.ContinueWith(_ => { });
                    await Task.Delay(gap);
                }
                times[gap].Add(await Time());
            }
        double Middle(int gap) => times[gap].Order().ElementAt(rounds / 2);
        foreach (int gap in gaps)
            output.WriteLine($"{(gap < 0 ? "alone" : $"{gap} ms after a stopped one")}: {Middle(gap):F0} ms, most {times[gap].Max():F0} ms");
        // A text is stopped by speech, and the next one starts at least 260 ms of quiet later.
        Assert.True(Middle(260) < Middle(-1) + 100);
    }
}

/// <summary>As <see cref="ModelFactAttribute"/>, for a test with several cases.</summary>
public sealed class ModelTheoryAttribute : TheoryAttribute
{
    public ModelTheoryAttribute()
    {
        if (!File.Exists(SpeechLiveTests.ModelPath))
            Skip = $"The speech model file is not there yet: {SpeechLiveTests.ModelPath}";
    }
}
