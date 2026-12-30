using VoiceDesk.App;
using VoiceDesk.Core;
using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

/// <summary>The Talk key: hold it to speak, tap it to stop.</summary>
public class TalkTests
{
    /// <summary>Everything the parts were asked to do, in order.</summary>
    private readonly List<string> _log = new();

    private float[] _samples = { 0.1f, 0.2f };
    private Func<float[], CancellationToken, Task<Heard>> _hear;
    private Exception? _microphone;
    private readonly Talk _talk;

    public TalkTests()
    {
        _hear = (_, _) => Task.FromResult(new Heard("open the notes", "en", 0.8));
        _talk = new Talk(
            startRecording: () => { if (_microphone != null) throw _microphone; _log.Add("record"); },
            stopRecording: () => { _log.Add("stop recording"); return _samples; },
            hear: (samples, stop) => _hear(samples, stop),
            command: words => { _log.Add($"command {words}"); return Task.CompletedTask; },
            stop: () => _log.Add("stop"),
            tell: note => _log.Add($"{note.Kind} {note.Text}"),
            listening: on => _log.Add(on ? "listening" : "not listening"));
    }

    [Fact]
    public void Pressing_the_key_stops_what_runs_before_the_recording_starts()
    {
        _talk.Pressed();

        Assert.Equal(new[] { "stop", "record", "listening" }, _log);
    }

    [Fact]
    public async Task Speaking_and_letting_go_passes_the_words_on_as_a_command()
    {
        _talk.Pressed();
        _log.Clear();

        await _talk.DoneAsync();

        Assert.Equal(new[] { "stop recording", "not listening", "command open the notes" }, _log);
    }

    [Fact]
    public void A_tap_drops_the_recording_and_stops_everything()
    {
        _talk.Pressed();
        _log.Clear();

        _talk.Tap();

        Assert.Equal(new[] { "stop recording", "not listening", "stop" }, _log);
    }

    [Fact]
    public async Task A_microphone_that_cannot_start_is_told_and_nothing_is_heard()
    {
        _microphone = new MicrophoneException("No microphone was found.");

        _talk.Pressed();
        await _talk.DoneAsync();

        Assert.Equal(new[] { "stop", "Problem No microphone was found." }, _log);
    }

    [Fact]
    public async Task A_problem_with_the_hearing_is_told_and_no_command_is_given()
    {
        _hear = (_, _) => Task.FromResult(new Heard("", "", 0, "The speech model file is missing."));
        _talk.Pressed();
        _log.Clear();

        await _talk.DoneAsync();

        Assert.Equal(new[] { "stop recording", "not listening", "Problem The speech model file is missing." }, _log);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Silence_gives_no_command(string text)
    {
        _hear = (_, _) => Task.FromResult(new Heard(text, "en", 0.1));
        _talk.Pressed();
        _log.Clear();

        await _talk.DoneAsync();

        Assert.Equal(new[] { "stop recording", "not listening", $"Idle {Talk.HeardNothing}" }, _log);
    }

    [Fact]
    public async Task An_empty_recording_is_not_sent_to_the_model()
    {
        _samples = Array.Empty<float>();
        _hear = (_, _) => throw new InvalidOperationException("the model must not be asked");
        _talk.Pressed();
        _log.Clear();

        await _talk.DoneAsync();

        Assert.Equal(new[] { "stop recording", "not listening", $"Idle {Talk.HeardNothing}" }, _log);
    }

    [Fact]
    public async Task Letting_go_without_a_press_does_nothing()
    {
        await _talk.DoneAsync();
        _talk.Tap();

        Assert.Empty(_log);
    }

    [Fact]
    public async Task A_new_press_drops_words_that_are_still_being_heard()
    {
        var first = new TaskCompletionSource<Heard>();
        CancellationToken firstStop = default;
        _hear = (_, stop) => { firstStop = stop; return first.Task; };

        _talk.Pressed();
        Task hearing = _talk.DoneAsync();
        _talk.Pressed();

        Assert.True(firstStop.IsCancellationRequested);
        first.SetResult(new Heard("old words", "en", 0.5));
        await hearing;
        Assert.DoesNotContain("command old words", _log);
    }

    [Fact]
    public async Task A_hearing_that_breaks_is_told_and_never_thrown()
    {
        _hear = (_, _) => throw new InvalidOperationException("the model fell over");
        _talk.Pressed();
        _log.Clear();

        await _talk.DoneAsync();

        Assert.Equal(new[] { "stop recording", "not listening", "Problem the model fell over" }, _log);
    }

    [Fact]
    public async Task The_words_are_trimmed_before_they_become_a_command()
    {
        _hear = (_, _) => Task.FromResult(new Heard("  stop  ", "en", 0.3));
        _talk.Pressed();
        _log.Clear();

        await _talk.DoneAsync();

        Assert.Contains("command stop", _log);
    }
}
