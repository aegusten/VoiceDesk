using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NAudio.Wave;
using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

// The microphone that asks Windows for echo cancelling, over a stream that is only made up. No microphone is opened.
public class SpeechMicrophoneTests : IDisposable
{
    private sealed class FakeStream : ICaptureStream
    {
        public readonly ConcurrentQueue<byte[]> Packets = new();
        public readonly AutoResetEvent Tick = new(false);
        public readonly ConcurrentBag<int> Threads = new();
        public volatile IReadOnlyList<AudioEffect>? Listed = [new(AudioEffect.EchoCancelling, true)];
        public volatile Exception? StartBreaks, ReadBreaks, EffectsBreak;
        public volatile bool Started, Stopped, Disposed;

        public WaitHandle Ready => Tick;
        public IReadOnlyList<AudioEffect>? Effects() => EffectsBreak != null ? throw EffectsBreak : Listed;

        public void Start()
        {
            Threads.Add(Environment.CurrentManagedThreadId);
            if (StartBreaks != null) throw StartBreaks;
            Started = true;
        }

        public byte[]? Read()
        {
            Threads.Add(Environment.CurrentManagedThreadId);
            if (ReadBreaks != null) throw ReadBreaks;
            return Packets.TryDequeue(out byte[]? packet) ? packet : null;
        }

        public void Dispose()
        {
            Threads.Add(Environment.CurrentManagedThreadId);
            Stopped = Disposed = true;
        }

        public void Hear(params byte[][] packets)
        {
            foreach (byte[] packet in packets) Packets.Enqueue(packet);
            Tick.Set();
        }
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    private readonly FakeStream _stream = new();
    private readonly EarlyHearingTests.Microphone _old = new();
    private readonly ConcurrentQueue<string> _told = new();
    private readonly BlockingCollection<byte[]> _heard = new();
    private readonly BlockingCollection<StoppedEventArgs> _ended = new();
    private readonly ConcurrentQueue<object?> _senders = new();
    private Func<WaveFormat, ICaptureStream> _open;
    private readonly SpeechMicrophone _microphone;
    private int _oldOpened;

    public SpeechMicrophoneTests()
    {
        _open = _ => _stream;
        _microphone = new SpeechMicrophone(format => _open(format), () => { _oldOpened++; return _old; }, _told.Enqueue)
        {
            WaveFormat = new WaveFormat(Sound.Rate, 16, 1),
        };
        _microphone.DataAvailable += (sender, sound) => { _senders.Enqueue(sender); _heard.Add(sound.BufferSpan.ToArray()); };
        _microphone.RecordingStopped += (sender, end) => { _senders.Enqueue(sender); _ended.Add(end); };
    }

    public void Dispose() => _microphone.Dispose();

    private T Next<T>(BlockingCollection<T> from) =>
        from.TryTake(out T? one, Limit) ? one : throw new TimeoutException("It never came.");

    [Fact]
    public void The_sound_of_the_stream_is_handed_on_in_its_order_and_from_this_microphone()
    {
        _microphone.StartRecording();
        _stream.Hear([1, 2], [3, 4]);
        Assert.Equal(new byte[] { 1, 2 }, Next(_heard));
        Assert.Equal(new byte[] { 3, 4 }, Next(_heard));
        _stream.Hear([5, 6]);
        Assert.Equal(new byte[] { 5, 6 }, Next(_heard));
        Assert.All(_senders, sender => Assert.Same(_microphone, sender));
        Assert.Equal(0, _oldOpened);
    }

    [Fact]
    public void The_stream_is_asked_for_the_format_that_was_set()
    {
        WaveFormat? asked = null;
        _open = format => { asked = format; return _stream; };
        _microphone.StartRecording();
        Assert.Equal((16000, 16, 1), (asked!.SampleRate, asked.BitsPerSample, asked.Channels));
    }

    [Fact]
    public void Stop_ends_it_once_and_the_stream_is_used_and_let_go_on_one_thread()
    {
        _microphone.StartRecording();
        _stream.Hear([1, 2]);
        Next(_heard);
        _microphone.StopRecording();
        Assert.Null(Next(_ended).Exception);
        _microphone.StopRecording();
        _microphone.Dispose();
        Assert.True(_stream.Disposed);
        Assert.Empty(_ended);
        Assert.Single(_stream.Threads.Distinct());
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, _stream.Threads);
    }

    [Fact]
    public void Echo_cancelling_counts_when_Windows_says_that_it_is_on()
    {
        Assert.False(_microphone.EchoCancelled);
        _stream.Listed = [new(AudioEffect.NoiseSuppression, true), new(AudioEffect.EchoCancelling, true)];
        _microphone.StartRecording();
        Assert.True(_microphone.EchoCancelled);
        Assert.Equal(2, _microphone.Effects!.Count);
        string told = Assert.Single(_told);
        Assert.Contains("echo cancelling on", told);
        Assert.Contains("noise suppression on", told);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("missing")]
    [InlineData("nobody to ask")]
    [InlineData("asking fails")]
    public void Without_a_clear_yes_from_Windows_there_is_no_echo_cancelling_but_there_is_sound(string how)
    {
        if (how == "off") _stream.Listed = [new(AudioEffect.EchoCancelling, false)];
        if (how == "missing") _stream.Listed = [new(AudioEffect.GainControl, true)];
        if (how == "nobody to ask") _stream.Listed = null;
        if (how == "asking fails") _stream.EffectsBreak = new COMException("no");
        _microphone.StartRecording();
        Assert.False(_microphone.EchoCancelled);
        _stream.Hear([1, 2]);
        Next(_heard);
        Assert.Equal(0, _oldOpened);
    }

