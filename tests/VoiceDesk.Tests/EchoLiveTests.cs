using System.Collections.Concurrent;
using NAudio.Wave;
using VoiceDesk.Speech;
using Xunit.Abstractions;

namespace VoiceDesk.Tests;

// How well a person who talks over the voice can be told from the voice itself.
public sealed class EchoLiveTests(ITestOutputHelper output)
{
    /// <summary>
    /// Plays one sentence of the natural voice through the loudspeaker while both ways to record listen, one after the
    /// other, and prints how much of it comes back. IT MAKES SOUND AND OPENS THE MICROPHONE, for about 20 seconds.
    /// Nobody should speak meanwhile. Nothing is stored.
    /// </summary>
    [Fact, Trait("Category", "Echo")]
    public async Task How_much_of_the_voice_comes_back_through_the_microphone()
    {
        Assert.True(Directory.Exists(SupertonicEngine.DefaultFolder), "The natural voice is not there: " + SupertonicEngine.DefaultFolder);
        Clip clip;
        using (var engine = new SupertonicEngine())
            clip = engine.Make("I opened your notes, wrote down the three points you asked for, and saved the page under a new name.", "en", CancellationToken.None);
        output.WriteLine(FormattableString.Invariant($"The sentence: {clip.Samples.Length / (double)clip.Rate:0.0} s, {Sound.Loudness(clip.Samples, clip.Rate):0.0} dB."));

        await Measure("plain (WaveIn)", Recorder.OpenDefault(), clip);

        using var speech = new SpeechMicrophone(output.WriteLine);
        await Measure("for speech (WASAPI)", speech, clip);

        // Without this the plain way would be measured twice and look like a result.
        Assert.True(speech.FellBack == null, "Only the plain way was measured. The stream for speech failed: " + speech.FellBack);
    }

    private async Task Measure(string name, IWaveIn microphone, Clip clip)
    {
        var packets = new ConcurrentQueue<(float[] Sound, OwnNow? Own)>();
        var own = new OwnSound(new Loudspeaker());
        using var ended = new ManualResetEventSlim();
        Exception? failure = null;
        microphone.WaveFormat = new WaveFormat(Sound.Rate, 16, 1);
        microphone.DataAvailable += (_, sound) => packets.Enqueue((Sound.ToFloats(sound.BufferSpan), own.Now()));
        microphone.RecordingStopped += (_, end) => { failure = end.Exception; ended.Set(); };
        string effects = "not asked";
        try
        {
            microphone.StartRecording();
            await Task.Delay(1500);
            await Task.Run(() => own.Play(clip, CancellationToken.None));
            if (microphone is SpeechMicrophone asked)
                effects = asked.Effects is { } all ? string.Join(", ", all) + $". Echo cancelling confirmed: {asked.EchoCancelled}" : "not told";
            await Task.Delay(700);
        }
        finally
        {
            microphone.StopRecording();
            ended.Wait(2000);
            microphone.Dispose();
        }
        Assert.True(failure == null, $"{name}: the microphone stopped: {failure?.Message}");

        // The first packets may be the microphone waking up.
        var before = packets.TakeWhile(one => one.Own == null).SelectMany(one => one.Sound).Skip(Sound.Rate / 2).ToArray();
        var during = packets.Where(one => one.Own != null).ToArray();
        float[] echo = during.SelectMany(one => one.Sound).ToArray();
        Assert.True(before.Length > Sound.Rate / 4 && echo.Length > Sound.Rate, $"{name}: too little sound came in to say anything.");

        var cutter = new SpeechCutter();
        bool started = false;
        cutter.Feed(before, (_, _) => { });
        cutter.Reset();
        var gate = new EchoGate();
        int opened = 0;
        foreach (var (sound, now) in during)
        {
            if (gate.Feed(sound, now!.Value, cutter.Room) != null) opened++;
        }
        double room = cutter.Room;
        // An echo canceller needs a moment to find its way, so the beginning says little about the rest.
        int early = Math.Min(2 * Sound.Rate, echo.Length / 2);
        cutter.Feed(echo, (what, _) => started |= what == Cut.Started);

        output.WriteLine("");
        output.WriteLine(name);
        output.WriteLine($"  effects: {effects}");
        output.WriteLine(FormattableString.Invariant($"  room {Sound.Level(before):0.0} dB, loudest while it speaks {Sound.Loudness(echo):0.0} dB, on average {Sound.Level(echo):0.0} dB"));
        output.WriteLine(FormattableString.Invariant($"  loudest in the first {early / (double)Sound.Rate:0.0} s {Sound.Loudness(echo.AsSpan(0, early)):0.0} dB, after that {Sound.Loudness(echo.AsSpan(early)):0.0} dB"));
        output.WriteLine($"  the cutter alone would have started: {(started ? "yes" : "no")} (room {room:0.0} dB)");
        output.WriteLine(FormattableString.Invariant($"  the gate opened {opened} times (0 is right), echo learned {gate.Left:0.0} dB against the loudspeaker"));
    }

