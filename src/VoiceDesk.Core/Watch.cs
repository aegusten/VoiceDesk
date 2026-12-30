namespace VoiceDesk.Core;

// The small rules behind the watch on the person. No Windows call lives here, so every rule has a plain test.

/// <summary>Finds never-look words in the titles of open windows.</summary>
public static class Privacy
{
    /// <summary>
    /// The first word of the list that sits inside any title, or null. Case does not matter.
    /// Empty words are skipped: an empty word sits inside every title and would block every picture.
    /// A missing list is refused, so a broken caller cannot read as "nothing private is open".
    /// </summary>
    public static string? Find(IEnumerable<string> titles, IEnumerable<string> words)
    {
        ArgumentNullException.ThrowIfNull(titles);
        ArgumentNullException.ThrowIfNull(words);

        List<string> open = titles.Where(title => !string.IsNullOrEmpty(title)).ToList();
        foreach (string? listed in words)
        {
            string word = listed?.Trim() ?? "";
            if (word.Length == 0) continue;
            foreach (string title in open)
                if (title.Contains(word, StringComparison.OrdinalIgnoreCase)) return word;
        }
        return null;
    }
}

/// <summary>What the person did with the mouse or the keyboard.</summary>
public enum PersonInput { Move, Button, Wheel, Key }

/// <summary>
/// Tells whether the person took over the mouse or the keyboard. It is fed with their input only,
/// never with ours. All times are milliseconds of one clock that never runs backwards.
/// </summary>
public sealed class PersonWatch
{
    /// <summary>A mouse that went no further than this within <see cref="BumpMs"/> was only bumped.</summary>
    public const int BumpPixels = 25, BumpMs = 500;

    private readonly object _gate = new();

    // Where the mouse was during the last half second, oldest first.
    private readonly Queue<(int X, int Y, long Tick)> _spots = new();

    private long _armedAt = long.MinValue;
    private bool _active;
    private long? _lastTouch;

    /// <summary>True once the person did something that counts. Stays true until <see cref="Arm"/>.</summary>
    public bool Active
    {
        get { lock (_gate) return _active; }
    }

    /// <summary>When the person last touched mouse or keyboard, also with a touch that did not count. Null when never.</summary>
    public long? LastTouchMs
    {
        get { lock (_gate) return _lastTouch; }
    }

    /// <summary>
    /// Forgets earlier activity and watches from this moment. The quiet time is left alone: arming
    /// does not make the person any more still than they are.
    /// </summary>
    public void Arm(long tickMs)
    {
        lock (_gate)
        {
            _armedAt = tickMs;
            _active = false;
            _spots.Clear();
        }
    }

    /// <summary>Takes one input of the person. Only mouse spots use x and y.</summary>
    public void Saw(PersonInput kind, int x, int y, long tickMs)
    {
        lock (_gate)
        {
            if (_lastTouch is not long last || tickMs > last) _lastTouch = tickMs;

            // Input reaches us through a queue, so something from before Arm can arrive after it.
            // The same tick still belongs to the past: it may be the key press that started the task.
            if (tickMs <= _armedAt) return;
            if (_active) return;

            if (kind != PersonInput.Move)
            {
                _active = true;
                return;
            }

            while (_spots.Count > 0 && tickMs - _spots.Peek().Tick > BumpMs) _spots.Dequeue();
            foreach (var spot in _spots)
            {
                if (!Far(spot.X, spot.Y, x, y)) continue;
                _active = true;
                _spots.Clear();
                return;
            }
            _spots.Enqueue((x, y, tickMs));
        }
    }

    /// <summary>How long the person has been still. Any touch restarts it, also one that did not count.</summary>
    public long StillFor(long nowMs)
    {
        lock (_gate) return _lastTouch is long last ? Math.Max(0, nowMs - last) : long.MaxValue;
    }

    /// <summary>
    /// Straight distance, not the length of the path: a mouse that shakes in place adds up a long
    /// path without going anywhere.
    /// </summary>
    private static bool Far(int x0, int y0, int x1, int y1)
    {
        double dx = (double)x1 - x0, dy = (double)y1 - y0;
        return dx * dx + dy * dy > (double)BumpPixels * BumpPixels;
    }
}

/// <summary>How a press of the Talk key ended.</summary>
public enum TalkEnd
{
    /// <summary>The key was not down, so nothing ended.</summary>
    None,

    /// <summary>A short press. It means: stop everything.</summary>
    Tap,

    /// <summary>The key was held. The person spoke.</summary>
    Talked,
}

/// <summary>
/// The hold-to-talk rule of the Talk key. Recording starts at the down, so the first word is not
/// lost, and the up tells whether that was a talk or only a tap. Fed from one thread.
/// </summary>
public sealed class TalkKey
{
    /// <summary>A press shorter than this is a tap.</summary>
    public const int TapMs = 350;

    private bool _down;
    private long _since;

    /// <summary>
    /// True only for the first down. A held key repeats its down many times a second, and those
    /// repeats are neither new presses nor a new start of the hold.
    /// </summary>
    public bool Down(long tickMs)
    {
        if (_down) return false;
        _down = true;
        _since = tickMs;
        return true;
    }

    /// <summary>How the press ended and how long the key was held. None when the key was not down.</summary>
    public TalkEnd Up(long tickMs, out long heldMs)
    {
        heldMs = 0;
        if (!_down) return TalkEnd.None;
        _down = false;
        heldMs = Math.Max(0, tickMs - _since);
        return heldMs < TapMs ? TalkEnd.Tap : TalkEnd.Talked;
    }
}
