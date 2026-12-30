using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

// The rules around the voice model that hold without the model: what is checked before the native code is touched.
public sealed class SupertonicEngineTests : IDisposable
{
    private static readonly string[] Files =
    [
        "duration_predictor.int8.onnx", "text_encoder.int8.onnx", "vector_estimator.int8.onnx", "vocoder.int8.onnx",
        "tts.json", "unicode_indexer.bin", "voice.bin",
    ];

    private readonly string _folder = Directory.CreateTempSubdirectory("voicedesk-voice-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Fill()
    {
        foreach (string file in Files) File.WriteAllText(Path.Combine(_folder, file), "x");
    }

    [Fact]
    public void Making_the_engine_loads_nothing_and_letting_go_of_it_is_fine()
    {
        var engine = new SupertonicEngine(Path.Combine(_folder, "not there"));
        engine.Dispose();
        engine.Dispose();
    }

    [Theory]
    [InlineData("duration_predictor.int8.onnx")]
    [InlineData("text_encoder.int8.onnx")]
    [InlineData("vector_estimator.int8.onnx")]
    [InlineData("vocoder.int8.onnx")]
    [InlineData("tts.json")]
    [InlineData("unicode_indexer.bin")]
    [InlineData("voice.bin")]
    public void A_file_that_is_missing_or_empty_is_named_before_the_model_is_loaded(string file)
    {
        Fill();
        using var engine = new SupertonicEngine(_folder);

        File.WriteAllText(Path.Combine(_folder, file), "");
        Assert.Contains(file, Assert.Throws<InvalidDataException>(engine.Warm).Message);

        File.Delete(Path.Combine(_folder, file));
        string missing = Assert.Throws<FileNotFoundException>(engine.Warm).Message;
        Assert.Contains(file, missing);
        Assert.Contains("natural voice", missing);
        Assert.Contains(file, Assert.Throws<FileNotFoundException>(() => engine.Make("Hello.", "en", CancellationToken.None)).Message);
    }

    [Theory]
    [InlineData(0, 1f)]
    [InlineData(-1, 1f)]
    [InlineData(1, 0f)]
    [InlineData(1, -1f)]
    [InlineData(1, float.NaN)]
    [InlineData(1, float.PositiveInfinity)]
    public void A_voice_or_speed_that_cannot_be_is_refused(int voice, float speed) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SupertonicEngine(_folder, voice, speed));

    [Fact]
    public void A_stop_that_came_before_the_start_loads_nothing()
    {
        using var engine = new SupertonicEngine(_folder);
        Assert.Throws<OperationCanceledException>(() => engine.Make("Hello.", "en", new CancellationToken(true)));
    }

    [Fact]
    public void It_speaks_English_and_Russian_only()
    {
        using ISpeechEngine engine = new SupertonicEngine(_folder);
        Assert.True(engine.Speaks("en") && engine.Speaks("ru"));
        Assert.False(engine.Speaks("de"));
    }
}
