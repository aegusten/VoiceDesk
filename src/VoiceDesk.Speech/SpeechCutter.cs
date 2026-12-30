namespace VoiceDesk.Speech;

public enum Cut { None, Started, Ended, Dropped }

/// <summary>
/// Cuts live sound into utterances, with no microphone and no clock of its own: it counts samples.
/// Speech is what stands clear above the noise of the room, and that noise is measured all the
/// time, so a quiet microphone works as well as a loud one.
/// <para>
/// The idea of a floor that follows the room, and of closing on a steady hum, comes from Freefall
/// (MIT, github.com/walidboulanouar/freefall, audio/vad.py). The limits here are measured on a
/// quiet microphone: room about -60 dB, speech from -46 dB. They were tuned with the voices of Windows
/// brought down to those levels, see ListeningLiveTests.
/// </para>
/// </summary>
public sealed class SpeechCutter
{
    private const int Slice = Sound.Rate / 50; // 20 ms
    private const int StartRun = 4;            // 80 ms of loud sound in one go start it: "stop" has no more than that, a key click has less
    private const int StayRun = 3;             // 60 ms in one go keep it open, so typing does not
    private const int BeforeSlices = 30;       // 600 ms kept from before the start, so a soft first sound is whole
    private const int LeastLoud = 12;          // less than 240 ms of loud sound before a hum is no word
    private const int LeastVoiced = 3;         // a word has 60 ms with a pitch: the shortest measured had 100 ms, typing and a fan none
    private const double Pitched = 0.5;        // how much a sound has to repeat itself to have a pitch, from 0 to 1
    private const int PauseSlices = 13;
    private const int MostSlices = 30 * 50;
    private const int SteadySlices = 75;       // 1.5 s of an even, lower sound is a hum, not speech
    private const double SteadyRange = 5, SteadyBelowPeak = 9;

    private const double StartAbove = 8, StayAbove = 5; // dB over the room
    private const double StartLeast = -55, StayLeast = -58;
    private const double StayBelowPeak = 14;   // softer than this under the voice is somebody else, or the room
    private const double NearerAbove = 10;     // so much louder than the whole second before is somebody nearer
    private const int NearerAfter = 50;

    private readonly List<float> _rest = new();
    private readonly Queue<float[]> _before = new();
    private readonly double[] _last = new double[StayRun];
    private readonly List<float> _said = new();
    private float[] _prior = new float[Slice];
    private int _run, _quiet, _loud, _count, _steady, _voiced;
    private bool _paused;
    private double _low, _high, _peak;
    private readonly Queue<double> _peaks = new(); // the peak as it was at each slice of the last second

    /// <summary>
    /// How many slices of quiet end an utterance: 700 ms. With 600 ms a command with a pause of half a second
    /// in it came out in two pieces, because a soft sound on either side of the pause counts as quiet too.
    /// </summary>
    internal int EndSlices { get; init; } = 35;

    /// <summary>
    /// Told what was said so far once it has been quiet for 260 ms, and null when the speech goes on after that.
    /// With no null in between, all that comes before the end is quiet.
    /// </summary>
    internal Action<float[]?>? Paused { get; init; }

    /// <summary>The noise of the room in decibels, as measured so far.</summary>
    public double Room { get; private set; } = -60;

    public bool Speaking { get; private set; }

    /// <summary>Takes the next samples. <paramref name="cut"/> is told each start and end, an end with the whole utterance.</summary>
    public void Feed(ReadOnlySpan<float> samples, Action<Cut, float[]> cut)
    {
        foreach (float sample in samples)
        {
            _rest.Add(sample);
            if (_rest.Count < Slice) continue;
            float[] slice = _rest.ToArray();
            _rest.Clear();
            Take(slice, cut);
        }
    }

    /// <summary>Drops what was being said. The measured room is kept.</summary>
    public void Reset()
    {
        _rest.Clear();
        _before.Clear();
        _said.Clear();
        _peaks.Clear();
        _run = _quiet = _loud = _count = _steady = _voiced = 0;
        Speaking = _paused = false;
    }