    /// <summary>
    /// Short commands of the voices of Windows over the rest of an echo, all in memory: no microphone, no loudspeaker.
    /// The echo is the voice of another speaker, brought down, so this shows the rule and not the room.
    /// </summary>
    [Fact, Trait("Category", "Speech")]
    public void Short_commands_get_over_the_rest_of_an_echo()
    {
        float[] own = SpokenRoom.Clip(SpokenRoom.Zira, "I opened your notes, wrote down the three points you asked for, and saved the page under a new name");
        own = [.. own, .. new float[Sound.Rate / 2], .. own];
        double[] levels = own.Chunk(320).Select(slice => Sound.Level(slice)).ToArray();
        double least = 0;
        foreach (double left in new[] { -50.0, -40, -30 })
            foreach (double loudness in new[] { -46.0, -42, -38, -30 })
            {
                var row = new List<string>();
                int through = 0, all = 0;
                foreach (var (voice, text) in new[]
                {
                    (SpokenRoom.David, "stop"), (SpokenRoom.David, "wait"), (SpokenRoom.David, "open the calendar"),
                    (SpokenRoom.Irina, "стоп"), (SpokenRoom.Irina, "подожди"), (SpokenRoom.Irina, "открой календарь"),
                })
                {
                    float[] room = new SpokenRoom(voice, loudness, -66).Quiet(own.Length / (double)Sound.Rate).Samples[..own.Length];
                    float[] sound = room.Select((sample, i) => sample + own[i] * (float)Math.Pow(10, left / 20)).ToArray();
                    float[] words = SpokenRoom.At(voice, text, loudness);
                    int at = own.Length * 3 / 4;
                    for (int i = 0; i < words.Length && at + i < sound.Length; i++) sound[at + i] += words[i];

                    var gate = new EchoGate();
                    double? opened = null;
                    for (int i = 0; i + 160 <= sound.Length && opened == null; i += 160)
                    {
                        int now = i / 320;
                        double level = levels[Math.Max(0, now - 30)..(now + 1)].Max();
                        if (gate.Feed(sound.AsSpan(i, 160), new OwnNow(level, now > 30), -66) != null) opened = (i - at) / (double)Sound.Rate;
                    }
                    all++;
                    if (opened >= 0) through++;
                    Assert.True(opened is null or >= 0, "The echo alone opened it.");
                    row.Add(FormattableString.Invariant($"{text} {(opened == null ? "-" : $"{opened * 1000:0} ms")}"));
                }
                if (left == -50 && loudness == -38) least = through / (double)all;
                output.WriteLine($"echo {left}, person {loudness}: {through} of {all}: {string.Join(", ", row)}");
            }
        Assert.True(least >= 0.5, "Not even half of the commands got through a small echo.");
    }
}
