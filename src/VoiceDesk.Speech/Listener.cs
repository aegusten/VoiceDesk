using System.Diagnostics;

namespace VoiceDesk.Speech;

/// <summary>What does the work of the speech model.</summary>
public enum SpeechRuntime { GraphicsCard, Processor }

/// <summary>What the listener made of one recording.</summary>
/// <param name="Text">The words that were spoken. Empty when nobody spoke, and when there is a problem.</param>
/// <param name="Language">The language of the words: "en" or "ru". Empty when there are no words.</param>
/// <param name="Seconds">How long the listening took, with the wait for the model when it was still loading.</param>
/// <param name="Problem">Why nothing could be heard, in plain words for the bar. Null when all went well.</param>
public sealed record Heard(string Text, string Language, double Seconds, string? Problem = null);

/// <summary>The speech model as the listener sees it. The tests put a made-up one here.</summary>
internal interface ISpeechModel : IAsyncDisposable
{
    SpeechRuntime Runtime { get; }

    /// <summary>The words in a clip and the language they are in. With no language given, the model finds it itself.</summary>
    Task<(string Text, string Language)> AskAsync(float[] samples, string? language, CancellationToken stop);

    /// <summary>The one of these languages that a clip is most likely in.</summary>
    string Pick(float[] samples, string[] among);
}

/// <summary>
/// Turns a recording into text and tells its language, English or Russian.
/// The speech model is loaded once, on the first <see cref="WarmAsync"/> or <see cref="HearAsync"/>, and stays in memory.
/// Safe to call from any thread. No call waits on the thread it came from, and no problem is thrown:
/// it comes back as plain text. Only a stop asked through the caller's own token ends in OperationCanceledException.
/// </summary>
public sealed class Listener : IAsyncDisposable
{
    public const string DefaultModelPath = @"D:\VoiceDesk\models\ggml-large-v3-turbo.bin";

    private const string Closed = "The listener is closed.";

    private static readonly string[] Languages = ["en", "ru"];

    private readonly Func<ISpeechModel> _load;

    // The lock guards the load and the closing. The semaphore lets one clip at a time into the model.
    private readonly object _gate = new();
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private Task<ISpeechModel>? _loading;
    private volatile ISpeechModel? _model;
    private volatile bool _closed;
    private int _asked;

    /// <param name="modelPath">The speech model file, from the settings.</param>
    /// <param name="graphicsCard">False keeps the model on the processor. True tries the graphics card first.</param>
    /// <param name="card">The number of the graphics card, for a PC with more than one.</param>
    public Listener(string modelPath = DefaultModelPath, bool graphicsCard = true, int card = 0)
        : this(() => Ready(WhisperModel.Load(modelPath, graphicsCard, card))) { }

    /// <summary>
    /// Lets the model hear one second of nothing. The first hearing after a load is seconds slower than
    /// the later ones, and that wait must not fall on the first thing the person says.
    /// </summary>
    private static ISpeechModel Ready(ISpeechModel model)
    {
        try
        {
            model.AskAsync(new float[Sound.Rate], "en", CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Then the first real hearing says what is wrong.
        }
        return model;
    }

    /// <summary>For tests: how the speech model is loaded.</summary>
    internal Listener(Func<ISpeechModel> load) => _load = load;

    /// <summary>Whether the graphics card or the processor does the work. Null as long as the model is not loaded.</summary>
    public SpeechRuntime? Runtime => _model?.Runtime;

    /// <summary>How many times the model was asked so far. Silent clips do not count.</summary>
    internal int Asked => Volatile.Read(ref _asked);

    /// <summary>
    /// Loads the speech model ahead of the first recording, so that one does not have to wait for it.
    /// Gives null when the model is ready, else the problem in plain words. A load that failed is tried again by the next call.
    /// </summary>
    public async Task<string?> WarmAsync()
    {
        try
        {
            await Model().ConfigureAwait(false);
            return null;
        }
        catch (Exception problem)
        {
            return _closed ? Closed : NotLoaded(problem);
        }
    }

    /// <summary>
    /// The words in a recording of 16 kHz samples, as <see cref="Recorder.Stop"/> gives them.
    /// A recording without sound gives empty text, and the model is not asked.
    /// </summary>
    /// <param name="spoken">
    /// True for an utterance of <see cref="LiveEar"/>: that somebody spoke is already known. A short "stop" is loud
    /// for only 100 ms, so by its <see cref="Sound.Loudness"/> it would be taken for silence.
    /// </param>
    /// <exception cref="OperationCanceledException">The stop was asked.</exception>
    public Task<Heard> HearAsync(float[] samples, CancellationToken stop = default, bool spoken = false) =>
        // On a thread of the pool from the first step on, so a window that asks is never held up.
        Task.Run(() => Hear(samples ?? [], stop, spoken));

    /// <summary>
    /// Ends the hearing that is under way and lets the model go. It waits for a load that is still running.
    /// There is no plain Dispose: a model that was stopped in the middle is still busy for a moment and can only be let go by waiting.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
        }
        _closing.Cancel();
        // The gate is taken for good, so nothing gets into a model that is gone.
        await _one.WaitAsync().ConfigureAwait(false);

