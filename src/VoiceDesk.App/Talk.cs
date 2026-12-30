using VoiceDesk.Core;
using VoiceDesk.Speech;

namespace VoiceDesk.App;

/// <summary>
/// The Talk key: hold it to speak, tap it to stop. It ties the key to the microphone, the hearing
/// and the assistant, and holds no window and no device itself, so it can be tested with fakes.
/// </summary>
internal sealed class Talk
{
    public const string HeardNothing = "I heard nothing. Hold the key while you speak.";

    private readonly Action _startRecording;
    private readonly Func<float[]> _stopRecording;
    private readonly Func<float[], CancellationToken, Task<Heard>> _hear;
    private readonly Func<string, Task> _command;
    private readonly Action _stop;
    private readonly Action<Note> _tell;
    private readonly Action<bool> _listening;

    private readonly object _lock = new();
    private bool _recording;
    private CancellationTokenSource? _hearing;

    public Talk(Action startRecording, Func<float[]> stopRecording, Func<float[], CancellationToken, Task<Heard>> hear,
        Func<string, Task> command, Action stop, Action<Note> tell, Action<bool> listening)
    {
        _startRecording = startRecording;
        _stopRecording = stopRecording;
        _hear = hear;
        _command = command;
        _stop = stop;
        _tell = tell;
        _listening = listening;
    }

    /// <summary>
    /// The key went down. Whatever runs is stopped first: the hands let go, and the voice is quiet so
    /// it does not talk into the recording. Words still being heard from the press before are dropped.
    /// </summary>
    public void Pressed()
    {
        lock (_lock)
        {
            _hearing?.Cancel();
            _hearing = null;
        }
        try
        {
            // A stop that fails must not keep the person from speaking.
            _stop();
        }
        catch (Exception problem)
        {
            _tell(new Note(NoteKind.Problem, problem.Message));
        }

        try
        {
            _startRecording();
        }
        catch (Exception problem)
        {
            _tell(new Note(NoteKind.Problem, problem.Message));
            return;
        }

        lock (_lock) _recording = true;
        _listening(true);
    }

    /// <summary>A short press: the recording is dropped and everything stops.</summary>
    public void Tap()
    {
        if (!EndRecording(out _)) return;
        _stop();
    }

    /// <summary>The key was let go after a hold: the recording is heard and its words become a command.</summary>
    public async Task DoneAsync()
    {
        if (!EndRecording(out float[] samples)) return;
        if (samples.Length == 0)
        {
            _tell(new Note(NoteKind.Idle, HeardNothing));
            return;
        }

        var mine = new CancellationTokenSource();
        lock (_lock) _hearing = mine;

        Heard heard;
        try
        {
            heard = await _hear(samples, mine.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception problem)
        {
            _tell(new Note(NoteKind.Problem, problem.Message));
            return;
        }

        // A new press came while these words were being heard: the person is saying something else now.
        if (mine.IsCancellationRequested) return;

        if (heard.Problem != null)
        {
            _tell(new Note(NoteKind.Problem, heard.Problem));
            return;
        }

        string words = (heard.Text ?? "").Trim();
        if (words.Length == 0)
        {
            _tell(new Note(NoteKind.Idle, HeardNothing));
            return;
        }

        await _command(words);
    }

    private bool EndRecording(out float[] samples)
    {
        samples = Array.Empty<float>();
        lock (_lock)
        {
            if (!_recording) return false;
            _recording = false;
        }

        try
        {
            samples = _stopRecording() ?? Array.Empty<float>();
        }
        catch (Exception problem)
        {
            _listening(false);
            _tell(new Note(NoteKind.Problem, problem.Message));
            return false;
        }

        _listening(false);
        return true;
    }
}
