using System.Text.Json;

namespace VoiceDesk.Core;

/// <summary>
/// What the brain has drawn on the screen and how long it stays there. A drawing points at things on the
/// screen as it was, so it must not outlive the answer it belongs to. Safe to call from any thread.
/// </summary>
public sealed class Drawing
{
    /// <summary>How long a drawing stays after its answer was spoken: time to find the thing and click it.</summary>
    public const int StaysMs = 30_000;

    /// <summary>How long to wait between two looks at whether the voice has ended.</summary>
    private const int VoiceStepMs = 200;

    private readonly IOverlay _overlay;
    private readonly Func<View> _view;
    private readonly Func<bool> _speaking;
    private readonly Func<int, CancellationToken, Task> _wait;

    /// <summary>Held while the layer is told something, so that a stop and a drawing never cross.</summary>
    private readonly object _gate = new();

    private bool _shown;

    /// <summary>Calls off the time of the drawing that is shown. Null while its time does not run.</summary>
    private CancellationTokenSource? _leaving;

    /// <param name="view">How the screen of now maps to the picture the brain sees.</param>
    /// <param name="speaking">True while the voice talks. Without it the time runs from the end of the command.</param>
    /// <param name="wait">Waits that many milliseconds, so that tests can move time.</param>
    public Drawing(IOverlay overlay, Func<View> view, Func<bool>? speaking = null, Func<int, CancellationToken, Task>? wait = null)
    {
        _overlay = overlay ?? throw new ArgumentNullException(nameof(overlay));
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _speaking = speaking ?? (() => false);
        _wait = wait ?? Task.Delay;
    }

    /// <summary>
    /// True when the last command drew something and its time has not passed, also when it was wiped:
    /// pressing the Talk key to say "clear" wipes it before the word is heard.
    /// </summary>
    public bool Latest => _latest;

    private volatile bool _latest;

    /// <summary>
    /// Carries out one draw call. Gives the reason when the input is wrong, and then the drawing before
    /// it stays. Throws when it was stopped.
    /// </summary>
    public string? Draw(IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        View view = _view();
        if (Shapes.Parse(input, view, out string problem) is not { } shapes) return problem;

        lock (_gate)
        {
            // A stop is asked for first and wipes after that, so it either shows here or waits at the gate.
            stop.ThrowIfCancellationRequested();
            CallOffTime();
            _overlay.Show(shapes, view);
            _shown = true;
            _latest = true;
        }
        return null;
    }

    public void Clear()
    {
        lock (_gate)
        {
            CallOffTime();
            _shown = false;
            _overlay.Clear();
        }
    }

    /// <summary>Wipes a drawing that is over: something new was asked, or its time has passed.</summary>
    public void Finish()
    {
        _latest = false;
        Clear();
    }

    /// <summary>The command is over: the drawing goes by itself, a while after the voice has ended.</summary>
    public void LeaveLater()
    {
        CancellationToken off;
        lock (_gate)
        {
            // Its time may be running already, when talk in the room came in between.
            if (!_shown || _leaving != null) return;
            _leaving = new CancellationTokenSource();
            off = _leaving.Token;
        }
        _ = LeaveAsync(off);
    }

    private async Task LeaveAsync(CancellationToken off)
    {
        try
        {
            while (_speaking()) await _wait(VoiceStepMs, off).ConfigureAwait(false);
            await _wait(StaysMs, off).ConfigureAwait(false);
            lock (_gate)
            {
                if (!off.IsCancellationRequested) Finish();
            }
        }
        catch (OperationCanceledException)
        {
            // It is gone already, or a new drawing took its place.
        }
    }

    private void CallOffTime()
    {
        _leaving?.Cancel();
        _leaving = null;
    }
}
