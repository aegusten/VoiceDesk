using VoiceDesk.App;
using VoiceDesk.Core;

namespace VoiceDesk.Tests;

/// <summary>The small helpers of the app's start: where the downloaded files live, and the log of each step.</summary>
public class AppGlueTests
{
    [Fact]
    public void The_home_is_the_nearest_folder_above_the_program_that_has_models()
    {
        string home = Places.Home(@"D:\Desk\src\App\bin\Debug\net10.0-windows", folder => folder == @"D:\Desk\models", @"C:\Fallback");

        Assert.Equal(@"D:\Desk", home);
    }

    [Fact]
    public void The_programs_own_folder_counts_too()
    {
        string home = Places.Home(@"D:\Desk", folder => folder == @"D:\Desk\models", @"C:\Fallback");

        Assert.Equal(@"D:\Desk", home);
    }

    [Fact]
    public void With_no_models_folder_anywhere_the_fallback_is_the_home()
    {
        string home = Places.Home(@"D:\Desk\bin", _ => false, @"C:\Fallback");

        Assert.Equal(@"C:\Fallback", home);
    }

    [Theory]
    [InlineData("ggml-large-v3-turbo.bin", @"D:\Desk\models\ggml-large-v3-turbo.bin")]
    [InlineData(@"E:\Elsewhere\model.bin", @"E:\Elsewhere\model.bin")]
    public void A_bare_file_name_is_looked_for_in_models_and_a_full_path_is_kept(string setting, string expected)
    {
        Assert.Equal(expected, Places.InModels(@"D:\Desk", setting));
    }

    [Fact]
    public void Empty_paths_of_the_local_model_become_the_usual_places_and_set_ones_are_kept()
    {
        var local = new VoiceDesk.Local.LocalSettings { Model = @"E:\Elsewhere\model.gguf", Vision = "  " };

        Places.Fill(local, @"D:\Desk");

        Assert.Equal(@"D:\Desk\tools\llama\llama-server.exe", local.Runner);
        Assert.Equal(@"E:\Elsewhere\model.gguf", local.Model);
        Assert.Equal(@"D:\Desk\models\" + VoiceDesk.Local.LocalSettings.VisionFile, local.Vision);
    }

    [Theory]
    [InlineData("quit", true)]
    [InlineData(" Exit ", true)]
    [InlineData("Выход", true)]
    [InlineData("quit the browser", false)]
    [InlineData("", false)]
    public void Only_the_bare_word_closes_VoiceDesk(string words, bool closes)
    {
        Assert.Equal(closes, Places.IsQuit(words));
    }

    [Fact]
    public async Task Every_round_with_the_brain_leaves_one_line_with_time_tokens_and_calls()
    {
        var brain = new FakeBrain();
        brain.Turns.Enqueue(FakeBrain.Does(FakeBrain.Act("left_click", """{"coordinate": [1, 2]}"""), FakeBrain.Act("type", """{"text": "made-up words"}""")));
        var lines = new List<string>();
        var logged = new StepLog(brain, lines.Add, () => new DateTime(2026, 12, 27, 18, 0, 0));

        BrainTurn turn = await logged.NextAsync(new BrainInput(Array.Empty<CallAnswer>(), "do it", null), CancellationToken.None);

        Assert.Equal(2, turn.Calls.Count);
        string line = Assert.Single(lines);
        Assert.StartsWith("2026-12-27 18:00:00", line);
        Assert.Contains("calls=2", line);
        Assert.Contains("left_click,type", line);
        Assert.Contains("seconds=", line);
        Assert.Contains("in=", line);
    }

    [Fact]
    public async Task The_size_of_the_pictures_sent_is_logged_in_bytes()
    {
        var lines = new List<string>();
        var logged = new StepLog(new FakeBrain(), lines.Add);
        var screen = new Picture(new byte[1200], "image/jpeg", 1920, 1080);
        var zoomed = new Picture(new byte[300], "image/jpeg", 800, 600);
        var answers = new[] { new CallAnswer("call_1", true, "", zoomed, false), new CallAnswer("call_2", true, "OK", null, false) };

        await logged.NextAsync(new BrainInput(answers, null, screen), CancellationToken.None);

        Assert.Contains("pictures=1500", lines[0]);
    }

    [Fact]
    public async Task The_log_never_holds_what_was_said_or_typed()
    {
        var brain = new FakeBrain();
        brain.Turns.Enqueue(FakeBrain.Does(FakeBrain.Act("type", """{"text": "made-up words"}""")));
        var lines = new List<string>();
        var logged = new StepLog(brain, lines.Add);

        await logged.NextAsync(new BrainInput(Array.Empty<CallAnswer>(), "a private request", null), CancellationToken.None);

        Assert.DoesNotContain("made-up words", lines[0]);
        Assert.DoesNotContain("private request", lines[0]);
    }

    [Fact]
    public async Task A_log_that_cannot_be_written_does_not_break_the_round()
    {
        var brain = new FakeBrain();
        brain.Turns.Enqueue(FakeBrain.Says("done"));
        var logged = new StepLog(brain, _ => throw new IOException("the disk is full"));

        BrainTurn turn = await logged.NextAsync(new BrainInput(Array.Empty<CallAnswer>(), "hello", null), CancellationToken.None);

        Assert.Equal("done", turn.Text);
    }

    [Fact]
    public async Task A_round_that_fails_is_logged_and_still_fails()
    {
        var lines = new List<string>();
        var logged = new StepLog(new BrokenBrain(), lines.Add);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            logged.NextAsync(new BrainInput(Array.Empty<CallAnswer>(), "hello", null), CancellationToken.None));

        Assert.Contains("failed=InvalidOperationException", Assert.Single(lines));
    }

    [Fact]
    public void Forget_is_passed_on_and_logged()
    {
        var brain = new FakeBrain();
        var lines = new List<string>();
        var logged = new StepLog(brain, lines.Add);

        logged.Forget();

        Assert.Contains("fresh conversation", Assert.Single(lines));
    }

    private sealed class BrokenBrain : IBrain
    {
        public Task<BrainTurn> NextAsync(BrainInput input, CancellationToken stop) => throw new InvalidOperationException("no brain today");
        public void Forget() { }
    }
}
