namespace VoiceDesk.Speech;

/// <summary>
/// Stands before the <see cref="SpeechCutter"/> while VoiceDesk speaks and echo cancelling is on. It lets nothing
/// through until somebody is clearly louder than what is left of the echo, and for longer than a cough or a click.
/// How much is left it learns by listening: the level of the microphone against that of the loudspeaker.
/// <para>
/// The limits are guesses. They hold in tests with made-up sound and are to be checked with EchoLiveTests in a real room.
/// </para>
/// </summary>
internal sealed class EchoGate
{
    private const int Slice = Sound.Rate / 50; // 20 ms
    private const int Seen = 15;               // the 300 ms that are looked at
    private const int LoudOf = 8;              // 160 ms of them are loud: without an echo 80 ms are enough
    private const int LoudRun = 4;             // 80 ms in one go, or the cutter would not take it for a start
    private const int LeastVoiced = 4;
    private const int Before = 25;             // 500 ms go along, so the first soft sound is whole
    private const int QuietAfter = 25;         // 500 ms end a sentence that was under way when the voice began

    private const double AboveEcho = 10, AboveRoom = 12, Least = -52; // dB
    /// <summary>Taken for the echo until it was measured: a loudspeaker next to the microphone and nothing taken out.</summary>
    private const double FirstLeft = -20;
    private const double MostLeft = 6, LeastLeft = -70;
    private const double AfterMistake = 6;
    private const double Up = 0.1, Down = 0.02;

    private readonly List<float> _rest = new();
    private readonly Queue<(float[] Sound, double Left, bool Loud, bool Voiced)> _slices = new();
    private float[] _prior = new float[Slice];
    private int _run, _quiet;
    private double _through = LeastLeft; // what last got through, against the loudspeaker
    private bool _shut;

    /// <summary>The echo in decibels against the loudspeaker, as learned so far. It is kept from one sentence to the next.</summary>
    public double Left { get; private set; } = FirstLeft;

    /// <summary>Begins anew.</summary>
    /// <param name="midSentence">Somebody is speaking already. The rest of that sentence is no command, so a pause has to come first.</param>
    public void Reset(bool midSentence = false)
    {
        _rest.Clear();
        _slices.Clear();
        _run = _quiet = 0;
        _shut = midSentence;
    }

    /// <summary>It let its own voice through, so the echo is stronger than was learned.</summary>
    public void WasEcho() => Left = Math.Min(MostLeft, Math.Max(Left + AfterMistake, _through));

    /// <summary>Takes the next sound. Once somebody breaks in it gives back all the cutter needs: a moment before, and the rest.</summary>
    /// <param name="room">The noise of the room in decibels.</param>
    public float[]? Feed(ReadOnlySpan<float> samples, OwnNow own, double room)
    {
        for (int at = 0; at < samples.Length; at++)
        {
            _rest.Add(samples[at]);
            if (_rest.Count < Slice) continue;
            float[] slice = _rest.ToArray();
            _rest.Clear();
            if (!Take(slice, own, room)) continue;
            float[] through = [.. _slices.SelectMany(one => one.Sound), .. samples[(at + 1)..]];
            Reset();
            return through;
        }
        return null;
    }

    private bool Take(float[] slice, OwnNow own, double room)
    {
        double level = Sound.Level(slice);
        bool loud = level > Math.Max(Math.Max(Least, room + AboveRoom), own.Level + Left + AboveEcho);
        if (!loud) Learn(level - own.Level, own.Settled);

        _slices.Enqueue((slice, level - own.Level, loud, loud && SpeechCutter.HasPitch(_prior, slice)));
        if (_slices.Count > Before) _slices.Dequeue();
        _prior = slice;
        _run = loud ? _run + 1 : 0;
        _quiet = loud ? 0 : _quiet + 1;
        if (_quiet >= QuietAfter) _shut = false;
        if (_shut || _run < LoudRun) return false;

        var seen = _slices.TakeLast(Seen).ToList();
        if (seen.Count(one => one.Loud) < LoudOf || seen.Count(one => one.Voiced) < LeastVoiced) return false;
        _through = seen.Max(one => one.Left);
        return true;
    }

    /// <summary>Up fast and down slowly, so it stays near the loud moments of the echo and not at its average.</summary>
    private void Learn(double left, bool settled)
    {
        // Before the sound has reached the room only the room is heard, and the echo would look smaller than it is.
        if (left < Left && !settled) return;
        Left = Math.Clamp(Left + (left - Left) * (left > Left ? Up : Down), LeastLeft, MostLeft);
    }
}
