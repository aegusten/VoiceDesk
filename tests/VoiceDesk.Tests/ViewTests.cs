namespace VoiceDesk.Tests;

// One test packs a real JPEG, and the packer is made of WPF objects.
[Collection(Sta.OneAtATime)]
public class ViewTests
{
    private static readonly ScreenBox Screen = new(0, 0, 2560, 1440);

    [Fact]
    public void This_screen_is_sent_at_1920_by_1080()
    {
        var view = new View(Screen, 1920);
        Assert.Equal((1920, 1080), (view.Width, view.Height));
        Assert.Equal(0.75, view.Scale, 6);
    }

    [Fact]
    public void A_smaller_screen_is_not_blown_up()
    {
        var view = new View(new ScreenBox(0, 0, 1280, 720), 1920);
        Assert.Equal((1280, 720), (view.Width, view.Height));
        Assert.Equal(1.0, view.Scale, 6);
    }

    [Fact]
    public void A_picture_never_costs_more_tokens_than_the_model_takes()
    {
        // 2576 x 2576 fits the longest side but would cost 8464 tokens.
        var view = new View(new ScreenBox(0, 0, 2576, 2576), 2576);
        Assert.True(View.Tokens(view.Width, view.Height) <= View.MostTokens, $"{view.Width} x {view.Height}");
        Assert.True(view.Width >= 1800, "scaled down further than needed");
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(960, 540, 1280, 720)]
    [InlineData(1919, 1079, 2559, 1439)]
    [InlineData(300, 150, 400, 200)]
    public void A_point_of_the_picture_lands_inside_the_same_spot_of_the_screen(int x, int y, int screenX, int screenY)
    {
        var view = new View(Screen, 1920);
        Assert.Equal((screenX, screenY), view.ToScreen(x, y));
    }

    [Fact]
    public void Every_picture_point_comes_back_to_itself()
    {
        var view = new View(Screen, 1920);
        foreach (int x in new[] { 0, 1, 7, 500, 959, 960, 1918, 1919 })
            foreach (int y in new[] { 0, 1, 7, 333, 539, 540, 1078, 1079 })
            {
                var (sx, sy) = view.ToScreen(x, y);
                Assert.Equal((x, y), view.ToPicture(sx, sy));
            }
    }

    [Fact]
    public void A_screen_that_does_not_start_at_zero_keeps_its_offset()
    {
        var view = new View(new ScreenBox(-1920, 100, 1920, 1080), 1920);
        Assert.Equal((-1920, 100), view.ToScreen(0, 0));
        Assert.Equal((-1, 1179), view.ToScreen(1919, 1079));
        Assert.Equal((0, 0), view.ToPicture(-1920, 100));
    }

    [Fact]
    public void Points_outside_the_picture_are_not_held()
    {
        var view = new View(Screen, 1920);
        Assert.True(view.Holds(0, 0));
        Assert.True(view.Holds(1919, 1079));
        Assert.False(view.Holds(1920, 0));
        Assert.False(view.Holds(0, 1080));
        Assert.False(view.Holds(-1, 5));
    }

    [Fact]
    public void A_box_of_the_picture_covers_the_same_part_of_the_screen()
    {
        var view = new View(Screen, 1920);
        Assert.Equal(new ScreenBox(0, 0, 2560, 1440), view.ToScreen(0, 0, 1920, 1080));
        Assert.Equal(new ScreenBox(400, 200, 400, 200), view.ToScreen(300, 150, 600, 300));
    }

    [Fact]
    public void The_packed_picture_is_a_jpeg_of_the_same_size()
    {
        var pixels = new byte[64 * 48 * 4];
        Array.Fill(pixels, (byte)200);
        Picture picture = PictureCodec.Jpeg(new Frame(64, 48, pixels), 80);
        Assert.Equal(("image/jpeg", 64, 48), (picture.MediaType, picture.Width, picture.Height));
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, picture.Bytes[..2]);
    }
}
