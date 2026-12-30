namespace VoiceDesk.Core;

/// <summary>
/// Waits until the screen has stopped changing, so the brain is not sent a picture of a window
/// that is still opening.
/// </summary>
public static class Calm
{
    /// <summary>The size of the small pictures that are compared. Small is enough to see that something moved.</summary>
    public const int ThumbWidth = 192, ThumbHeight = 108;

    /// <summary>A blinking text cursor changes one or two pixels of a small picture. That much is forgiven.</summary>
    private const int MostChangedPixels = 2;

    /// <summary>How far a color may drift before its pixel counts as changed.</summary>
    private const int ColorDrift = 24;

    /// <summary>A step setting of zero would look at the screen without a pause.</summary>
    private const int ShortestStepMs = 10;

    /// <summary>
    /// Waits <see cref="Options.CalmFirstMs"/>, then looks at the whole screen every <see cref="Options.CalmStepMs"/>
    /// until two looks in a row are the same, but never longer than <see cref="Options.CalmMostMs"/>.
    /// Gives the ms waited: the time asked of <paramref name="sleep"/>, without the time the looks took.
    /// </summary>
    public static int Wait(IScreen screen, Options options, Action<int, CancellationToken> sleep, CancellationToken stop) =>
        Wait(screen, options.CalmFirstMs, options.CalmStepMs, 0, options.CalmMostMs, sleep, stop);

    /// <summary>
    /// The same wait with times of its own. The screen counts as calm once it has not changed for
    /// <paramref name="stillMs"/>, and after two looks at the least. A longer time bridges the moment
    /// between a key press and the window it opens, when nothing on the screen moves yet.
    /// </summary>
    public static int Wait(IScreen screen, int firstMs, int stepMs, int stillMs, int mostMs,
        Action<int, CancellationToken> sleep, CancellationToken stop)
    {
        int most = Math.Max(0, mostMs);
        int step = Math.Max(ShortestStepMs, stepMs);

        int waited = Nap(Math.Clamp(firstMs, 0, most), sleep, stop);
        if (waited >= most) return waited;

        Frame before = Look(screen);
        int still = 0;
        while (true)
        {
            int nap = Nap(Math.Min(step, most - waited), sleep, stop);
            waited += nap;
            // Out of time: the picture is taken now, calm or not, so one more look would change nothing.
            if (waited >= most) return waited;

            Frame now = Look(screen);
            if (Same(before, now))
            {
                // The first look of the calm stays the measure, so that a slow fade does not pass for calm.
                still += nap;
                if (still >= stillMs) return waited;
            }
            else
            {
                before = now;
                still = 0;
            }
        }
    }

    private static int Nap(int ms, Action<int, CancellationToken> sleep, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (ms > 0) sleep(ms, stop);
        return ms;
    }

    private static Frame Look(IScreen screen) => screen.Grab(screen.Bounds, ThumbWidth, ThumbHeight);

    /// <summary>True when at most a few pixels differ by more than a small drift on blue, green or red.</summary>
    private static bool Same(Frame one, Frame other)
    {
        if (one.Width != other.Width || one.Height != other.Height) return false;

        byte[] a = one.Bgra, b = other.Bgra;
        int changed = 0;
        // The fourth byte of a pixel is not a color.
        for (int at = 0; at < a.Length; at += 4)
        {
            bool differs = Math.Abs(a[at] - b[at]) > ColorDrift
                || Math.Abs(a[at + 1] - b[at + 1]) > ColorDrift
                || Math.Abs(a[at + 2] - b[at + 2]) > ColorDrift;
            if (differs && ++changed > MostChangedPixels) return false;
        }
        return true;
    }
}
