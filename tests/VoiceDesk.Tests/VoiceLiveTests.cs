using System.Diagnostics;
using System.Text.RegularExpressions;
using VoiceDesk.Speech;
using Xunit.Abstractions;

namespace VoiceDesk.Tests;

/// <summary>A live test that needs the natural voice and the speech model. Skipped with a plain message while one is not there.</summary>
public sealed class VoiceFactAttribute : FactAttribute
{
    public VoiceFactAttribute() => Skip = Missing!;

    internal static string? Missing =>
        !Directory.Exists(SupertonicEngine.DefaultFolder) ? $"The natural voice is not there yet: {SupertonicEngine.DefaultFolder}"
        : !File.Exists(SpeechLiveTests.ModelPath) ? $"The speech model file is not there yet: {SpeechLiveTests.ModelPath}"
        : null;
}

/// <summary>The same for a test with several texts.</summary>
public sealed class VoiceTheoryAttribute : TheoryAttribute
{
    public VoiceTheoryAttribute() => Skip = VoiceFactAttribute.Missing!;
}

// The real natural voice, spoken into memory and heard from memory by the real speech model.
// No loudspeaker and no microphone is opened.
public sealed class VoiceLiveTests(ITestOutputHelper output, VoiceLiveTests.Parts parts) : IClassFixture<VoiceLiveTests.Parts>
{
    public sealed class Parts : IAsyncLifetime
    {
        public readonly SupertonicEngine Engine = new();
        public readonly SpeechLiveTests.Ears Ears = new();
        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            Engine.Dispose();
            await Ears.DisposeAsync();
        }
    }

    /// <summary>The words alone: no case, no signs, and the two Russian letters that are written for each other as one.</summary>
    private static string Bare(string text) =>
        string.Join(' ', new string(text.ToLowerInvariant().Replace('ё', 'е').Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private Clip Make(string text, string language)
    {
        var watch = Stopwatch.StartNew();
        Clip clip = parts.Engine.Make(text, language, CancellationToken.None);
        output.WriteLine(FormattableString.Invariant(
            $"{clip.Rate} Hz, {(double)clip.Samples.Length / clip.Rate:0.0} s of sound made in {watch.Elapsed.TotalSeconds:0.00} s"));
        return clip;
    }

    private async Task<Heard> Hear(Clip clip)
    {
        Heard heard = await parts.Ears.Listener.HearAsync(Sound.Resample(clip.Samples, clip.Rate));
        output.WriteLine($"heard ({heard.Language}): {heard.Text} {heard.Problem}");
        Assert.Null(heard.Problem);
        return heard;
    }

    [VoiceFact]
    [Trait("Category", "Speech")]
    public async Task An_English_and_a_Russian_sentence_come_back_word_for_word()
    {
        foreach (var (text, language) in new[]
        {
            ("I opened your notes and wrote the three points you asked for.", "en"),
            ("Я открыла заметки и записала три пункта.", "ru"),
        })
        {
            Heard heard = await Hear(Make(text, language));
            Assert.Equal(language, heard.Language);
            Assert.Equal(Bare(text).Replace("three", "3").Replace("три", "3"), Bare(heard.Text).Replace("three", "3").Replace("три", "3"));
        }
    }

    /// <summary>After the text comes what has to be heard in it. Signs and case do not count.</summary>
    [VoiceTheory]
    [Trait("Category", "Speech")]
    [InlineData("The meeting is on March 14 at 3:30 PM.", "14", "30")]
    [InlineData("I will call Anna Petrova and Michael.", "anna petrova", "michael")]
    [InlineData("It costs 1,250 dollars.", "1250")]
    [InlineData("The total is 48,930.", "48930")]
    [InlineData("I saved it as report.xlsx in Documents.", "report xlsx")]
    [InlineData("The file is notes.txt.", "notes txt")]
    [InlineData("Go to github.com and click Sign in.", "github com")]
    [InlineData("Press Alt+F4 now.", "alt f4")]
    [InlineData("Это стоит 1250 рублей.", "1250")]
    [InlineData("Всего 48930 писем.", "48930")]
    [InlineData("Готово на 45%.", "готово на 45")]
    [InlineData("Я сохранила файл report.xlsx в документах.", "report xlsx", "документах")]
    [InlineData("Файл называется notes.txt.", "notes txt")]
    [InlineData("Письмо для Анны Петровой и Михаила готово.", "анны петровой", "михаила")]
    [InlineData("Закройте документ и откройте браузер.", "закройте документ", "откройте браузер")]
    public async Task Names_numbers_and_file_names_can_be_understood(string text, params string[] expected)
    {
        Sentence sentence = Assert.Single(Sentences.Split(text));
        string said = SpokenForms.For(sentence.Text, sentence.Language);
        output.WriteLine("said: " + said);
        Heard heard = await Hear(Make(said, sentence.Language));
        // The listener writes a long number as 1,250 or 1 250.
        string words = Bare(Regex.Replace(heard.Text, @"(?<=\d)[, ](?=\d{3}\b)", ""));
        Assert.All(expected, part => Assert.Contains(part, words));
    }
}