        Task<ISpeechModel>? loading;
        lock (_gate) loading = _loading;
        if (loading == null) return;
        ISpeechModel model;
        try
        {
            model = await loading.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A model that never loaded leaves nothing to let go.
            return;
        }
        await model.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<Heard> Hear(float[] samples, CancellationToken stop, bool spoken)
    {
        var watch = Stopwatch.StartNew();
        Heard Nothing(string? problem = null) => new("", "", watch.Elapsed.TotalSeconds, problem);

        stop.ThrowIfCancellationRequested();
        if (_closed) return Nothing(Closed);

        // The model cannot tell silence from speech: it makes up words for a clip without any.
        double loudness = Sound.Loudness(samples);
        if (samples.Length == 0 || !spoken && Sound.IsSilent(samples) || !double.IsFinite(loudness)) return Nothing();
        bool faint = loudness < Sound.FaintBelow;

        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, _closing.Token);
        try
        {
            await _one.WaitAsync(either.Token).ConfigureAwait(false);
            try
            {
                ISpeechModel model;
                try
                {
                    model = await Model().WaitAsync(either.Token).ConfigureAwait(false);
                }
                catch (Exception problem) when (!_closed && problem is not OperationCanceledException)
                {
                    return Nothing(NotLoaded(problem));
                }

                var (said, language) = await Ask(model, samples, null, either.Token).ConfigureAwait(false);
                string text = Words.Tidy(said, faint);
                if (text.Length > 0 && !Languages.Contains(language))
                {
                    // The model took the words for a third language. It hears them again as the likelier of the two.
                    language = model.Pick(samples, Languages);
                    (said, _) = await Ask(model, samples, language, either.Token).ConfigureAwait(false);
                    text = Words.Tidy(said, faint);
                }
                return text.Length == 0 ? Nothing() : new Heard(text, language, watch.Elapsed.TotalSeconds);
            }
            finally
            {
                _one.Release();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception) when (_closed)
        {
            return Nothing(Closed);
        }
        catch (Exception problem)
        {
            return Nothing($"The speech could not be turned into text: {problem.Message}");
        }
    }

    private async Task<(string Text, string Language)> Ask(ISpeechModel model, float[] samples, string? language, CancellationToken stop)
    {
        Interlocked.Increment(ref _asked);
        var answer = await model.AskAsync(samples, language, stop).ConfigureAwait(false);
        // A model that did not notice the stop must not hide it.
        stop.ThrowIfCancellationRequested();
        return answer;
    }

    /// <summary>The loaded model. The load starts with the first call and is shared by all of them.</summary>
    private Task<ISpeechModel> Model()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_loading == null || _loading.IsFaulted)
            {
                _loading = Task.Run(() =>
                {
                    ISpeechModel model = _load();
                    _model = model;
                    return model;
                });
            }
            return _loading;
        }
    }

    private static string NotLoaded(Exception problem) =>
        // The loader writes these two in plain words, with the path of the file.
        problem is FileNotFoundException or InvalidDataException
            ? problem.Message
            : $"The speech model could not be loaded: {problem.Message}";
}
