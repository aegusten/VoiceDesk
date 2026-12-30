using VoiceDesk.App;

namespace VoiceDesk.Tests;

/// <summary>The settings that pick the brain and tell the speech and the local model where to run.</summary>
public class SettingsBrainTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "voicedesk-settings-" + Guid.NewGuid().ToString("N"));

    public SettingsBrainTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string FilePath => Path.Combine(_folder, "settings.json");

    private Settings LoadText(string json)
    {
        File.WriteAllText(FilePath, json);
        return Settings.Load(FilePath);
    }

    [Fact]
    public void The_brain_is_claude_code_with_the_fast_settings_unless_set()
    {
        var settings = new Settings();

        Assert.Equal("code", settings.Brain);
        Assert.Equal("sonnet", settings.Model);
        Assert.Equal("low", settings.Effort);
        Assert.True(settings.SpeechOnGraphicsCard);
        Assert.Equal(0, settings.SpeechCard);
        Assert.Equal("", settings.Local.Runner);
        Assert.Equal("", settings.Local.Model);
        Assert.Equal("", settings.Local.Vision);
    }

    [Theory]
    [InlineData("local", "local")]
    [InlineData(" LOCAL ", "local")]
    [InlineData("Code", "code")]
    public void The_brain_name_is_read_whatever_its_case_and_spaces(string written, string expected)
    {
        Assert.Equal(expected, LoadText($$"""{"Brain":"{{written}}"}""").Brain);
    }

    [Theory]
    [InlineData("\"cloud\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    public void A_brain_name_nobody_knows_gives_the_default(string written)
    {
        Assert.Equal("code", LoadText($$"""{"Brain":{{written}}}""").Brain);
    }

    [Fact]
    public void Missing_local_settings_and_a_card_below_zero_are_mended()
    {
        Settings settings = LoadText("""{"Local":null,"SpeechCard":-3}""");

        Assert.NotNull(settings.Local);
        Assert.Equal(8192, settings.Local.ContextTokens);
        Assert.Equal(0, settings.SpeechCard);
    }

    [Theory]
    [InlineData("""{"Voice":11,"VoiceSpeed":9}""", 1, 1)]
    [InlineData("""{"Voice":-1,"VoiceSpeed":0}""", 1, 1)]
    [InlineData("""{"Voice":0,"VoiceSpeed":1.2}""", 0, 1.2)]
    public void A_voice_that_is_not_there_gives_the_default(string json, int voice, double speed)
    {
        Settings settings = LoadText(json);
        Assert.Equal(voice, settings.Voice);
        Assert.Equal(speed, settings.VoiceSpeed);
    }

    [Fact]
    public void The_brain_and_the_local_paths_survive_a_save()
    {
        var settings = new Settings { Brain = "local", SpeechOnGraphicsCard = false };
        settings.Local.Model = @"X:\made-up\model.gguf";
        settings.Save(FilePath);

        Settings back = Settings.Load(FilePath);

        Assert.Equal("local", back.Brain);
        Assert.False(back.SpeechOnGraphicsCard);
        Assert.Equal(@"X:\made-up\model.gguf", back.Local.Model);
        Assert.Equal("", back.Problem);
    }
}
