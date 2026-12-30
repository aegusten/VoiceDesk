using VoiceDesk.Claude;
using Xunit.Abstractions;

namespace VoiceDesk.Tests;

/// <summary>
/// A test that talks to the real Claude Code on the person's plan. It runs only when asked for with
/// VOICEDESK_CODE_LIVE=1, and it needs the profile folder of VoiceDesk to be signed in.
/// </summary>
public sealed class CodeLiveFactAttribute : FactAttribute
{
    public const string Switch = "VOICEDESK_CODE_LIVE";

    public CodeLiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Switch) != "1")
            Skip = $"Set {Switch}=1 to run this on the real Claude Code. It uses the plan of the person.";
    }
}

/// <summary>The same for a trial with several inputs.</summary>
public sealed class CodeLiveTheoryAttribute : TheoryAttribute
{
    public CodeLiveTheoryAttribute() => Skip = new CodeLiveFactAttribute().Skip;
}

/// <summary>
/// The picture the live test shows the brain in place of the real screen: a light background with
/// one red square. It is filled in by hand. Nothing looks at the real screen.
/// </summary>
internal static class CodeTestScreen
{
    public const int Width = 1920, Height = 1080, Side = 80;

    /// <param name="left">The left edge of the square. Below 0: no square.</param>
    /// <param name="top">The top edge of the square.</param>
    public static Picture Draw(int left, int top)
    {
        var pixels = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                bool red = left >= 0 && x >= left && x < left + Side && y >= top && y < top + Side;
                int at = (y * Width + x) * 4;
                pixels[at] = red ? (byte)20 : (byte)241;
                pixels[at + 1] = red ? (byte)20 : (byte)238;
                pixels[at + 2] = red ? (byte)230 : (byte)236;
                pixels[at + 3] = 255;
            }
        }

        return PictureCodec.Jpeg(new Frame(Width, Height, pixels), 80);
    }
}

public class CodeLiveTests(ITestOutputHelper output)
{
    private const int Left = 1460, Top = 760;

    [Fact]
    public void The_picture_for_the_live_test_is_a_jpeg_of_the_size_the_brain_gets()
    {
        Picture picture = CodeTestScreen.Draw(Left, Top);

        Assert.Equal((CodeTestScreen.Width, CodeTestScreen.Height, "image/jpeg"), (picture.Width, picture.Height, picture.MediaType));
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, picture.Bytes[..2]);
        Assert.NotEqual(CodeTestScreen.Draw(-1, -1).Bytes, picture.Bytes);
    }

    /// <summary>
    /// One whole command on the real child: words and a picture in, a click on the red square out, the
    /// answers back, the final words out. The mouse is never moved: every action is answered with OK.
    /// </summary>
    [CodeLiveFact]
    [Trait("Category", "Model")]
    public async Task The_real_child_clicks_the_red_square_and_says_that_it_is_done()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using var brain = new CodeBrain(new CodeOptions { Model = "haiku", Effort = "low" });
        Picture after = CodeTestScreen.Draw(-1, -1);

        BrainTurn turn = await brain.NextAsync(
            new BrainInput([], "Click the middle of the red square once. Then tell me in one short sentence that it is done.", CodeTestScreen.Draw(Left, Top)),
            limit.Token);
        Say(turn);

        BrainCall click = turn.Calls.First(call => call.Name == "left_click");
        int x = click.Input["coordinate"][0].GetInt32();
        int y = click.Input["coordinate"][1].GetInt32();
        Assert.InRange(x, Left, Left + CodeTestScreen.Side - 1);
        Assert.InRange(y, Top, Top + CodeTestScreen.Side - 1);

        for (int round = 1; turn.Calls.Count > 0; round++)
        {
            Assert.True(round <= 4, "The brain keeps acting on a screen that has nothing left to click.");
            BrainTurn asked = turn;
            CallAnswer[] answers = asked.Calls
                .Select((call, at) => new CallAnswer(call.Id, true, "OK", at == asked.Calls.Count - 1 ? after : null, false))
                .ToArray();
            turn = await brain.NextAsync(new BrainInput(answers, null, null), limit.Token);
            Say(turn);
        }

        Assert.False(turn.Refused);
        Assert.False(string.IsNullOrWhiteSpace(turn.Text));
    }

    private void Say(BrainTurn turn) => output.WriteLine(
        $"{turn.Use.Seconds:0.00} s, in {turn.Use.TokensIn}, out {turn.Use.TokensOut}, cache read {turn.Use.CacheRead}, cache write {turn.Use.CacheWrite}: " +
        $"\"{turn.Text}\" [{string.Join(", ", turn.Calls.Select(call => call.Name))}]");
}