    private void Take(float[] slice, Action<Cut, float[]> cut)
    {
        double level = Sound.Level(slice);
        Array.Copy(_last, 0, _last, 1, _last.Length - 1);
        _last[0] = level;
        float[] prior = _prior;
        _prior = slice;
        if (!Speaking)
        {
            bool loud = level > Math.Max(StartLeast, Room + StartAbove);
            // Down fast, up slowly: a pause in a noisy moment must not be taken for a loud room.
            if (!loud) Room += (level - Room) * (level < Room ? 0.1 : 0.02);

            _before.Enqueue(slice);
            if (_before.Count > BeforeSlices) _before.Dequeue();
            _run = loud ? _run + 1 : 0;
            if (!loud) _voiced = 0;
            else if (HasPitch(prior, slice)) _voiced++;
            if (_run < StartRun) return;

            Speaking = true;
            _said.Clear();
            foreach (float[] early in _before) _said.AddRange(early);
            _quiet = _steady = _count = 0;
            _loud = _run;
            _peak = _last.Min();
            cut(Cut.Started, Array.Empty<float>());
            return;
        }

        _said.AddRange(slice);
        _count++;
        // Only a level that held for a moment counts as the voice: a key click is louder than any voice.
        double held = _last.Min();
        if (_peaks.Count == NearerAfter && held > _peaks.Dequeue() + NearerAbove) StartOver();
        _peak = Math.Max(_peak, held);
        _peaks.Enqueue(_peak);
        bool still = level > Math.Max(Math.Max(StayLeast, Room + StayAbove), _peak - StayBelowPeak);
        _run = still ? _run + 1 : 0;
        _quiet = _run >= StayRun ? 0 : _quiet + 1;
        if (still) _loud++;
        if (still && _voiced < LeastVoiced && HasPitch(prior, slice)) _voiced++;

        if (_paused && _quiet == 0)
        {
            _paused = false;
            Paused?.Invoke(null);
        }
        else if (!_paused && _quiet >= PauseSlices && _voiced >= LeastVoiced)
        {
            _paused = true;
            Paused?.Invoke(_said.ToArray());
        }

        bool hum = Hum(level);
        if (hum) Room = _high;
        // A sound that has just begun may be the next word, so the end waits until that is known.
        if ((_quiet < EndSlices || still) && !hum && _count < MostSlices) return;

        float[] said = _said.ToArray();
        bool word = _voiced >= LeastVoiced && (!hum || _loud - _steady >= LeastLoud);
        Reset();
        cut(word ? Cut.Ended : Cut.Dropped, word ? said : Array.Empty<float>());
    }

    /// <summary>What was heard so far was softer talk in the room, and now comes the person: it goes, but for the moment before.</summary>
    private void StartOver()
    {
        _said.RemoveRange(0, Math.Max(0, _said.Count - BeforeSlices * Slice));
        _peaks.Clear();
        _count = _loud = _steady = _voiced = 0;
    }

    /// <summary>True when the last 40 ms repeat themselves 70 to 400 times a second, as a voice does and a click does not.</summary>
    internal static bool HasPitch(float[] prior, float[] slice)
    {
        const int longest = Sound.Rate / 70, shortest = Sound.Rate / 400;
        Span<float> both = stackalloc float[Slice * 2];
        prior.CopyTo(both);
        slice.CopyTo(both[Slice..]);
        int length = both.Length - longest;
        for (int lag = shortest; lag <= longest; lag++)
        {
            double same = 0, first = 0, second = 0;
            for (int i = 0; i < length; i++)
            {
                same += both[i] * both[i + lag];
                first += both[i] * both[i];
                second += both[i + lag] * both[i + lag];
            }
            if (same > 0 && same * same > Pitched * Pitched * first * second) return true;
        }
        return false;
    }

    /// <summary>True once the sound has stayed even and well under the speech for a while: a fan, not a voice.</summary>
    private bool Hum(double level)
    {
        // A sound that was loud from its first moment has no speech above it, so it may be even at any level.
        bool lower = level < _peak - SteadyBelowPeak || _peak - level < SteadyRange;
        if (!lower || _quiet > 0)
        {
            _steady = 0;
            return false;
        }
        double low = Math.Min(_low, level), high = Math.Max(_high, level);
        if (_steady > 0 && high - low <= SteadyRange)
        {
            (_low, _high) = (low, high);
            _steady++;
        }
        else
        {
            _low = _high = level;
            _steady = 1;
        }
        return _steady >= SteadySlices;
    }
}
