namespace VoiceDesk.Tests;

public class CalmTests
{
    private readonly FakeScreen _screen = new();
    private readonly Options _options = new();

    /// <summary>The ms each wait was asked to take. No test here waits for real.</summary>
    private readonly List<int> _naps = new();

    private int Wait(IScreen? screen = null, CancellationToken stop = default) =>
        Calm.Wait(screen ?? _screen, _options, Nap, stop);

    private void Nap(int ms, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        _naps.Add(ms);
    }

    /// <summary>Sets one pixel of a 192 wide picture to a color.</summary>
    private static void Dot(byte[] pixels, int x, int y, byte blue, byte green, byte red)
    {
        int at = (y * 192 + x) * 4;
        pixels[at] = blue;
        pixels[at + 1] = green;
        pixels[at + 2] = red;
    }

    [Fact]
    public void A_screen_that_does_not_change_is_calm_after_two_looks()
    {
        int waited = Wait();

        Assert.Equal(240, waited);
        Assert.Equal(new[] { 120, 120 }, _naps);
        Assert.Equal(2, _screen.Grabs.Count);
    }

    [Fact]
    public void Each_look_is_a_small_picture_of_the_whole_screen()
    {
        _screen.Bounds = new ScreenBox(-1920, 100, 1920, 1080);

        Wait();

        var whole = (new ScreenBox(-1920, 100, 1920, 1080), 192, 108);
        Assert.Equal(new[] { whole, whole }, _screen.Grabs);
    }

    [Fact]
    public void A_screen_that_never_stops_changing_ends_the_wait_at_the_longest_time()
    {
        _screen.Next = look => (byte)(look * 40);

        int waited = Wait();

        Assert.Equal(1500, waited);
        Assert.Equal(1500, _naps.Sum());
        Assert.All(_naps, ms => Assert.InRange(ms, 1, 120));
    }

    [Fact]
    public void The_wait_ends_as_soon_as_two_looks_in_a_row_are_the_same()
    {
        byte[] shades = { 0, 100, 200, 200, 50 };
        _screen.Next = look => shades[look];

        int waited = Wait();

        Assert.Equal(480, waited);
        Assert.Equal(4, _screen.Grabs.Count);
    }

    [Fact]
    public void A_screen_that_changed_and_went_back_is_compared_with_the_look_before_only()
    {
        // The third look is like the first, but the screen moved in between: not calm yet.
        byte[] shades = { 0, 100, 0, 0 };
        _screen.Next = look => shades[look];

        int waited = Wait();

        Assert.Equal(480, waited);
    }

    [Fact]
    public void Two_pixels_that_flicker_still_count_as_calm()
    {
        // A blinking text cursor.
        var screen = new PaintedScreen
        {
            Paint = (look, pixels) =>
            {
                if (look != 1) return;
                Dot(pixels, 10, 5, 255, 255, 255);
                Dot(pixels, 10, 6, 255, 255, 255);
            },
        };

        int waited = Wait(screen);

        Assert.Equal(240, waited);
        Assert.Equal(2, screen.Grabs.Count);
    }

    [Fact]
    public void Three_pixels_that_change_are_not_calm()
    {
        var screen = new PaintedScreen
        {
            Paint = (look, pixels) =>
            {
                if (look == 0) return;
                Dot(pixels, 10, 5, 255, 255, 255);
                Dot(pixels, 10, 6, 255, 255, 255);
                Dot(pixels, 191, 107, 255, 255, 255);
            },
        };

        int waited = Wait(screen);

        // The second look differs from the first, the third is like the second.
        Assert.Equal(360, waited);
        Assert.Equal(3, screen.Grabs.Count);
    }

    [Fact]
    public void A_color_that_drifts_by_24_is_forgiven()
    {
        _screen.Next = look => look == 0 ? (byte)100 : (byte)124;

        Assert.Equal(240, Wait());
    }

    [Fact]
    public void A_color_that_drifts_by_25_is_a_change()
    {
        _screen.Next = look => look == 0 ? (byte)100 : (byte)125;

        Assert.Equal(360, Wait());
    }

    [Theory]
    [InlineData(255, 0, 0)]
    [InlineData(0, 255, 0)]
    [InlineData(0, 0, 255)]
    public void One_color_alone_is_enough_for_a_pixel_to_count_as_changed(byte blue, byte green, byte red)
    {
        var screen = new PaintedScreen
        {
            Paint = (look, pixels) =>
            {
                if (look == 0) return;
                Dot(pixels, 0, 0, blue, green, red);
                Dot(pixels, 1, 0, blue, green, red);
                Dot(pixels, 2, 0, blue, green, red);
            },
        };

        Assert.Equal(360, Wait(screen));
    }

    [Fact]
    public void The_fourth_byte_of_a_pixel_is_not_a_color_and_never_counts()
    {
        var screen = new PaintedScreen
        {
            Paint = (look, pixels) =>
            {
                if (look == 0) return;
                for (int at = 3; at < pixels.Length; at += 4) pixels[at] = 255;
            },
        };

        Assert.Equal(240, Wait(screen));
    }

    [Fact]
    public void A_stop_before_the_wait_goes_up_and_nothing_is_looked_at()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => Wait(stop: stop.Token));

        Assert.Empty(_screen.Grabs);
    }

    [Fact]
    public void A_stop_in_the_middle_of_the_wait_goes_up()
    {
        using var stop = new CancellationTokenSource();
        _screen.Next = look =>
        {
            if (look == 2) stop.Cancel();
            return (byte)(look * 40);
        };

        Assert.ThrowsAny<OperationCanceledException>(() => Wait(stop: stop.Token));

        Assert.Equal(3, _screen.Grabs.Count);
    }

    [Fact]
    public void The_first_wait_is_never_longer_than_the_longest_time()
    {
        _options.CalmMostMs = 50;

        int waited = Wait();

        Assert.Equal(50, waited);
        Assert.Equal(new[] { 50 }, _naps);
        Assert.Empty(_screen.Grabs);
    }

    [Fact]
    public void With_no_time_allowed_nothing_is_waited_and_nothing_is_looked_at()
    {
        _options.CalmMostMs = 0;

        int waited = Wait();

        Assert.Equal(0, waited);
        Assert.Empty(_naps);
        Assert.Empty(_screen.Grabs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_step_of_nothing_does_not_spin(int step)
    {
        _options.CalmStepMs = step;
        _screen.Next = look => (byte)(look * 40);

        int waited = Wait();

        Assert.Equal(1500, waited);
        Assert.Equal(1500, _naps.Sum());
        Assert.InRange(_screen.Grabs.Count, 1, 150);
    }

    [Fact]
    public void A_first_wait_below_zero_counts_as_none()
    {
        _options.CalmFirstMs = -100;

        int waited = Wait();

        Assert.Equal(120, waited);
        Assert.Equal(new[] { 120 }, _naps);
    }
}
