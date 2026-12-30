using System.Text.Json;
using VoiceDesk.Local;
using Xunit.Abstractions;

namespace VoiceDesk.Tests;

/// <summary>A test that needs the real model. It is skipped, with the reason, while a file is missing.</summary>
public sealed class LocalModelFactAttribute : FactAttribute
{
    public LocalModelFactAttribute()
    {
        Skip = LocalLiveTests.Settings().Missing();
    }
}

/// <summary>
/// The real model on the real graphics card. Not part of the plain run: it needs about 6 GB of files
/// and most of the card. Run it with: dotnet test tests/VoiceDesk.Tests --filter "Category=Model".
/// The pictures are made here. No screen is captured and no mouse is moved.
/// </summary>
[Trait("Category", "Model")]
public class LocalLiveTests
{
    private readonly ITestOutputHelper _output;

    public LocalLiveTests(ITestOutputHelper output) => _output = output;

    /// <summary>
    /// The files are looked for under the folder that holds VoiceDesk.sln (models and tools\llama),
    /// or under VOICEDESK_ROOT when that is set.
    /// </summary>
    internal static LocalSettings Settings()
    {
        string? root = Environment.GetEnvironmentVariable("VOICEDESK_ROOT");
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); root == null && folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "VoiceDesk.sln"))) root = folder.FullName;
        return LocalSettings.In(root ?? AppContext.BaseDirectory);
    }

    /// <summary>A white picture with one black square, so there is exactly one thing to point at.</summary>
    private static Picture Square(int width, int height, int left, int top, int size)
    {
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, (byte)255);
        for (int y = top; y < top + size; y++)
        {
            for (int x = left; x < left + size; x++)
            {
                int at = (y * width + x) * 4;
                pixels[at] = pixels[at + 1] = pixels[at + 2] = 0;
            }
        }
        return PictureCodec.Jpeg(new Frame(width, height, pixels), 80);
    }

    private void Report(string what, BrainTurn turn) => _output.WriteLine(
        $"{what}: {turn.Use.Seconds:0.0} s, {turn.Use.TokensIn} tokens in, {turn.Use.CacheRead} reused, {turn.Use.TokensOut} out. Text: {turn.Text}");

    [LocalModelFact]
    public async Task The_real_model_clicks_inside_the_square_it_is_shown()
    {
        // This is the check of the grid: a model that pointed in pixels of its own resized picture,
        // and not from 0 to 1000, would land outside the square.
        const int left = 800, top = 300, size = 200;
        using var brain = new LocalBrain(Settings());
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(6));

        Assert.Null(await brain.StartAsync(limit.Token));
        BrainTurn turn = await brain.NextAsync(
            new BrainInput(Array.Empty<CallAnswer>(), "Click the black square.", Square(1280, 720, left, top, size)), limit.Token);
        Report("first step", turn);

        BrainCall call = Assert.Single(turn.Calls);
        Assert.Equal("left_click", call.Name);
        JsonElement point = call.Input["coordinate"];
        Assert.InRange(point[0].GetInt32(), left, left + size);
        Assert.InRange(point[1].GetInt32(), top, top + size);

        // A second step, to see what a round costs once the rules are already in the program's memory.
        BrainTurn second = await brain.NextAsync(new BrainInput(
            new[] { new CallAnswer(call.Id, true, "OK", null, false) }, null, Square(1280, 720, 100, 100, size)), limit.Token);
        Report("second step", second);
    }

    [LocalModelFact]
    public async Task The_real_model_answers_in_russian_when_asked_in_russian()
    {
        using var brain = new LocalBrain(Settings());
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(6));

        BrainTurn turn = await brain.NextAsync(
            new BrainInput(Array.Empty<CallAnswer>(), "Что ты видишь на экране? Ответь одним предложением.", Square(1280, 720, 400, 200, 200)), limit.Token);
        Report("question", turn);

        Assert.Empty(turn.Calls);
        Assert.Contains(turn.Text, c => c is >= '\u0400' and <= '\u04FF');
    }
}
