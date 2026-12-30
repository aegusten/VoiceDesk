namespace VoiceDesk.Core.Win;

/// <summary>
/// Watches the person through the input watch, and the open windows for never-look words. It does
/// not start or stop the watch: whoever builds the program owns that, since the Talk key needs it too.
/// </summary>
public sealed class WinGuard : IGuard
{
    /// <summary>How often the wait looks whether the person is still.</summary>
    private const int PollMs = 100;

    private readonly PersonWatch _person;
    private readonly Options _options;
    private readonly Func<IEnumerable<string>> _titles;
    private readonly Func<long> _now;

    /// <param name="titles">Gives the titles of the open windows. Left out, it asks Windows.</param>
    public WinGuard(InputWatch watch, PersonWatch person, Options options, Func<IEnumerable<string>>? titles = null)
        : this(watch, person, options, titles, InputWatch.NowMs)
    {
    }

    /// <summary>For the tests, which set the clock themselves. It must be the clock that stamps the watch's events.</summary>
    internal WinGuard(InputWatch watch, PersonWatch person, Options options, Func<IEnumerable<string>>? titles, Func<long> now)
    {
        ArgumentNullException.ThrowIfNull(watch);
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(now);

        _person = person;
        _options = options;
        _titles = titles ?? WinWindows.Titles;
        _now = now;
        watch.Person += person.Saw;
    }

    public void Arm() => _person.Arm(_now());

    public bool PersonActive => _person.Active;

    public async Task WaitStillAsync(int quietMs, CancellationToken stop)
    {
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            long left = quietMs - _person.StillFor(_now());
            if (left <= 0) return;
            await Task.Delay((int)Math.Min(left, PollMs), stop);
        }
    }

    /// <summary>
    /// Reads the titles and the list anew each time: a window may open, and the list may change,
    /// between two pictures.
    /// </summary>
    public string? PrivateWindow() => Privacy.Find(_titles(), _options.NeverLook);
}
