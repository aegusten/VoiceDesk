using System.Collections;
using SherpaOnnx;

namespace VoiceDesk.Speech;

/// <summary>
/// Makes speech with the Supertonic 3 model on the processor: one voice for English and Russian.
/// Nothing is loaded until <see cref="Warm"/> or the first sentence. To be used from one thread at a time.
/// </summary>
public sealed class SupertonicEngine : ISpeechEngine
{
    public const string DefaultFolder = @"D:\VoiceDesk\models\voice\supertonic";

    /// <summary>How often the model goes over the sound to make it cleaner. More takes longer.</summary>
    private const int Steps = 8;

    private readonly string _folder;
    private readonly int _voice;
    private readonly float _speed;
    private OfflineTts? _model;
    private bool _disposed;

    /// <param name="folder">Where the seven files of the model are.</param>
    /// <param name="voice">The number of the voice as people count: the first one is 1.</param>
    /// <param name="speed">1 is the usual speed, more is faster.</param>
    public SupertonicEngine(string folder = DefaultFolder, int voice = 1, float speed = 1f)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(voice, 1);
        if (!float.IsFinite(speed) || speed <= 0) throw new ArgumentOutOfRangeException(nameof(speed), speed, "The speed has to be above 0.");
        _folder = folder;
        _voice = voice;
        _speed = speed;
    }

    public bool Speaks(string language) => language is "en" or "ru";

    /// <summary>Loads the model, so the first sentence does not have to wait for it.</summary>
    /// <exception cref="FileNotFoundException">A file of the model is missing. The message names it.</exception>
    public void Warm() => Model();

    /// <summary>Makes one sentence. A stop is seen between the parts the model makes, which for a short sentence is at its end.</summary>
    public Clip Make(string sentence, string language, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        OfflineTts model = Model();
        var wanted = new OfflineTtsGenerationConfig
        {
            Sid = _voice - 1,
            Speed = _speed,
            NumSteps = Steps,
            SilenceScale = 0.2f,
            Extra = new Hashtable { ["lang"] = language },
        };
        // The model needs a real one: 1 lets it go on, 0 stops it.
        OfflineTtsCallbackProgressWithArg goOn = (_, _, _, _) => stop.IsCancellationRequested ? 0 : 1;
        OfflineTtsGeneratedAudio sound = model.GenerateWithConfig(sentence, wanted, goOn);
        // The native code holds it without .NET knowing.
        GC.KeepAlive(goOn);
        try
        {
            stop.ThrowIfCancellationRequested();
            return new Clip(sound.Samples, sound.SampleRate);
        }
        finally
        {
            sound.Dispose();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _model?.Dispose();
        _model = null;
    }

    private OfflineTts Model()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_model != null) return _model;

        var config = new OfflineTtsConfig { MaxNumSentences = 1 };
        config.Model.Provider = "cpu";
        config.Model.NumThreads = 4;
        config.Model.Supertonic.DurationPredictor = Need("duration_predictor.int8.onnx");
        config.Model.Supertonic.TextEncoder = Need("text_encoder.int8.onnx");
        config.Model.Supertonic.VectorEstimator = Need("vector_estimator.int8.onnx");
        config.Model.Supertonic.Vocoder = Need("vocoder.int8.onnx");
        config.Model.Supertonic.TtsJson = Need("tts.json");
        config.Model.Supertonic.UnicodeIndexer = Need("unicode_indexer.bin");
        config.Model.Supertonic.VoiceStyle = Need("voice.bin");

        var model = new OfflineTts(config);
        if (_voice > model.NumSpeakers)
        {
            int voices = model.NumSpeakers;
            model.Dispose();
            throw new InvalidOperationException($"The natural voice has {voices} voices, so there is no voice {_voice}.");
        }
        return _model = model;
    }

    /// <summary>The path of a file of the model. Checked here, because the native code ends the whole app at an empty file.</summary>
    private string Need(string file)
    {
        string path = Path.Combine(_folder, file);
        if (!File.Exists(path)) throw new FileNotFoundException($"A file of the natural voice is missing: {path}", path);
        if (new FileInfo(path).Length == 0) throw new InvalidDataException($"A file of the natural voice is empty: {path}");
        return path;
    }
}
