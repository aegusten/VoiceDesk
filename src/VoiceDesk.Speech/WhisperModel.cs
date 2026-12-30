using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;

namespace VoiceDesk.Speech;

/// <summary>
/// The speech model (Whisper, through Whisper.net), loaded once and kept in memory.
/// It runs on the graphics card through Vulkan, and on the processor when the card cannot take it.
/// </summary>
internal sealed class WhisperModel : ISpeechModel
{
    /// <summary>The library keeps its log and its choice of native part for the whole process, so models load one at a time.</summary>
    private static readonly object Loading = new();

    /// <summary>
    /// How many threads the processor gets: one for each core, taking two threads to a core.
    /// Measured on 8 cores with a 2.5 second clip: 29 s with the 4 threads the library takes by itself,
    /// 22 s with 6, 18.5 s with 8 and 17 s with 12.
    /// </summary>
    private static readonly int ProcessorThreads = Math.Max(1, Environment.ProcessorCount / 2);

    private readonly WhisperFactory _factory;
    private readonly WhisperProcessor _processor;

    private WhisperModel(WhisperFactory factory, WhisperProcessor processor, SpeechRuntime runtime)
    {
        _factory = factory;
        _processor = processor;
        Runtime = runtime;
    }

    public SpeechRuntime Runtime { get; }

    /// <summary>Loads the model file. This takes seconds, so it is not for a thread that draws a window.</summary>
    /// <param name="graphicsCard">False keeps the model on the processor.</param>
    /// <param name="card">The number of the graphics card, for a PC with more than one.</param>
    /// <exception cref="FileNotFoundException">The file is not there. The message is plain and names the path.</exception>
    /// <exception cref="InvalidDataException">The file is not a speech model. The message is plain and names the path.</exception>
    public static WhisperModel Load(string path, bool graphicsCard = true, int card = 0)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"The speech model file was not found: {path}", path);

        lock (Loading)
        {
            var lines = new List<string>();
            using IDisposable log = LogProvider.AddLogger((_, line) =>
            {
                if (line != null) lock (lines) lines.Add(line);
            });
            // Only the first load in a process picks the native part. The part with card support also runs on the processor.
            RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu];
            try
            {
                return CardFirst(graphicsCard, useCard => Open(path, useCard, card, lines));
            }
            catch (WhisperModelLoadException problem)
            {
                throw new InvalidDataException(
                    $"The speech model could not be loaded. The file may be damaged or not a speech model: {path}", problem);
            }
        }
    }

    /// <summary>
    /// Loads on the graphics card when that is wanted, and on the processor when the card fails.
    /// When both fail, the error of the processor is the one that is told.
    /// </summary>
    internal static T CardFirst<T>(bool card, Func<bool, T> load)
    {
        if (card)
        {
            try
            {
                return load(true);
            }
            catch (Exception)
            {
                // Whatever went wrong on the card, the processor gets a try.
            }
        }
        return load(false);
    }

    /// <summary>
    /// True when the load log says that the model went to the graphics card. The native part with card support
    /// also loads when the card is not there, and then quietly uses the processor.
    /// </summary>
    /// <param name="cardLibrary">Whether the native part with card support is the one in use. It decides when the log says nothing.</param>
    internal static bool OnCard(IEnumerable<string> log, bool cardLibrary)
    {
        // The line reads "whisper_model_load:      Vulkan0 total size =  1623.92 MB", with CPU in place of Vulkan0 on the processor.
        string[] sizes = log.Where(line => line.Contains("total size")).ToArray();
        return sizes.Length == 0 ? cardLibrary : sizes.Any(line => line.Contains("Vulkan"));
    }

    public async Task<(string Text, string Language)> AskAsync(float[] samples, string? language, CancellationToken stop)
    {
        _processor.ChangeLanguage(language ?? "auto");
        var text = new StringBuilder();
        string found = language ?? "";
        await foreach (SegmentData segment in _processor.ProcessAsync(samples, stop).ConfigureAwait(false))
        {
            text.Append(segment.Text);
            if (found.Length == 0) found = segment.Language;
        }
        return (text.ToString(), found);
    }

    public string Pick(float[] samples, string[] among)
    {
        var (language, _) = _processor.DetectLanguageWithProbability(samples, among);
        return language ?? among[0];
    }

    public async ValueTask DisposeAsync()
    {
        // Waits for a pass that was stopped in the middle: the library ends the wait for it at once, but the pass
        // still runs for a moment, and the plain Dispose of the library refuses while it does.
        await _processor.DisposeAsync().ConfigureAwait(false);
        _factory.Dispose();
    }

    /// <summary>One try at loading, on the card or on the processor. The log of the library tells where the model went.</summary>
    private static WhisperModel Open(string path, bool useCard, int card, List<string> log)
    {
        lock (log) log.Clear();
        WhisperFactory factory = WhisperFactory.FromPath(path, new WhisperFactoryOptions { UseGpu = useCard, GpuDevice = card });
        try
        {
            string[] seen;
            lock (log) seen = log.ToArray();
            bool onCard = useCard && OnCard(seen, RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan);

            // The model finds the language itself. No context: every recording is a command of its own.
            WhisperProcessorBuilder builder = factory.CreateBuilder().WithLanguage("auto").WithNoContext();
            if (!onCard) builder = builder.WithThreads(ProcessorThreads);
            return new WhisperModel(factory, builder.Build(), onCard ? SpeechRuntime.GraphicsCard : SpeechRuntime.Processor);
        }
        catch
        {
            factory.Dispose();
            throw;
        }
    }
}
