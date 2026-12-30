using System.Buffers.Binary;
using System.Diagnostics;
using NAudio.Wave;
using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

// The real player over a sound device that is only made up. Nothing here opens a loudspeaker.
public class LoudspeakerTests
{
    private sealed class FakeDevice : IWavePlayer
    {
        public WaveFormat? Format;
        public short[] Heard = [];
        public bool Stopped, Disposed, EndsAlone = true;
        public Exception? Breaks, EndsWith;
        public readonly ManualResetEventSlim Playing = new();
        public int OpenedOn = Environment.CurrentManagedThreadId;

        public void Init(IWaveProvider sound)
        {
            Format = sound.WaveFormat;
            var bytes = new byte[1 << 20];
            int count = sound.Read(bytes.AsSpan());
            Heard = Enumerable.Range(0, count / 2).Select(i => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2))).ToArray();
        }

        public void Play()
        {
            if (Breaks != null) throw Breaks;
            Playing.Set();
            if (EndsAlone) Task.Run(End);
        }

        public void End() => PlaybackStopped?.Invoke(this, new StoppedEventArgs(EndsWith));
        public void Stop() => Stopped = true;
        public void Pause() { }
        public void Dispose() => Disposed = true;
        public float Volume { get; set; }
        public PlaybackState PlaybackState => PlaybackState.Playing;
        public WaveFormat OutputWaveFormat => Format!;
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
    }

    private static readonly Clip Short = new([0f, 0.5f, -0.5f], 24000);

    [Fact]
    public void A_clip_is_played_as_16_bit_sound_at_its_own_rate_and_the_device_is_let_go()
    {
        var device = new FakeDevice();
        new Loudspeaker(() => device).Play(Short, CancellationToken.None);

        Assert.Equal((24000, 16, 1), (device.Format!.SampleRate, device.Format.BitsPerSample, device.Format.Channels));
        Assert.Equal(new short[] { 0, 16384, -16384 }, device.Heard);
        Assert.True(device.Disposed);
    }

    [Fact]
    public void Samples_that_are_too_loud_or_broken_do_not_turn_into_noise()
    {
        var device = new FakeDevice();
        new Loudspeaker(() => device).Play(
            new Clip([1f, 2f, -1f, -2f, float.NaN, float.PositiveInfinity], 24000), CancellationToken.None);
        Assert.Equal(new short[] { 32767, 32767, -32767, -32767, 0, 32767 }, device.Heard);
    }

    [Fact]
    public async Task Play_waits_for_the_end_of_the_sound()
    {
        var device = new FakeDevice { EndsAlone = false };
        Task play = Task.Run(() => new Loudspeaker(() => device).Play(Short, CancellationToken.None));
        Assert.True(device.Playing.Wait(5000));
        Assert.NotSame(play, await Task.WhenAny(play, Task.Delay(100)));
        device.End();
        await play.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_stop_silences_the_device_at_once()
    {
        var device = new FakeDevice { EndsAlone = false };
        using var stop = new CancellationTokenSource();
        Task play = Task.Run(() => new Loudspeaker(() => device).Play(Short, stop.Token));
        Assert.True(device.Playing.Wait(5000));

        var watch = Stopwatch.StartNew();
        stop.Cancel();
        await play.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.InRange(watch.ElapsedMilliseconds, 0, 100);
        Assert.True(device.Stopped && device.Disposed);
    }

    [Fact]
    public void Nothing_is_opened_for_an_empty_clip_or_after_a_stop()
    {
        var speaker = new Loudspeaker(() => throw new InvalidOperationException("opened"));
        speaker.Play(new Clip([], 24000), CancellationToken.None);
        speaker.Play(Short, new CancellationToken(true));
    }

    [Fact]
    public void A_device_that_cannot_play_gives_its_error_and_is_let_go()
    {
        var device = new FakeDevice { Breaks = new InvalidOperationException("no device") };
        Assert.Equal("no device", Assert.Throws<InvalidOperationException>(
            () => new Loudspeaker(() => device).Play(Short, CancellationToken.None)).Message);
        Assert.True(device.Disposed);
    }

    [Fact]
    public void An_error_in_the_middle_of_the_sound_is_not_swallowed()
    {
        var device = new FakeDevice { EndsWith = new IOException("pulled out") };
        Assert.Equal("pulled out", Assert.Throws<IOException>(
            () => new Loudspeaker(() => device).Play(Short, CancellationToken.None)).Message);
    }

    [Fact]
    public async Task A_device_that_never_says_it_ended_does_not_hold_the_voice_for_ever()
    {
        var device = new FakeDevice { EndsAlone = false };
        Task play = Task.Run(() => new Loudspeaker(() => device) { LateMs = 50 }.Play(Short, CancellationToken.None));
        await Assert.ThrowsAsync<TimeoutException>(() => play.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(device.Disposed);
    }

    [Fact]
    public void Making_the_player_opens_no_device_and_each_clip_opens_its_own_on_the_thread_that_plays()
    {
        var opened = new List<FakeDevice>();
        var speaker = new Loudspeaker(() =>
        {
            opened.Add(new FakeDevice());
            return opened[^1];
        });
        Assert.Empty(opened);
        speaker.Play(Short, CancellationToken.None);
        speaker.Play(Short, CancellationToken.None);
        Assert.Equal(2, opened.Count);
        Assert.All(opened, device => Assert.Equal(Environment.CurrentManagedThreadId, device.OpenedOn));
    }
}
