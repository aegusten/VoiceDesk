using System.Speech.Synthesis;
using VoiceDesk.Core;

namespace VoiceDesk.Speech;

/// <summary>
/// Speaks with the voices that ship with Windows: one for English text and one for Russian text.
/// Safe to call from any thread. Nothing is opened until the first sentence is spoken.
/// </summary>
/// <remarks>
/// Sentences wait in a line of our own and one thread speaks them, one at a time. The line of Windows itself
/// cannot be used: measured on this PC, a sentence in its line is spoken by the voice that is picked when its
/// turn comes, not when it was added, and picking a voice waits until the sentence being spoken has ended.
/// </remarks>
public sealed class WindowsVoice : ISpeakingVoice, IDisposable
{
    private readonly string _english;
    private readonly string _russian;
    private readonly Action<SpeechSynthesizer> _output;

    private readonly object _gate = new();
    private readonly Queue<string> _waiting = new();
    private Thread? _talker;
    private SpeechSynthesizer? _speaker;
    private bool _disposed;

    /// <param name="english">The name of the voice for English text, such as "Microsoft Zira Desktop".</param>
    /// <param name="russian">The name of the voice for text with Cyrillic letters, such as "Microsoft Irina Desktop".</param>
    public WindowsVoice(string english, string russian)
        : this(english, russian, speaker => speaker.SetOutputToDefaultAudioDevice()) { }

    /// <summary>For tests: where the sound goes. They send it into nothing.</summary>
    internal WindowsVoice(string english, string russian, Action<SpeechSynthesizer> output)
    {
        _english = english;
        _russian = russian;
        _output = output;
    }

    /// <summary>Raised when a sentence could not be spoken, so the app can show why it stays silent.</summary>
    public event Action<Exception>? Failed;

    /// <summary>
    /// Raised on a thread of the pool when it starts or stops being about to make sound. Read
    /// <see cref="Speaking"/> in the handler: two of these may arrive in either order.
    /// </summary>
    public event Action? SpeakingChanged;

    /// <summary>True from the moment a text is taken until the last one has been spoken or hushed.</summary>
    public bool Speaking => _speaking;

    private volatile bool _speaking;

    private void Speaks(bool on)
    {
        if (_speaking == on) return;
        _speaking = on;
        Task.Run(() => SpeakingChanged?.Invoke());
    }

    /// <summary>Speaks without waiting for the end. A new sentence waits for the one before it. Empty text does nothing.</summary>
    public void Say(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (_gate)
        {
            if (_disposed) return;
            _waiting.Enqueue(text);
            Speaks(true);
            if (_talker == null)
            {
                _talker = new Thread(Talk) { IsBackground = true, Name = "VoiceDesk voice" };
                _talker.Start();
            }
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Stops talking at once and drops what was waiting.</summary>
    public void Hush()
    {
        lock (_gate)
        {
            _waiting.Clear();
            _speaker?.SpeakAsyncCancelAll();
        }
    }

    /// <summary>
    /// The same speech as a WAV in memory instead of the loudspeaker. For tests and for nothing else.
    /// Empty text gives no bytes.
    /// </summary>
    public byte[] ToWav(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        using var speaker = new SpeechSynthesizer();
        using var wav = new MemoryStream();
        speaker.SetOutputToWaveStream(wav);
        string standard = speaker.Voice.Name;
        Choose(speaker, text, standard);
        speaker.Speak(new Prompt(text));
        // The sizes in the head of the WAV are only written when the stream is let go.
        speaker.SetOutputToNull();
        return wav.ToArray();
    }

    public void Dispose()
    {
        Thread? talker;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _waiting.Clear();
            _speaker?.SpeakAsyncCancelAll();
            talker = _talker;
            Monitor.PulseAll(_gate);
        }
        talker?.Join(2000);
    }

    /// <summary>
    /// The installed voice for a text: the Russian one when the text holds Cyrillic letters, else the English one.
    /// When the wanted voice is not installed, any installed voice of that language is taken.
    /// Null when there is none: then the default voice of Windows speaks.
    /// </summary>
    /// <remarks>
    /// The name has to match as a whole. Windows lists "Microsoft Irina" next to "Microsoft Irina Desktop",
    /// and its own search by name takes one for the other.
    /// </remarks>
    internal static string? Pick(string text, string english, string russian, IReadOnlyList<(string Name, string Language)> installed)
    {
        bool cyrillic = Words.HasCyrillic(text);
        string wanted = cyrillic ? russian : english;
        string code = cyrillic ? "ru" : "en";

        foreach (var voice in installed)
            if (voice.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return voice.Name;

        foreach (var voice in installed)
            if (voice.Language.Equals(code, StringComparison.OrdinalIgnoreCase)
                || voice.Language.StartsWith(code + "-", StringComparison.OrdinalIgnoreCase)) return voice.Name;

        return null;
    }

    /// <summary>Sets the voice for this text. The loudspeaker and <see cref="ToWav"/> both come through here.</summary>
    /// <param name="standard">The default voice of Windows, for when no voice of the language is installed.</param>
    private void Choose(SpeechSynthesizer speaker, string text, string standard)
    {
        var installed = speaker.GetInstalledVoices()
            .Where(voice => voice.Enabled)
            .Select(voice => (voice.VoiceInfo.Name, voice.VoiceInfo.Culture.Name))
            .ToList();
        // By its exact name. A voice named inside the text to speak is searched loosely by Windows and can come out as another one.
        speaker.SelectVoice(Pick(text, _english, _russian, installed) ?? standard);
    }

    /// <summary>The talking thread: takes the sentences from the line and speaks them one at a time.</summary>
    private void Talk()
    {
        SpeechSynthesizer? speaker = null;
        Exception? failure = null;
        try
        {
            // Made on this thread, which has no window: so the news that a sentence has ended never waits for a busy window.
            speaker = new SpeechSynthesizer();
            _output(speaker);
            string standard = speaker.Voice.Name;
            speaker.SpeakCompleted += (_, done) =>
            {
                if (done.Error != null && !done.Cancelled) Tell(done.Error);
                lock (_gate) Monitor.PulseAll(_gate);
            };

            Prompt? current = null;
            lock (_gate)
            {
                _speaker = speaker;
                while (!_disposed)
                {
                    if (_waiting.Count == 0 || current is { IsCompleted: false })
                    {
                        if (_waiting.Count == 0 && current is null or { IsCompleted: true }) Speaks(false);
                        // Woken by Say, by the end of a sentence and by Dispose. The limit is only a safety net.
                        Monitor.Wait(_gate, 200);
                        continue;
                    }
                    // Still under the lock, so Hush cannot slip in between taking a sentence and starting it.
                    string text = _waiting.Dequeue();
                    Choose(speaker, text, standard);
                    current = new Prompt(text);
                    speaker.SpeakAsync(current);
                }
            }
        }
        catch (Exception problem)
        {
            // A voice that cannot speak must not take the whole app down with it.
            failure = problem;
        }

        // Clear the place first and tell after, so a Say that answers the problem starts a fresh thread and tries again.
        lock (_gate)
        {
            _speaker = null;
            _talker = null;
            Speaks(false);
            _waiting.Clear();
        }
        try
        {
            speaker?.Dispose();
        }
        catch (Exception problem)
        {
            failure ??= problem;
        }
        if (failure != null) Tell(failure);
    }

    /// <summary>Tells the app about a problem from another thread, so its code never runs inside our lock.</summary>
    private void Tell(Exception problem) => Task.Run(() => Failed?.Invoke(problem));
}
