using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using NAudio;
using NAudio.Wave;
using Whisper.net;
using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

// The pure parts of speaking and listening. No voice, no microphone and no speech model is used here.
public class SpeechTests
{
    private const int Rate = 16000;

    /// <summary>A pure tone. At 250 Hz every 20 ms slice holds whole waves, so its loudness is exact.</summary>
    private static float[] Tone(double seconds, double amplitude, int rate = Rate, double hz = 250)
    {
        var tone = new float[(int)Math.Round(seconds * rate)];
        for (int i = 0; i < tone.Length; i++) tone[i] = (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / rate));
        return tone;
    }

    /// <summary>A tone with the loudness asked for, in decibels below full scale.</summary>
    private static float[] ToneAt(double decibels, double seconds) =>
        Tone(seconds, Math.Sqrt(2) * Math.Pow(10, decibels / 20));

    private static float[] Quiet(double seconds) => new float[(int)Math.Round(seconds * Rate)];

    private static float[] Join(params float[][] parts) => parts.SelectMany(p => p).ToArray();

    private static byte[] Bytes(params short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), samples[i]);
        return bytes;
    }

    /// <summary>A WAV in memory, built by hand so the reader is checked against the file format and not against itself.</summary>
    private static byte[] Riff(params (string Name, byte[] Body)[] chunks)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(0);
        writer.Write("WAVE"u8);
        foreach (var (name, body) in chunks)
        {
            writer.Write(Encoding.ASCII.GetBytes(name));
            writer.Write(body.Length);
            writer.Write(body);
            // Chunks start on even bytes.
            if (body.Length % 2 == 1) writer.Write((byte)0);
        }
        writer.Flush();
        byte[] wav = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        return wav;
    }

    /// <summary>The 16 bytes of a WAV that say what its samples look like.</summary>
    private static byte[] Format(int rate, int channels, int bits = 16, int format = 1)
    {
        var body = new byte[16];
        BinaryPrimitives.WriteInt16LittleEndian(body, (short)format);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(2), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), rate);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), rate * channels * bits / 8);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(12), (short)(channels * bits / 8));
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(14), (short)bits);
        return body;
    }

    private static byte[] Wav(int rate, int channels, params short[] samples) =>
        Riff(("fmt ", Format(rate, channels)), ("data", Bytes(samples)));

    // ---- 16 bit samples to floats ----

    [Fact]
    public void Sixteen_bit_samples_become_floats_from_minus_one_to_one()
    {
        // Low byte first: 0, 16384, -16384, 32767, -32768.
        byte[] pcm = { 0x00, 0x00, 0x00, 0x40, 0x00, 0xC0, 0xFF, 0x7F, 0x00, 0x80 };
        Assert.Equal(new[] { 0f, 0.5f, -0.5f, 32767 / 32768f, -1f }, Sound.ToFloats(pcm));
    }

    [Fact]
    public void A_stray_last_byte_is_left_out()
    {
        Assert.Equal(new[] { 0.5f }, Sound.ToFloats(new byte[] { 0x00, 0x40, 0x12 }));
        Assert.Empty(Sound.ToFloats(new byte[] { 0x12 }));
        Assert.Empty(Sound.ToFloats(Array.Empty<byte>()));
    }

    // ---- Resampling ----

    [Theory]
    [InlineData(22050, 22050)] // one second from a Windows voice
    [InlineData(22050, 55125)] // 2.5 seconds
    [InlineData(22050, 30871)] // a length that does not divide evenly
    [InlineData(44100, 44100)]
    [InlineData(48000, 12000)]
    [InlineData(8000, 8000)]   // up, not down
    [InlineData(16000, 16000)]
    public void Resampling_to_16_kHz_keeps_the_length_in_seconds(int rate, int count)
    {
        float[] resampled = Sound.Resample(new float[count], rate);
        // Never off by more than half a sample.
        Assert.InRange(resampled.Length / 16000.0 - count / (double)rate, -0.5 / 16000, 0.5 / 16000);
    }

    [Theory]
    [InlineData(22050)]
    [InlineData(48000)]
    [InlineData(8000)]
    public void Resampling_keeps_the_pitch_of_a_tone(int rate)
    {
        float[] resampled = Sound.Resample(Tone(1, 0.5, rate, hz: 440), rate);
        float[] wanted = Tone(1, 0.5, Rate, hz: 440);
        Assert.Equal(wanted.Length, resampled.Length);
        // Skip the very end, where there is no next sample to lean on.
        for (int i = 0; i < wanted.Length - 4; i++)
            Assert.True(Math.Abs(wanted[i] - resampled[i]) < 0.02, $"sample {i}: {resampled[i]} is not {wanted[i]}");
    }

    [Fact]
    public void Sound_already_at_16_kHz_stays_as_it_is()
    {
        float[] tone = Tone(0.1, 0.5);
        Assert.Equal(tone, Sound.Resample(tone, 16000));
    }

    [Fact]
    public void Resampling_nothing_gives_nothing()
    {
        Assert.Empty(Sound.Resample(Array.Empty<float>(), 22050));
    }

    [Theory]
    [InlineData(0, 16000)]
    [InlineData(-1, 16000)]
    [InlineData(22050, 0)]
    public void A_rate_of_zero_or_less_is_refused(int from, int to)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Sound.Resample(new float[10], from, to));
    }

    // ---- Reading a WAV ----

    [Fact]
    public void A_wav_becomes_16_kHz_floats_by_the_rate_in_its_header()
    {
        // Half a second at 22050 Hz, every sample at half of full scale.
        float[] samples = Sound.FromWav(Wav(22050, 1, Enumerable.Repeat((short)16384, 11025).ToArray()));
        Assert.Equal(8000, samples.Length);
        Assert.All(samples, s => Assert.Equal(0.5f, s, 4));
    }

    [Fact]
    public void A_wav_with_two_channels_becomes_mono()
    {
        // Left at 0.5 and right at -0.25, three times.
        float[] samples = Sound.FromWav(Wav(16000, 2, 16384, -8192, 16384, -8192, 16384, -8192));
        Assert.Equal(new[] { 0.125f, 0.125f, 0.125f }, samples);
    }

    [Theory]
    [InlineData(4)] // even
    [InlineData(5)] // odd: one padding byte follows it
    public void Chunks_before_the_sound_are_skipped(int length)
    {
        byte[] wav = Riff(("fmt ", Format(16000, 1)), ("LIST", new byte[length]), ("data", Bytes(16384, -16384)));
        Assert.Equal(new[] { 0.5f, -0.5f }, Sound.FromWav(wav));
    }

    [Fact]
    public void A_data_chunk_that_claims_more_than_the_file_holds_is_read_to_the_end()
    {
        // Writers that do not know the length up front leave the largest number there.
        byte[] wav = Wav(16000, 1, 16384, -16384);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(40), uint.MaxValue);
        Assert.Equal(new[] { 0.5f, -0.5f }, Sound.FromWav(wav));
    }

    [Fact]
    public void Bytes_that_are_not_a_wav_are_refused()
    {
        Assert.Throws<InvalidDataException>(() => Sound.FromWav(new byte[64]));
        Assert.Throws<InvalidDataException>(() => Sound.FromWav(Array.Empty<byte>()));
        Assert.Throws<InvalidDataException>(() => Sound.FromWav("RIFF....WAVE"u8));
    }

    [Theory]
    [InlineData(8, 1)]  // 8 bit
    [InlineData(32, 3)] // 32 bit floats
    public void A_wav_that_is_not_16_bit_pcm_is_refused_with_a_plain_message(int bits, int format)
    {
        byte[] wav = Riff(("fmt ", Format(16000, 1, bits, format)), ("data", new byte[8]));
        var problem = Assert.Throws<NotSupportedException>(() => Sound.FromWav(wav));
        Assert.Contains("16 bit", problem.Message);
    }

    [Fact]
    public void A_wav_with_a_broken_header_is_refused()
    {
        byte[] sound = new byte[8];
        // The format is cut short.
        Assert.Throws<InvalidDataException>(() => Sound.FromWav(Riff(("fmt ", new byte[4]), ("data", sound))));
        // No channels.
        Assert.Throws<InvalidDataException>(() => Sound.FromWav(Riff(("fmt ", Format(16000, 0)), ("data", sound))));
        // No rate.
        Assert.Throws<InvalidDataException>(() => Sound.FromWav(Riff(("fmt ", Format(0, 1)), ("data", sound))));
        // The sound comes before the format.
        Assert.Throws<InvalidDataException>(() => Sound.FromWav(Riff(("data", sound), ("fmt ", Format(16000, 1)))));
        // No sound at all.
        Assert.Throws<InvalidDataException>(() => Sound.FromWav(Riff(("fmt ", Format(16000, 1)))));
    }

    // ---- Loudness ----

    [Fact]
    public void Loudness_is_in_decibels_below_full_scale()
    {
        Assert.Equal(-3.0, Sound.Loudness(Tone(1, 1.0)), 1);
        Assert.Equal(-23.0, Sound.Loudness(Tone(1, 0.1)), 1);
        Assert.Equal(-40.0, Sound.Loudness(ToneAt(-40, 1)), 1);
    }

    [Fact]
    public void Silence_has_the_lowest_loudness_there_is()
    {
        Assert.Equal(Sound.NoSound, Sound.Loudness(Quiet(1)));
        Assert.Equal(Sound.NoSound, Sound.Loudness(Array.Empty<float>()));
        Assert.True(Sound.NoSound < Sound.QuietBelow);
    }

    [Fact]
    public void One_word_in_a_long_pause_is_as_loud_as_the_word()
    {
        // The average over the whole clip would be 10 dB lower.
        float[] clip = Join(Quiet(2.5), ToneAt(-20, 0.5), Quiet(2));
        Assert.Equal(-20.0, Sound.Loudness(clip), 1);
    }

    [Fact]
    public void A_click_does_not_make_a_clip_loud()
    {
        // A key going down: 20 ms at full scale, then nothing.
        float[] clip = Join(Quiet(0.4), Tone(0.02, 1.0), Quiet(0.58));
        Assert.Equal(Sound.NoSound, Sound.Loudness(clip));
    }

    [Fact]
    public void A_fifth_of_a_second_of_sound_makes_a_clip_loud_and_less_does_not()
    {
        Assert.Equal(-20.0, Sound.Loudness(Join(Quiet(0.4), ToneAt(-20, 0.20), Quiet(0.4))), 1);
        Assert.Equal(Sound.NoSound, Sound.Loudness(Join(Quiet(0.4), ToneAt(-20, 0.18), Quiet(0.42))));
    }

    // ---- When the speech model is not asked at all ----

    [Fact]
    public void A_clip_under_0_3_seconds_counts_as_silence_however_loud()
    {
        Assert.True(Sound.IsSilent(Tone(1, 0.5)[..4799]));
        Assert.False(Sound.IsSilent(Tone(1, 0.5)[..4800]));
    }

    [Fact]
    public void A_clip_that_is_quiet_all_the_way_counts_as_silence()
    {
        Assert.True(Sound.IsSilent(Quiet(1)));
        Assert.True(Sound.IsSilent(ToneAt(Sound.QuietBelow - 1, 1)));
        Assert.False(Sound.IsSilent(ToneAt(Sound.QuietBelow + 1, 1)));
    }

    [Fact]
    public void A_quiet_clip_with_one_spoken_word_is_not_silence()
    {
        Assert.False(Sound.IsSilent(Join(Quiet(1), ToneAt(-25, 0.4), Quiet(1))));
    }

    [Fact]
    public void Nothing_at_all_counts_as_silence()
    {
        Assert.True(Sound.IsSilent(Array.Empty<float>()));
    }

    // ---- Which voice speaks ----

    private const string Zira = "Microsoft Zira Desktop";
    private const string Irina = "Microsoft Irina Desktop";

    /// <summary>The voices of the PC this was built on, in the order Windows lists them.</summary>
    private static readonly (string Name, string Language)[] Installed =
    {
        ("Microsoft David Desktop", "en-US"),
        (Zira, "en-US"),
        (Irina, "ru-RU"),
        ("Microsoft Huihui Desktop", "zh-CN"),
        ("Microsoft Pavel", "ru-RU"),
    };

    [Theory]
    [InlineData("Открой блокнот")]
    [InlineData("привет")]
    [InlineData("Ёлка")]              // U+0401, outside the run from А to я
    [InlineData("Їжак і ґанок")]      // Ukrainian letters
    [InlineData("Әлем")]              // a Kazakh letter, further up the Cyrillic block
    [InlineData("\u0400")]            // the first Cyrillic letter
    [InlineData("\u052F")]            // the last one
    public void Cyrillic_letters_are_found(string text)
    {
        Assert.True(Words.HasCyrillic(text));
    }

    [Theory]
    [InlineData("Open Notepad")]
    [InlineData("")]
    [InlineData("123 + 5 = 128 !?")]
    [InlineData("café, naïve, Zürich")]
    [InlineData("αβγ")]               // Greek
    [InlineData("\u03FF")]            // the letter just before the Cyrillic block
    [InlineData("\u0530")]            // and the one just after
    public void Text_without_Cyrillic_letters_is_told_apart(string text)
    {
        Assert.False(Words.HasCyrillic(text));
    }

    [Theory]
    [InlineData("Открой блокнот")]
    [InlineData("Открой Notepad и напиши hello")] // mixed: the English voices skip Russian words without a sound
    [InlineData("Open блокнот")]
    public void Text_with_Cyrillic_letters_is_spoken_by_the_Russian_voice(string text)
    {
        Assert.Equal(Irina, WindowsVoice.Pick(text, Zira, Irina, Installed));
    }

    [Theory]
    [InlineData("Open Notepad")]
    [InlineData("Opening 3 files...")]
    [InlineData("42")]
    public void Everything_else_is_spoken_by_the_English_voice(string text)
    {
        Assert.Equal(Zira, WindowsVoice.Pick(text, Zira, Irina, Installed));
    }

    [Fact]
    public void A_voice_is_found_whatever_the_case_of_its_name_and_comes_back_as_Windows_spells_it()
    {
        Assert.Equal(Zira, WindowsVoice.Pick("Hello", "microsoft ZIRA desktop", Irina, Installed));
    }

    [Fact]
    public void A_missing_voice_gives_way_to_another_voice_of_the_same_language()
    {
        Assert.Equal("Microsoft David Desktop", WindowsVoice.Pick("Hello", "Microsoft Hazel Desktop", Irina, Installed));
        Assert.Equal(Irina, WindowsVoice.Pick("Привет", Zira, "Microsoft Tatyana", Installed));
    }

    [Fact]
    public void A_voice_whose_name_only_starts_the_same_is_not_taken_for_the_one_asked_for()
    {
        // Windows lists "Microsoft Irina" next to "Microsoft Irina Desktop", and they are two voices.
        var both = new[] { ("Microsoft Irina Desktop", "ru-RU"), ("Microsoft Irina", "ru-RU") };
        Assert.Equal("Microsoft Irina", WindowsVoice.Pick("Привет", Zira, "Microsoft Irina", both));
        Assert.Equal("Microsoft Irina Desktop", WindowsVoice.Pick("Привет", Zira, "Microsoft Irina Desktop", both.Reverse().ToArray()));
    }

    [Fact]
    public void With_no_voice_of_the_language_the_default_voice_speaks()
    {
        var english = new[] { ("Microsoft David Desktop", "en-US"), (Zira, "en-US") };
        Assert.Null(WindowsVoice.Pick("Привет", Zira, Irina, english));
        Assert.Null(WindowsVoice.Pick("Hello", Zira, Irina, Array.Empty<(string, string)>()));
    }

    [Fact]
    public void A_language_is_matched_by_its_code_not_by_its_first_letters()
    {
        // "enm" is not English and "rup" is not Russian.
        var odd = new[] { ("Old Voice", "enm"), ("Other Voice", "rup-MK"), ("British Voice", "en-GB"), ("Plain Russian", "ru") };
        Assert.Equal("British Voice", WindowsVoice.Pick("Hello", Zira, Irina, odd));
        Assert.Equal("Plain Russian", WindowsVoice.Pick("Привет", Zira, Irina, odd));
    }

    // ---- What the speech model makes up ----

    [Theory]
    [InlineData(" open notepad and write hello", "open notepad and write hello")]
    [InlineData(" Открой блокнот и напиши «Привет»", "Открой блокнот и напиши «Привет»")]
    [InlineData("Open   Notepad.\n Write hello. ", "Open Notepad. Write hello.")]
    public void Heard_words_are_trimmed_and_keep_single_spaces(string heard, string tidy)
    {
        Assert.Equal(tidy, Words.Tidy(heard, faint: false));
        Assert.Equal(tidy, Words.Tidy(heard, faint: true));
    }

    [Theory]
    [InlineData("[BLANK_AUDIO]")]
    [InlineData(" [BLANK_AUDIO] ")]
    [InlineData("(silence)")]
    [InlineData("[ Silence ]")]
    [InlineData("(keyboard clicking)")]
    [InlineData("[музыка]")]
    [InlineData("[BLANK_AUDIO] (silence)")]
    [InlineData("(silence).")]
    public void Notes_in_brackets_are_dropped_however_loud_the_clip(string heard)
    {
        Assert.Equal("", Words.Tidy(heard, faint: false));
    }

    [Theory]
    [InlineData("Open Notepad. [BLANK_AUDIO]", "Open Notepad.")]
    [InlineData("[BLANK_AUDIO] Open Notepad", "Open Notepad")]
    [InlineData("Open [noise] Notepad", "Open Notepad")]
    [InlineData("(sighs) Открой блокнот", "Открой блокнот")]
    public void A_note_in_brackets_is_cut_out_of_real_words(string heard, string tidy)
    {
        Assert.Equal(tidy, Words.Tidy(heard, faint: false));
    }

    [Theory]
    [InlineData("write f(x) in the cell")]
    [InlineData("press Ctrl[1] now")]
    public void Brackets_glued_to_a_word_are_kept(string heard)
    {
        Assert.Equal(heard, Words.Tidy(heard, faint: false));
    }

    [Theory]
    [InlineData(".")]
    [InlineData(" .")]
    [InlineData("...")]
    [InlineData("!?")]
    [InlineData("\u266A \u266A")] // music notes
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Text_without_a_letter_or_a_digit_is_dropped(string? heard)
    {
        Assert.Equal("", Words.Tidy(heard, faint: false));
    }

    [Fact]
    public void A_lone_digit_is_kept()
    {
        Assert.Equal("5", Words.Tidy(" 5", faint: false));
    }

    [Theory]
    // Seen from this model on clips without speech: silence, a click, a short tone.
    [InlineData(" Thank you.")]
    [InlineData(" you")]
    [InlineData(" Bye.")]
    // Known habits of the model, from the subtitles it learned from.
    [InlineData("Thanks for watching!")]
    [InlineData("Thank you for watching.")]
    [InlineData("Спасибо за просмотр!")]
    [InlineData("Продолжение следует...")]
    [InlineData("Субтитры сделал DimaTorzok")]
    // Said in other ways.
    [InlineData("THANK YOU")]
    [InlineData("Thank you. Thank you.")]
    [InlineData("Thank you! Bye.")]
    [InlineData("Thank you\u2026 Bye")] // the three dots as one sign
    [InlineData("- Thank you.")]        // a line of talk, as subtitles write it
    public void Made_up_phrases_are_dropped_on_a_faint_clip(string heard)
    {
        Assert.Equal("", Words.Tidy(heard, faint: true));
    }

    [Theory]
    [InlineData(" Thank you.", "Thank you.")]
    [InlineData(" Bye.", "Bye.")]
    [InlineData("Спасибо за просмотр!", "Спасибо за просмотр!")]
    public void The_same_phrases_are_kept_when_the_clip_is_loud(string heard, string tidy)
    {
        Assert.Equal(tidy, Words.Tidy(heard, faint: false));
    }

    [Theory]
    [InlineData("Thank you. Open Notepad.")]
    [InlineData("Thank you for opening Notepad")]
    [InlineData("You are right")]
    [InlineData("Bye bye")]
    public void Real_words_around_such_a_phrase_are_kept_on_a_faint_clip(string heard)
    {
        Assert.Equal(heard, Words.Tidy(heard, faint: true));
    }

    // ---- Recording ----

    /// <summary>A microphone made of nothing. The test hands it the sound it is to have heard.</summary>
    private sealed class FakeMicrophone : IWaveIn
    {
        public WaveFormat WaveFormat { get; set; } = new(44100, 16, 2);
        public event EventHandler<WaveInEventArgs>? DataAvailable;
        public event EventHandler<StoppedEventArgs>? RecordingStopped;

        public bool Started, Stopped, Disposed;

        /// <summary>Handed over while stopping, the way a real microphone gives its last buffer.</summary>
        public byte[]? Tail;

        public Exception? FailOnStart, FailOnStop;

        /// <summary>When false the microphone never says that it has ended.</summary>
        public bool SaysEnded = true;

        public void StartRecording()
        {
            if (FailOnStart != null) throw FailOnStart;
            Started = true;
        }

        public void StopRecording()
        {
            if (FailOnStop != null) throw FailOnStop;
            Stopped = true;
            // The real one finishes on its own thread, a moment after the call came back.
            Task.Run(() =>
            {
                Thread.Sleep(20);
                if (Tail != null) Hear(Tail);
                if (SaysEnded) RecordingStopped?.Invoke(this, new StoppedEventArgs(null));
            });
        }

        public void Hear(params short[] samples)
        {
            byte[] pcm = Bytes(samples);
            DataAvailable?.Invoke(this, new WaveInEventArgs(pcm, pcm.Length));
        }

        private void Hear(byte[] pcm) => DataAvailable?.Invoke(this, new WaveInEventArgs(pcm, pcm.Length));

        public void Dispose() => Disposed = true;
    }

    /// <summary>A recorder on fake microphones. The list holds every microphone it opened.</summary>
    private static (Recorder Recorder, List<FakeMicrophone> Opened) NewRecorder(int found = 1, Action<FakeMicrophone>? setup = null)
    {
        var opened = new List<FakeMicrophone>();
        var recorder = new Recorder(() => found, () =>
        {
            var microphone = new FakeMicrophone();
            setup?.Invoke(microphone);
            opened.Add(microphone);
            return microphone;
        });
        return (recorder, opened);
    }

    [Fact]
    public void Stop_without_Start_gives_nothing_and_leaves_the_microphone_alone()
    {
        var (recorder, opened) = NewRecorder();
        Assert.Empty(recorder.Stop());
        recorder.Dispose();
        Assert.Empty(opened);
    }

    [Fact]
    public void What_the_microphone_hears_comes_back_as_floats()
    {
        var (recorder, opened) = NewRecorder();
        recorder.Start();
        opened[0].Hear(0, 16384);
        opened[0].Hear(-16384);
        Assert.Equal(new[] { 0f, 0.5f, -0.5f }, recorder.Stop());
        Assert.True(opened[0].Started && opened[0].Stopped && opened[0].Disposed);
    }

    [Fact]
    public void The_microphone_is_set_to_what_the_speech_model_takes()
    {
        var (recorder, opened) = NewRecorder();
        recorder.Start();
        WaveFormat format = opened[0].WaveFormat;
        Assert.Equal((16000, 1, 16), (format.SampleRate, format.Channels, format.BitsPerSample));
        recorder.Stop();
    }

    [Fact]
    public void The_last_sound_that_comes_in_while_stopping_is_kept()
    {
        var (recorder, opened) = NewRecorder(setup: m => m.Tail = Bytes(16384));
        recorder.Start();
        opened[0].Hear(-16384);
        Assert.Equal(new[] { -0.5f, 0.5f }, recorder.Stop());
    }

    [Fact]
    public void A_recording_is_cut_at_60_seconds()
    {
        var (recorder, opened) = NewRecorder();
        recorder.Start();
        // 60.2 seconds in pieces of 0.7 seconds, each piece filled with its own number. The cut falls inside the last piece.
        for (short piece = 1; piece <= 86; piece++)
            opened[0].Hear(Enumerable.Repeat((short)(piece * 100), 11200).ToArray());
        float[] samples = recorder.Stop();

        Assert.Equal(60 * 16000, samples.Length);
        Assert.Equal(100 / 32768f, samples[0]);
        Assert.Equal(8600 / 32768f, samples[^1]);
    }

    [Fact]
    public void Each_recording_starts_empty()
    {
        var (recorder, opened) = NewRecorder();
        recorder.Start();
        opened[0].Hear(16384);
        recorder.Stop();

        recorder.Start();
        opened[1].Hear(-16384);
        Assert.Equal(new[] { -0.5f }, recorder.Stop());
    }

    [Fact]
    public void Start_while_recording_goes_on_with_the_same_recording()
    {
        var (recorder, opened) = NewRecorder();
        recorder.Start();
        opened[0].Hear(16384);
        recorder.Start();
        opened[0].Hear(-16384);
        Assert.Equal(new[] { 0.5f, -0.5f }, recorder.Stop());
        Assert.Single(opened);
    }

    [Fact]
    public void Stop_gives_a_recording_only_once()
    {
        var (recorder, opened) = NewRecorder();
        recorder.Start();
        opened[0].Hear(16384);
        Assert.Single(recorder.Stop());
        Assert.Empty(recorder.Stop());
    }

    [Fact]
    public void With_no_microphone_Start_fails_with_one_plain_message()
    {
        var (recorder, opened) = NewRecorder(found: 0);
        var problem = Assert.Throws<MicrophoneException>(recorder.Start);
        Assert.StartsWith("No microphone was found.", problem.Message);
        Assert.Empty(opened);
        Assert.Empty(recorder.Stop());
    }

    [Fact]
    public void A_microphone_that_cannot_be_started_fails_with_one_plain_message_and_is_let_go()
    {
        var (recorder, opened) = NewRecorder(setup: m => m.FailOnStart = new MmException(MmResult.AlreadyAllocated, "waveInOpen"));
        var problem = Assert.Throws<MicrophoneException>(recorder.Start);
        Assert.StartsWith("The microphone could not be started", problem.Message);
        Assert.Contains("AlreadyAllocated", problem.Message);
        Assert.IsType<MmException>(problem.InnerException);
        Assert.True(opened[0].Disposed);
        Assert.Empty(recorder.Stop());
    }

    [Fact]
    public void After_a_failed_start_the_next_start_can_work()
    {
        bool broken = true;
        var (recorder, opened) = NewRecorder(setup: m => m.FailOnStart = broken ? new MmException(MmResult.BadDeviceId, "waveInOpen") : null);
        Assert.Throws<MicrophoneException>(recorder.Start);

        broken = false;
        recorder.Start();
        opened[1].Hear(16384);
        Assert.Equal(new[] { 0.5f }, recorder.Stop());
    }

    [Fact]
    public void A_microphone_that_fails_while_stopping_still_gives_what_it_heard()
    {
        var (recorder, opened) = NewRecorder(setup: m => m.FailOnStop = new MmException(MmResult.InvalidHandle, "waveInStop"));
        recorder.Start();
        opened[0].Hear(16384);
        Assert.Equal(new[] { 0.5f }, recorder.Stop());
        Assert.True(opened[0].Disposed);
    }

    [Fact]
    public void A_microphone_that_never_says_it_ended_does_not_hold_Stop_for_long()
    {
        var (recorder, opened) = NewRecorder(setup: m => m.SaysEnded = false);
        recorder.EndWaitMs = 50;
        recorder.Start();
        opened[0].Hear(16384);

        var watch = Stopwatch.StartNew();
        Assert.Equal(new[] { 0.5f }, recorder.Stop());
        Assert.InRange(watch.ElapsedMilliseconds, 40, 1500);
        Assert.True(opened[0].Disposed);
    }

    [Fact]
    public void Dispose_lets_go_of_a_running_microphone()
    {
        var (recorder, opened) = NewRecorder();
        recorder.Start();
        recorder.Dispose();
        Assert.True(opened[0].Stopped && opened[0].Disposed);

        Assert.Throws<ObjectDisposedException>(recorder.Start);
        Assert.Empty(recorder.Stop());
        recorder.Dispose();
    }

    // ---- The voice, as far as it goes without a voice ----

    /// <summary>A voice whose loudspeaker is nothing, so that even a broken rule cannot be heard.</summary>
    private static WindowsVoice MuteVoice(Action onSpeaker) =>
        new(Zira, Irina, speaker =>
        {
            speaker.SetOutputToNull();
            onSpeaker();
        });

    [Fact]
    public void Saying_nothing_does_not_even_wake_the_voice()
    {
        int speakers = 0;
        using var voice = MuteVoice(() => speakers++);
        voice.Say("");
        voice.Say("  \n ");
        voice.Say(null!);
        voice.Hush();
        Assert.Empty(voice.ToWav(""));
        Assert.Empty(voice.ToWav("  "));

        Thread.Sleep(100);
        Assert.Equal(0, speakers);
    }

    [Fact]
    public void A_voice_that_was_let_go_stays_silent()
    {
        int speakers = 0;
        var voice = MuteVoice(() => speakers++);
        voice.Dispose();
        voice.Say("Hello");
        voice.Hush();
        voice.Dispose();

        Thread.Sleep(100);
        Assert.Equal(0, speakers);
    }

    // ---- Loading the speech model, as far as it goes without the model ----

    [Fact]
    public void A_missing_model_file_gives_one_plain_error_that_names_the_path()
    {
        string path = Path.Combine(Path.GetTempPath(), "voicedesk-no-such-model.bin");
        var problem = Assert.Throws<FileNotFoundException>(() => WhisperModel.Load(path));
        Assert.Contains(path, problem.Message);
        Assert.Equal(path, problem.FileName);
    }

    // What the library wrote on the PC this was built on while it loaded the model.
    private const string LoadedOnCard = "whisper_model_load:      Vulkan0 total size =  1623.92 MB";
    private const string LoadedOnProcessor = "whisper_model_load:          CPU total size =  1623.92 MB";
    private static readonly string[] OtherLines =
    {
        "whisper_init_with_params_no_state: use gpu    = 1",
        "ggml_vulkan: Found 2 Vulkan devices:",
        "whisper_model_load: model size    = 1623.92 MB",
    };

    [Fact]
    public void The_load_log_tells_that_the_model_went_to_the_graphics_card()
    {
        Assert.True(WhisperModel.OnCard(OtherLines.Append(LoadedOnCard), cardLibrary: true));
    }

    [Fact]
    public void A_card_library_that_put_the_model_on_the_processor_does_not_count_as_the_graphics_card()
    {
        // Seen with a card number that does not exist: the library with card support loads and uses the processor.
        Assert.False(WhisperModel.OnCard(OtherLines.Append(LoadedOnProcessor), cardLibrary: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_the_log_says_nothing_the_loaded_library_decides(bool cardLibrary)
    {
        Assert.Equal(cardLibrary, WhisperModel.OnCard(OtherLines, cardLibrary));
    }

    [Fact]
    public void The_processor_takes_over_when_the_graphics_card_cannot_load_the_model()
    {
        var tried = new List<bool>();
        string loaded = WhisperModel.CardFirst(card: true, useCard =>
        {
            tried.Add(useCard);
            return useCard ? throw new WhisperModelLoadException("The card is full.") : "on the processor";
        });

        Assert.Equal("on the processor", loaded);
        Assert.Equal(new[] { true, false }, tried);
    }

    [Fact]
    public void Any_other_error_on_the_graphics_card_also_gives_the_processor_a_try()
    {
        var tried = new List<bool>();
        string loaded = WhisperModel.CardFirst(card: true, useCard =>
        {
            tried.Add(useCard);
            return useCard ? throw new InvalidOperationException("The card driver broke.") : "on the processor";
        });

        Assert.Equal("on the processor", loaded);
        Assert.Equal(new[] { true, false }, tried);
    }

    [Fact]
    public void A_graphics_card_that_loads_the_model_keeps_it()
    {
        var tried = new List<bool>();
        string loaded = WhisperModel.CardFirst(card: true, useCard =>
        {
            tried.Add(useCard);
            return useCard ? "on the card" : "on the processor";
        });

        Assert.Equal("on the card", loaded);
        Assert.Equal(new[] { true }, tried);
    }

    [Fact]
    public void The_graphics_card_is_not_tried_when_it_is_not_wanted()
    {
        var tried = new List<bool>();
        string loaded = WhisperModel.CardFirst(card: false, useCard =>
        {
            tried.Add(useCard);
            return useCard ? "on the card" : "on the processor";
        });

        Assert.Equal("on the processor", loaded);
        Assert.Equal(new[] { false }, tried);
    }

    [Fact]
    public void A_model_that_loads_nowhere_ends_in_the_error_of_the_processor()
    {
        var problem = Assert.Throws<WhisperModelLoadException>(() =>
            WhisperModel.CardFirst<string>(card: true, useCard => throw new WhisperModelLoadException(useCard ? "card" : "processor")));
        Assert.Equal("processor", problem.Message);
    }

    // ---- The listener, on a made-up speech model ----

    /// <summary>A speech model that answers from a script and writes down what it was asked.</summary>
    private sealed class FakeModel : ISpeechModel
    {
        private int _busy;

        /// <summary>The language of each ask, in order. Null stands for "find it yourself".</summary>
        public List<string?> Asked { get; } = new();

        /// <summary>What the model answers to an ask with that language.</summary>
        public Func<string?, (string Text, string Language)> Answer { get; set; } = _ => (" Open Notepad.", "en");

        /// <summary>What happens inside the model before it answers.</summary>
        public Func<CancellationToken, Task>? During { get; set; }

        /// <summary>Counts up each time an ask has got into the model.</summary>
        public SemaphoreSlim Entered { get; } = new(0);

        public string Picked { get; set; } = "en";
        public int Picks;
        public int MostAtOnce;
        public int Closed;

        public SpeechRuntime Runtime => SpeechRuntime.GraphicsCard;

        public async Task<(string Text, string Language)> AskAsync(float[] samples, string? language, CancellationToken stop)
        {
            int busy = Interlocked.Increment(ref _busy);
            try
            {
                lock (Asked)
                {
                    Asked.Add(language);
                    MostAtOnce = Math.Max(MostAtOnce, busy);
                }
                Entered.Release();
                if (During != null) await During(stop);
                return Answer(language);
            }
            finally
            {
                Interlocked.Decrement(ref _busy);
            }
        }

        public string Pick(float[] samples, string[] among)
        {
            Assert.Equal(new[] { "en", "ru" }, among);
            Interlocked.Increment(ref Picks);
            return Picked;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref Closed);
            return ValueTask.CompletedTask;
        }
    }

    private const string ClosedText = "The listener is closed.";

    /// <summary>A second of sound as loud as speech. What it "says" is up to the made-up model.</summary>
    private static readonly float[] Speech = ToneAt(-20, 1);

    private static (Listener Listener, FakeModel Model, Func<int> Loads) NewListener(Action<FakeModel>? setup = null)
    {
        var model = new FakeModel();
        setup?.Invoke(model);
        int loads = 0;
        var listener = new Listener(() =>
        {
            Interlocked.Increment(ref loads);
            return model;
        });
        return (listener, model, () => loads);
    }

    [Fact]
    public async Task The_words_of_the_model_come_back_tidy_with_their_language()
    {
        var (listener, model, _) = NewListener();
        Heard heard = await listener.HearAsync(Speech);

        Assert.Equal("Open Notepad.", heard.Text);
        Assert.Equal("en", heard.Language);
        Assert.Null(heard.Problem);
        Assert.True(heard.Seconds >= 0);
        Assert.Equal(new string?[] { null }, model.Asked);
        Assert.Equal(0, model.Picks);
        Assert.Equal(1, listener.Asked);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task A_very_short_word_reaches_the_model_when_it_is_known_that_somebody_spoke(bool spoken, int asked)
    {
        var (listener, _, _) = NewListener();
        await listener.HearAsync(Join(Quiet(0.6), ToneAt(-40, 0.1), Quiet(0.7)), spoken: spoken);
        await listener.HearAsync([], spoken: spoken);
        Assert.Equal(asked, listener.Asked);
    }

    [Fact]
    public async Task Russian_words_come_back_as_Russian()
    {
        var (listener, model, _) = NewListener(m => m.Answer = _ => ("  Открой блокнот\n и напиши «привет». ", "ru"));
        Heard heard = await listener.HearAsync(Speech);

        Assert.Equal(new Heard("Открой блокнот и напиши «привет».", "ru", heard.Seconds), heard);
        Assert.Equal(0, model.Picks);
    }

    [Fact]
    public async Task Nothing_is_loaded_until_it_is_asked_for_and_then_only_once()
    {
        var (listener, _, loads) = NewListener();
        Assert.Equal(0, loads());
        Assert.Null(listener.Runtime);

        Assert.Null(await listener.WarmAsync());
        Assert.Null(await listener.WarmAsync());
        await listener.HearAsync(Speech);
        await listener.HearAsync(Speech);

        Assert.Equal(1, loads());
        Assert.Equal(SpeechRuntime.GraphicsCard, listener.Runtime);
    }

    [Fact]
    public async Task Warming_and_hearing_at_the_same_time_load_the_model_once()
    {
        var model = new FakeModel();
        int loads = 0;
        var listener = new Listener(() =>
        {
            Interlocked.Increment(ref loads);
            Thread.Sleep(100);
            return model;
        });

        Task<string?> warming = listener.WarmAsync();
        Task<Heard>[] hearing = Enumerable.Range(0, 4).Select(_ => listener.HearAsync(Speech)).ToArray();
        Assert.Null(await warming);
        foreach (Heard heard in await Task.WhenAll(hearing)) Assert.Equal("Open Notepad.", heard.Text);

        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task A_clip_without_sound_is_not_given_to_the_model_and_does_not_even_load_it()
    {
        var (listener, model, loads) = NewListener();
        var notANumber = new float[Rate];
        Array.Fill(notANumber, float.NaN);
        var clips = new (string Name, float[]? Samples)[]
        {
            ("no clip", null),
            ("no samples", []),
            ("one sample", [0.5f]),
            ("too short for a word", ToneAt(-20, 0.29)),
            ("a second of nothing", Quiet(1)),
            ("a minute of nothing", Quiet(60)),
            ("the hum of a microphone", ToneAt(-60, 1)),
            ("a key click in silence", Join(Quiet(0.5), ToneAt(-6, 0.01), Quiet(0.5))),
            ("broken samples", notANumber),
        };

        foreach (var (name, samples) in clips)
        {
            Heard heard = await listener.HearAsync(samples!);
            Assert.True(new Heard("", "", heard.Seconds) == heard, name);
        }
        Assert.Empty(model.Asked);
        Assert.Equal(0, loads());
        Assert.Equal(0, listener.Asked);
    }

    [Fact]
    public async Task A_made_up_phrase_is_dropped_from_a_faint_clip_and_kept_from_a_loud_one()
    {
        var (listener, model, _) = NewListener(m => m.Answer = _ => (" Thank you.", "en"));

        Heard faint = await listener.HearAsync(ToneAt(-45, 1));
        Heard loud = await listener.HearAsync(ToneAt(-20, 1));

        Assert.Equal(new Heard("", "", faint.Seconds), faint);
        Assert.Equal(new Heard("Thank you.", "en", loud.Seconds), loud);
        Assert.Equal(2, model.Asked.Count);
    }

    [Theory]
    [InlineData(" [BLANK_AUDIO]")]
    [InlineData(" (silence)")]
    [InlineData(" ...")]
    [InlineData("")]
    public async Task A_note_of_the_model_about_the_sound_is_not_speech(string said)
    {
        // The language is one the listener does not take, to see that nothing is heard a second time for no words.
        var (listener, model, _) = NewListener(m => m.Answer = _ => (said, "uk"));
        Heard heard = await listener.HearAsync(Speech);

        Assert.Equal(new Heard("", "", heard.Seconds), heard);
        Assert.Equal(new string?[] { null }, model.Asked);
        Assert.Equal(0, model.Picks);
    }

    [Theory]
    [InlineData("en", " Open the notepad.", "Open the notepad.")]
    [InlineData("ru", " Открой блокнот.", "Открой блокнот.")]
    public async Task A_third_language_is_heard_again_as_English_or_Russian(string picked, string second, string words)
    {
        var (listener, model, _) = NewListener(m =>
        {
            m.Picked = picked;
            m.Answer = language => language == null ? (" Відкрий блокнот.", "uk") : (second, language);
        });
        Heard heard = await listener.HearAsync(Speech);

        Assert.Equal(new Heard(words, picked, heard.Seconds), heard);
        Assert.Equal(new string?[] { null, picked }, model.Asked);
        Assert.Equal(1, model.Picks);
        Assert.Equal(2, listener.Asked);
    }

    [Fact]
    public async Task A_model_that_cannot_be_loaded_gives_a_plain_problem_and_is_tried_again_the_next_time()
    {
        const string notFound = @"The speech model file was not found: X:\none.bin";
        var model = new FakeModel();
        int loads = 0;
        await using var listener = new Listener(() =>
            Interlocked.Increment(ref loads) switch
            {
                1 => throw new FileNotFoundException(notFound),
                2 => throw new InvalidOperationException("The driver is too old."),
                _ => model,
            });

        Heard first = await listener.HearAsync(Speech);
        Assert.Equal(new Heard("", "", first.Seconds, notFound), first);
        Assert.Null(listener.Runtime);

        Assert.Equal("The speech model could not be loaded: The driver is too old.", await listener.WarmAsync());
        Assert.Empty(model.Asked);

        Assert.Null(await listener.WarmAsync());
        Assert.Equal("Open Notepad.", (await listener.HearAsync(Speech)).Text);
        Assert.Equal(3, loads);
    }

    [Fact]
    public async Task The_real_listener_names_a_missing_model_file_in_plain_text()
    {
        string path = Path.Combine(Path.GetTempPath(), "voicedesk-no-such-model.bin");
        await using var listener = new Listener(path);

        string? problem = await listener.WarmAsync();
        Heard heard = await listener.HearAsync(Speech);

        Assert.Equal($"The speech model file was not found: {path}", problem);
        Assert.Equal(new Heard("", "", heard.Seconds, problem), heard);
    }

    [Fact]
    public async Task A_model_that_fails_while_it_hears_gives_a_plain_problem_and_hears_the_next_clip()
    {
        int asks = 0;
        var (listener, _, _) = NewListener(m => m.Answer = _ =>
            Interlocked.Increment(ref asks) == 1 ? throw new InvalidOperationException("The card went away.") : (" Open Notepad.", "en"));

        Heard failed = await listener.HearAsync(Speech);
        Heard next = await listener.HearAsync(Speech);

        Assert.Equal(new Heard("", "", failed.Seconds, "The speech could not be turned into text: The card went away."), failed);
        Assert.Equal("Open Notepad.", next.Text);
    }

    [Fact]
    public async Task A_stop_before_or_during_ends_the_hearing_and_the_next_clip_is_heard()
    {
        var (listener, model, _) = NewListener();

        using var before = new CancellationTokenSource();
        before.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listener.HearAsync(Speech, before.Token));
        Assert.Empty(model.Asked);

        model.During = stop => Task.Delay(Timeout.Infinite, stop);
        using var during = new CancellationTokenSource();
        Task<Heard> hearing = listener.HearAsync(Speech, during.Token);
        Assert.True(await model.Entered.WaitAsync(5000), "the hearing never got to the model");
        during.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hearing);

        model.During = null;
        Assert.Equal("Open Notepad.", (await listener.HearAsync(Speech)).Text);
    }

    [Fact]
    public async Task A_stop_that_the_model_did_not_notice_still_ends_the_hearing()
    {
        using var stop = new CancellationTokenSource();
        var (listener, _, _) = NewListener(m => m.During = _ =>
        {
            stop.Cancel();
            return Task.CompletedTask;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listener.HearAsync(Speech, stop.Token));
    }

    [Fact]
    public async Task A_stop_also_ends_the_wait_behind_another_clip()
    {
        var (listener, model, _) = NewListener(m => m.During = stop => Task.Delay(Timeout.Infinite, stop));
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();

        Task<Heard> hearing = listener.HearAsync(Speech, first.Token);
        Assert.True(await model.Entered.WaitAsync(5000), "the hearing never got to the model");
        Task<Heard> waiting = listener.HearAsync(Speech, second.Token);
        second.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        Assert.False(hearing.IsCompleted);
        Assert.Single(model.Asked);
        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hearing);
    }

    [Fact]
    public async Task Warming_and_hearing_do_not_hold_up_the_thread_that_asks()
    {
        // Both the load and the model block their thread for a while, as the real ones do.
        var model = new FakeModel { During = _ => { Thread.Sleep(400); return Task.CompletedTask; } };
        await using var listener = new Listener(() =>
        {
            Thread.Sleep(400);
            return model;
        });

        var watch = Stopwatch.StartNew();
        Task<string?> warming = listener.WarmAsync();
        double heldByLoad = watch.Elapsed.TotalSeconds;
        Assert.False(warming.IsCompleted);
        Assert.Null(await warming);

        // The model is loaded now, so nothing but the model itself could hold the caller.
        watch.Restart();
        Task<Heard> hearing = listener.HearAsync(Speech);
        double heldByModel = watch.Elapsed.TotalSeconds;
        Assert.False(hearing.IsCompleted);
        Assert.Equal("Open Notepad.", (await hearing).Text);

        Assert.True(heldByLoad < 0.2, $"the load held the caller for {heldByLoad:F3} s");
        Assert.True(heldByModel < 0.2, $"the model held the caller for {heldByModel:F3} s");
    }

    [Fact]
    public async Task Clips_given_at_once_reach_the_model_one_after_the_other()
    {
        var (listener, model, _) = NewListener(m => m.During = _ => Task.Delay(30));

        Heard[] heard = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => listener.HearAsync(Speech))));

        Assert.All(heard, one => Assert.Equal("Open Notepad.", one.Text));
        Assert.Equal(5, model.Asked.Count);
        Assert.Equal(1, model.MostAtOnce);
    }

    [Fact]
    public async Task A_listener_that_was_let_go_gives_a_plain_problem_and_lets_the_model_go_once()
    {
        var (listener, model, loads) = NewListener();
        await listener.HearAsync(Speech);

        await listener.DisposeAsync();
        await listener.DisposeAsync();
        Heard heard = await listener.HearAsync(Speech);

        Assert.Equal(new Heard("", "", heard.Seconds, ClosedText), heard);
        Assert.Equal(ClosedText, await listener.WarmAsync());
        Assert.Equal(1, model.Closed);
        Assert.Equal(1, loads());
        Assert.Single(model.Asked);
    }

    [Fact]
    public async Task A_listener_let_go_before_it_loaded_anything_loads_nothing()
    {
        var (listener, model, loads) = NewListener();
        await listener.DisposeAsync();

        Assert.Equal(ClosedText, await listener.WarmAsync());
        Assert.Equal(ClosedText, (await listener.HearAsync(Speech)).Problem);
        Assert.Equal(0, loads());
        Assert.Equal(0, model.Closed);
    }

    [Fact]
    public async Task Letting_go_ends_a_hearing_that_is_under_way()
    {
        var (listener, model, _) = NewListener(m => m.During = stop => Task.Delay(Timeout.Infinite, stop));
        Task<Heard> hearing = listener.HearAsync(Speech);
        Assert.True(await model.Entered.WaitAsync(5000), "the hearing never got to the model");

        // Letting go waits for the hearing, so it has to end it. Without that this would wait for good.
        await listener.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Heard heard = await hearing;

        Assert.Equal(new Heard("", "", heard.Seconds, ClosedText), heard);
        Assert.Equal(1, model.Closed);
    }

    [Fact]
    public async Task Letting_go_while_the_model_still_loads_waits_for_it_and_lets_it_go()
    {
        var model = new FakeModel();
        using var loading = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var listener = new Listener(() =>
        {
            loading.Set();
            finish.Wait(5000);
            return model;
        });

        Task<string?> warming = listener.WarmAsync();
        Assert.True(loading.Wait(5000), "the load never started");
        Task letGo = listener.DisposeAsync().AsTask();
        await Task.Delay(50);
        Assert.False(letGo.IsCompleted);
        finish.Set();
        await letGo;
        await warming;

        Assert.Equal(1, model.Closed);
    }
}
