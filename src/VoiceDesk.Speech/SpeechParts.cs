namespace VoiceDesk.Speech;

/// <summary>Speech with one channel: samples from -1 to 1, and how many of them make a second.</summary>
public sealed record Clip(float[] Samples, int Rate)
{
    /// <summary>What is said in it, as it was written and as it is spoken, so its echo can be told from the person. May be empty.</summary>
    public string Words { get; init; } = "";
}

/// <summary>
/// Makes speech from text on this PC. <see cref="NaturalVoice"/> starts it, uses it and lets go of it on one thread.
/// </summary>
public interface ISpeechEngine : IDisposable
{
    /// <summary>Gets ready for the first sentence. Called once before it. When this throws, the engine is let go and not used.</summary>
    void Warm() { }

    /// <summary>False sends sentences in this language, "en" or "ru", to the other voice without calling it a fault.</summary>
    bool Speaks(string language) => true;

    /// <summary>Makes one sentence and comes back when all of it is there. When it is stopped, what it gives back is thrown away.</summary>
    /// <param name="language">"en" or "ru".</param>
    Clip Make(string sentence, string language, CancellationToken stop);
}

/// <summary>Where the sound goes.</summary>
public interface IPlayer
{
    /// <summary>Plays a clip and comes back when it has ended. When stopped it is silent at once and comes back without an error.</summary>
    void Play(Clip clip, CancellationToken stop);
}

/// <summary>A voice that also tells when it makes sound, so the microphone and the next voice can wait for it.</summary>
public interface ISpeakingVoice : Core.IVoice
{
    /// <summary>True from the moment a text is taken until the last one has been spoken or hushed.</summary>
    bool Speaking { get; }

    /// <summary>Raised when <see cref="Speaking"/> may have changed. Read it in the handler.</summary>
    event Action? SpeakingChanged;
}