    [Fact]
    public void Echo_cancelling_that_is_turned_off_later_no_longer_counts()
    {
        _microphone.EffectsEvery = 1;
        _microphone.StartRecording();
        Assert.True(_microphone.EchoCancelled);
        _stream.Listed = [new(AudioEffect.EchoCancelling, false)];
        _stream.Hear([1, 2]);
        Next(_heard);
        Assert.True(SpinWait.SpinUntil(() => !_microphone.EchoCancelled, Limit));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_the_stream_cannot_be_opened_the_old_way_is_used_and_the_reason_is_told(bool atOpen)
    {
        var problem = new COMException("the driver said no", unchecked((int)0x88890008));
        if (atOpen) _open = _ => throw problem;
        else _stream.StartBreaks = problem;

        _microphone.StartRecording();

        Assert.Equal(1, _oldOpened);
        Assert.Equal((16000, 16, 1), (_old.WaveFormat.SampleRate, _old.WaveFormat.BitsPerSample, _old.WaveFormat.Channels));
        Assert.False(_microphone.EchoCancelled);
        Assert.Contains("the driver said no", _microphone.FellBack);
        Assert.Contains("the driver said no", Assert.Single(_told));
        Assert.Equal(!atOpen, _stream.Disposed);

        _old.Hear(new float[Sound.Rate / 20]);
        Assert.Equal(Sound.Rate / 10, Next(_heard).Length);
        _microphone.StopRecording();
        Assert.Null(Next(_ended).Exception);
        Assert.All(_senders, sender => Assert.Same(_microphone, sender));
    }

    [Fact]
    public void A_stream_that_does_not_open_in_time_is_given_up_and_let_go_when_it_does()
    {
        using var gate = new ManualResetEventSlim();
        _open = _ => { gate.Wait(Limit); return _stream; };
        _microphone.OpenWaitMs = 30;
        _microphone.StartRecording();
        Assert.Equal(1, _oldOpened);
        Assert.Contains("in time", _microphone.FellBack);
        gate.Set();
        Assert.True(SpinWait.SpinUntil(() => _stream.Disposed, Limit));
        Assert.False(_stream.Started);
        Assert.False(_microphone.EchoCancelled);
        Assert.Empty(_ended);
    }

    [Fact]
    public void A_microphone_that_is_pulled_out_ends_with_the_reason()
    {
        _microphone.StartRecording();
        _stream.ReadBreaks = new COMException("gone");
        _stream.Hear();
        Assert.Equal("gone", Next(_ended).Exception!.Message);
        Assert.False(_microphone.EchoCancelled);
    }

    [Fact]
    public void A_stream_that_gives_no_sound_at_all_ends_with_a_reason()
    {
        _microphone.SilentMs = 50;
        _microphone.StartRecording();
        Assert.Contains("no sound", Next(_ended).Exception!.Message);
    }

    /// <summary>The places in the tables of Windows, counted in the header files: three of every table are the ones all parts have.</summary>
    [Fact]
    public void The_calls_to_Windows_sit_where_its_header_files_put_them()
    {
        static int Place<T>(string name) => 3 + Array.FindIndex(typeof(T).GetMethods().OrderBy(m => m.MetadataToken).ToArray(), m => m.Name == name);
        Assert.Equal(4, Place<WasapiSpeechStream.IMMDeviceEnumerator>("GetDefaultAudioEndpoint"));
        Assert.Equal(3, Place<WasapiSpeechStream.IMMDevice>("Activate"));
        Assert.Equal(3, Place<WasapiSpeechStream.IAudioClient2>("Initialize"));
        Assert.Equal(10, Place<WasapiSpeechStream.IAudioClient2>("Start"));
        Assert.Equal(13, Place<WasapiSpeechStream.IAudioClient2>("SetEventHandle"));
        Assert.Equal(14, Place<WasapiSpeechStream.IAudioClient2>("GetService"));
        Assert.Equal(16, Place<WasapiSpeechStream.IAudioClient2>("SetClientProperties"));
        Assert.Equal(5, Place<WasapiSpeechStream.IAudioCaptureClient>("GetNextPacketSize"));
        Assert.Equal(5, Place<WasapiSpeechStream.IAudioEffectsManager>("GetAudioEffects"));
        Assert.Equal((16, 18, 24), (Marshal.SizeOf<WasapiSpeechStream.ClientProperties>(),
            Marshal.SizeOf<WasapiSpeechStream.WaveFormatEx>(), Marshal.SizeOf<WasapiSpeechStream.Effect>()));
    }
}
