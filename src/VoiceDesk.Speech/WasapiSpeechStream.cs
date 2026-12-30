using System.Runtime.InteropServices;
using NAudio.Wave;

namespace VoiceDesk.Speech;

/// <summary>
/// The default microphone through WASAPI, shared with other programs and marked as speech. Windows brings the sound into
/// the format asked for. Only the calls to Windows are here, because no test without a microphone can run them.
/// </summary>
internal sealed class WasapiSpeechStream : ICaptureStream
{
    private const int Capture = 1, Console = 0, AllContexts = 0x17, Shared = 0, CategorySpeech = 9;
    private const uint EventDriven = 0x00040000, ConvertPcm = 0x80000000, GoodConversion = 0x08000000;
    private const uint SilentPacket = 2;
    private const long BufferTicks = 200 * 10000; // 200 ms in steps of 100 ns

    private readonly AutoResetEvent _ready = new(false);
    private readonly int _frameBytes;
    private IAudioClient2? _client;
    private IAudioCaptureClient? _capture;
    private IAudioEffectsManager? _effects;

    public WasapiSpeechStream(WaveFormat format)
    {
        _frameBytes = format.Channels * format.BitsPerSample / 8;
        object? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), throwOnError: true)!)!;
            Check(((IMMDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(Capture, Console, out device), "finding the microphone");

            Guid asked = typeof(IAudioClient2).GUID;
            Check(device.Activate(ref asked, AllContexts, IntPtr.Zero, out object client), "opening the microphone");
            _client = (IAudioClient2)client;

            // Before Initialize, or Windows does not take it any more.
            var properties = new ClientProperties { Size = Marshal.SizeOf<ClientProperties>(), Category = CategorySpeech };
            Check(_client.SetClientProperties(ref properties), "asking for a stream for speech");

            var wave = new WaveFormatEx
            {
                Tag = 1,
                Channels = (ushort)format.Channels,
                Rate = (uint)format.SampleRate,
                BytesPerSecond = (uint)(format.SampleRate * _frameBytes),
                FrameBytes = (ushort)_frameBytes,
                Bits = (ushort)format.BitsPerSample,
            };
            Check(_client.Initialize(Shared, EventDriven | ConvertPcm | GoodConversion, BufferTicks, 0, ref wave, IntPtr.Zero), "setting up the stream");
            Check(_client.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle()), "waiting for sound");

            asked = typeof(IAudioCaptureClient).GUID;
            Check(_client.GetService(ref asked, out object capture), "getting at the sound");
            _capture = (IAudioCaptureClient)capture;

            // Since Windows 11. An older one does not know it, and then echo cancelling is just not confirmed.
            asked = typeof(IAudioEffectsManager).GUID;
            if (_client.GetService(ref asked, out object effects) >= 0) _effects = effects as IAudioEffectsManager;
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Release(device);
            Release(enumerator);
        }
    }

    public WaitHandle Ready => _ready;

    public void Start() => Check(_client!.Start(), "starting the stream");

    public IReadOnlyList<AudioEffect>? Effects()
    {
        if (_effects == null) return null;
        Check(_effects.GetAudioEffects(out IntPtr list, out uint count), "asking what Windows does to the sound");
        try
        {
            var effects = new List<AudioEffect>();
            for (int i = 0; i < count; i++)
            {
                var one = Marshal.PtrToStructure<Effect>(list + i * Marshal.SizeOf<Effect>());
                effects.Add(new AudioEffect(one.Id, one.State == 1));
            }
            return effects;
        }
        finally
        {
            Marshal.FreeCoTaskMem(list);
        }
    }

    public byte[]? Read()
    {
        Check(_capture!.GetNextPacketSize(out uint waiting), "reading the sound");
        if (waiting == 0) return null;
        Check(_capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr.Zero, IntPtr.Zero), "reading the sound");
        var sound = new byte[frames * _frameBytes];
        if ((flags & SilentPacket) == 0 && data != IntPtr.Zero) Marshal.Copy(data, sound, 0, sound.Length);
        Check(_capture.ReleaseBuffer(frames), "reading the sound");
        return sound;
    }

    public void Dispose()
    {
        _client?.Stop();
        Release(_effects);
        Release(_capture);
        Release(_client);
        (_effects, _capture, _client) = (null, null, null);
        _ready.Dispose();
    }

    private static void Release(object? part)
    {
        if (part != null) Marshal.ReleaseComObject(part);
    }

    private static void Check(int result, string step)
    {
        if (result >= 0) return;
        string why = (uint)result switch
        {
            0x88890004 => "the microphone was unplugged or changed",
            0x88890008 => "it does not take this kind of sound",
            0x8889000A => "another program holds it",
            0x88890010 => "the Windows sound service does not run",
            0x80070005 => "Windows does not let desktop apps use it",
            0x80070490 => "no microphone was found",
            _ => "Windows gave no reason",
        };
        throw new COMException($"{why} (0x{result:X8} at {step})", result);
    }

    // ---- What Windows calls these parts. Each interface lists its methods in the order of the header, used or not. ----

    [StructLayout(LayoutKind.Sequential)]
    internal struct ClientProperties
    {
        public int Size;
        public int Offload;
        public int Category;
        public int Options;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WaveFormatEx
    {
        public ushort Tag;
        public ushort Channels;
        public uint Rate;
        public uint BytesPerSecond;
        public ushort FrameBytes;
        public ushort Bits;
        public ushort Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Effect
    {
        public Guid Id;
        public int CanSet;
        public int State;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, int contexts, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object made);
    }

    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient2
    {
        [PreserveSig] int Initialize(int mode, uint flags, long buffer, long period, ref WaveFormatEx format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, ref WaveFormatEx format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long usual, out long least);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(ref ClientProperties properties);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr devicePosition, IntPtr clockPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("4460B3AE-4B44-4527-8676-7548A8ACD260"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEffectsManager
    {
        [PreserveSig] int RegisterAudioEffectsChangedNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterAudioEffectsChangedNotificationCallback(IntPtr client);
        [PreserveSig] int GetAudioEffects(out IntPtr effects, out uint count);
    }
}
