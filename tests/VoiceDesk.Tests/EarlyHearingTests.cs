using NAudio.Wave;
using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

public class EarlyHearingTests
{
    /// <summary>A speech model that answers when the test says so, and remembers what it was asked and what was stopped.</summary>
    private sealed class Model
    {
        public readonly List<(float[] Samples, TaskCompletionSource<Heard> Answer, CancellationToken Stop)> Asked = new();

        public Task<Heard> HearAsync(float[] samples, CancellationToken stop)
        {
            var answer = new TaskCompletionSource<Heard>(TaskCreationOptions.RunContinuationsAsynchronously);
            stop.Register(() => answer.TrySetCanceled(stop));
            lock (Asked) Asked.Add((samples, answer, stop));
            return answer.Task;
        }
    }

    /// <summary>A microphone made of nothing. The test hands it the sound it is to have heard.</summary>
    internal sealed class Microphone : IWaveIn
    {
        public WaveFormat WaveFormat { get; set; } = new(44100, 16, 2);
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;
        public void StartRecording() { }
        public void StopRecording() => RecordingStopped?.Invoke(this, new StoppedEventArgs(null));
        public void Dispose() { }

        /// <summary>Hands over sound in pieces of 50 ms.</summary>
        public void Hear(float[] samples)
        {
            foreach (float[] piece in samples.Chunk(Sound.Rate / 20))
            {
                byte[] pcm = piece.SelectMany(s => BitConverter.GetBytes((short)(s * 32767))).ToArray();
                DataAvailable?.Invoke(this, new WaveInEventArgs(pcm, pcm.Length));
            }
        }
    }

    private static float[] Quiet(double seconds) => new float[(int)(seconds * Sound.Rate)];

    /// <summary>A buzz 125 times a second: loud, and with a pitch as a voice has.</summary>
    private static float[] Voice(double seconds) =>
        Enumerable.Range(0, (int)(seconds * Sound.Rate)).Select(i => i % 128 < 20 ? 0.1f : -0.01f).ToArray();

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    private readonly Model _model = new();
    private readonly EarlyHearing _early;
    private readonly Microphone _microphone = new();
    private readonly LiveEar _ear;
    private readonly List<float[]> _said = new();

    public EarlyHearingTests()
    {
        _early = new EarlyHearing(_model.HearAsync);
        _ear = new LiveEar(() => _microphone, _early);
        _ear.Utterance += _said.Add;
        Assert.True(_ear.Start());
        _microphone.Hear(Quiet(1));
    }

    [Fact]
    public async Task A_short_quiet_starts_the_text_and_the_end_of_the_utterance_uses_it()
    {
        _microphone.Hear([.. Voice(0.6), .. Quiet(0.2)]);
        Assert.Empty(_model.Asked);
        _microphone.Hear(Quiet(0.15));
        var run = Assert.Single(_model.Asked);
        Assert.Empty(_said);

        _microphone.Hear(Quiet(0.5));
        Task<Heard> hearing = _early.HearAsync(Assert.Single(_said), CancellationToken.None);
        run.Answer.SetResult(new Heard("stop", "en", 0.3));

        Assert.Equal("stop", (await hearing.WaitAsync(Limit)).Text);
        Assert.Single(_model.Asked);
        Assert.InRange(run.Samples.Length, 0.8 * Sound.Rate, _said[0].Length - 0.35 * Sound.Rate);
    }

    [Fact]
    public async Task Speech_that_goes_on_throws_the_text_away_and_the_next_quiet_starts_a_new_one()
    {
        _microphone.Hear([.. Voice(0.6), .. Quiet(0.4), .. Voice(0.6)]);
        Assert.True(Assert.Single(_model.Asked).Stop.IsCancellationRequested);

        _microphone.Hear(Quiet(1));
        Assert.Equal(2, _model.Asked.Count);
        Task<Heard> hearing = _early.HearAsync(Assert.Single(_said), CancellationToken.None);
        _model.Asked[1].Answer.SetResult(new Heard("all of it", "en", 0.3));

        Assert.Equal("all of it", (await hearing.WaitAsync(Limit)).Text);
        Assert.True(_model.Asked[1].Samples.Length > 1.5 * Sound.Rate);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("hold")]
    [InlineData("forget")]
    [InlineData("off")]
    public void What_ends_the_listening_ends_the_early_text(string what)
    {
        _microphone.Hear([.. Voice(0.6), .. Quiet(0.4)]);
        Assert.False(Assert.Single(_model.Asked).Stop.IsCancellationRequested);

        if (what == "stop") _ear.Stop();
        if (what == "hold") _ear.Hold("talk key", true);
        if (what == "forget") _ear.Forget();
        if (what == "off") _microphone.StopRecording();

        Assert.True(_model.Asked[0].Stop.IsCancellationRequested);
        Assert.Empty(_said);
    }

    [Fact]
    public async Task Forget_also_ends_an_utterance_that_was_handed_over_and_it_is_not_heard_again()
    {
        _microphone.Hear([.. Voice(0.6), .. Quiet(1)]);
        _ear.Forget();

        Heard heard = await _early.HearAsync(Assert.Single(_said), CancellationToken.None).WaitAsync(Limit);

        Assert.Equal("", heard.Text);
        Assert.Null(heard.Problem);
        Assert.Single(_model.Asked);
    }

    [Fact]
    public async Task Forget_also_drops_a_text_that_was_finished_before_anybody_asked_for_it()
    {
        var early = new EarlyHearing((_, _) => Task.FromResult(new Heard("delete it", "en", 0)));
        float[] whole = new float[10];
        early.Begin(whole);
        early.End(whole);
        early.Forget();

        Assert.Equal("", (await early.HearAsync(whole, CancellationToken.None)).Text);
    }

    [Fact]
    public void A_hold_leaves_an_utterance_alone_that_was_handed_over()
    {
        _microphone.Hear([.. Voice(0.6), .. Quiet(1)]);
        _ear.Hold("speaking", true);
        Assert.False(Assert.Single(_model.Asked).Stop.IsCancellationRequested);
    }

    [Fact]
    public async Task The_stop_of_the_caller_ends_the_early_text()
    {
        _microphone.Hear([.. Voice(0.6), .. Quiet(1)]);
        using var stop = new CancellationTokenSource();
        Task<Heard> hearing = _early.HearAsync(_said[0], stop.Token);
        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hearing);
        Assert.True(_model.Asked[0].Stop.IsCancellationRequested);
    }

    [Fact]
    public async Task Sound_without_an_early_text_is_heard_as_always()
    {
        float[] other = Voice(1);
        Task<Heard> hearing = _early.HearAsync(other, CancellationToken.None);
        Assert.Same(other, Assert.Single(_model.Asked).Samples);
        _model.Asked[0].Answer.SetResult(new Heard("undo", "en", 0.3));
        Assert.Equal("undo", (await hearing.WaitAsync(Limit)).Text);
    }

    [Fact]
    public void Noise_without_a_voice_is_not_given_to_the_model()
    {
        var random = new Random(1);
        float[] hiss = Enumerable.Range(0, Sound.Rate).Select(_ => (float)(random.NextDouble() * 0.2 - 0.1)).ToArray();
        _microphone.Hear([.. hiss, .. Quiet(1)]);
        Assert.Empty(_model.Asked);
    }
}
