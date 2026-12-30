namespace VoiceDesk.Tests;

/// <summary>
/// The fake screen is 2560 x 1440 and the brain sees it as a 1920 x 1080 picture, so the picture
/// point 960,540 is the screen point 1280,720. A few tests pack a real JPEG, and the packer is made
/// of WPF objects, so the class runs in the collection for those.
/// </summary>
[Collection(Sta.OneAtATime)]
public class OperatorTests
{
    private static readonly ScreenBox WholeScreen = new(0, 0, 2560, 1440);

    private readonly FakeHands _hands = new();
    private readonly FakeScreen _screen = new();
    private readonly Options _options = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly GlideWatch _watch;
    private readonly Operator _operator;

    /// <summary>Size and quality of every picture that was packed.</summary>
    private readonly List<(int Width, int Height, int Quality)> _packed = new();

    /// <summary>Runs at the start of each wait, so a test can stop the action in the middle of it.</summary>
    private Action<int>? _onNap;

    public OperatorTests()
    {
        _watch = new GlideWatch(_hands);
        _operator = new Operator(_screen, _watch, _options, Nap, Pack, Point);
    }

    /// <summary>No test waits for real. A wait is written into the log of the hands as "nap 80", so its place among the actions shows.</summary>
    private void Nap(int ms, CancellationToken stop)
    {
        _onNap?.Invoke(ms);
        stop.ThrowIfCancellationRequested();
        _hands.Log.Add($"nap {ms}");
    }

    private Picture Pack(Frame frame, int quality)
    {
        _packed.Add((frame.Width, frame.Height, quality));
        return new Picture(new byte[] { 1, 2, 3 }, "image/jpeg", frame.Width, frame.Height);
    }

    /// <summary>The app is told where the mouse is about to go, as "point 1280,720" in the same log.</summary>
    private void Point(int x, int y) => _hands.Log.Add($"point {x},{y}");

    private ActionResult Do(string action, string json = "{}") => _operator.Do(action, Json.In(json), _stop.Token);

    /// <summary>What the hands did, without the waits and the pointing.</summary>
    private string[] Acts => _hands.Log.Where(line => !line.StartsWith("nap ") && !line.StartsWith("point ")).ToArray();

    /// <summary>The log without the wait between two actions, which has tests of its own: "nap 60" after a touch, "nap 100" at the end after something that may open a window.</summary>
    private string[] BeforeCalm
    {
        get
        {
            var log = _hands.Log.Where(line => line != "nap 60").ToList();
            while (log.Count > 0 && log[^1] == "nap 100") log.RemoveAt(log.Count - 1);
            return log.ToArray();
        }
    }

    private string[] Naps => _hands.Log.Where(line => line.StartsWith("nap ")).ToArray();

    private static void Ok(ActionResult result)
    {
        Assert.False(result.Failed, result.Text);
        Assert.Equal("OK", result.Text);
        Assert.Null(result.Picture);
    }

    /// <summary>A wrong input: the result says why in a sentence, and nothing was touched.</summary>
    private void Refused(ActionResult result, params string[] says)
    {
        Assert.True(result.Failed, "The action was not refused: " + result.Text);
        Assert.StartsWith("Error: ", result.Text);
        Assert.All(says, part => Assert.Contains(part, result.Text));
        Assert.Null(result.Picture);
        Assert.Empty(_hands.Log);
        Assert.Empty(_screen.Grabs);
        Assert.False(_operator.Changed);
    }

    // Looking.

    [Fact]
    public void A_new_operator_has_changed_nothing()
    {
        Assert.False(_operator.Changed);
    }

    [Fact]
    public void Look_takes_the_whole_screen_at_the_size_of_the_picture()
    {
        Picture picture = _operator.Look(_stop.Token);

        Assert.Equal(("image/jpeg", 1920, 1080), (picture.MediaType, picture.Width, picture.Height));
        Assert.Equal(new[] { (WholeScreen, 1920, 1080) }, _screen.Grabs);
        Assert.Equal(new[] { (1920, 1080, 80) }, _packed);
    }

    [Fact]
    public void Look_does_not_wait_when_nothing_has_changed()
    {
        _operator.Look(_stop.Token);

        Assert.Empty(_hands.Log);
        Assert.Single(_screen.Grabs);
    }

    [Fact]
    public void Look_packs_the_picture_with_the_quality_from_the_options()
    {
        _options.JpegQuality = 60;

        _operator.Look(_stop.Token);

        Assert.Equal(new[] { (1920, 1080, 60) }, _packed);
    }

    [Fact]
    public void Look_follows_the_longest_side_and_the_screen_of_the_moment()
    {
        _options.LongestSide = 1280;
        _operator.Look(_stop.Token);

        _screen.Bounds = new ScreenBox(0, 0, 1600, 900);
        _operator.Look(_stop.Token);

        Assert.Equal(new[] { (WholeScreen, 1280, 720), (new ScreenBox(0, 0, 1600, 900), 1280, 720) }, _screen.Grabs);
    }

    [Fact]
    public void Without_a_packer_of_its_own_the_picture_is_a_real_jpeg()
    {
        var plain = new Operator(_screen, _hands, _options);

        Picture picture = plain.Look(_stop.Token);

        Assert.Equal(("image/jpeg", 1920, 1080), (picture.MediaType, picture.Width, picture.Height));
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, picture.Bytes[..2]);
    }

    [Fact]
    public void Look_does_not_start_once_a_stop_was_asked_for()
    {
        _stop.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => _operator.Look(_stop.Token));

        Assert.Empty(_screen.Grabs);
    }

    [Fact]
    public void Look_passes_on_a_failure_of_the_screen()
    {
        _screen.Next = _ => throw new InvalidOperationException("The screen is locked.");

        var failure = Assert.Throws<InvalidOperationException>(() => _operator.Look(_stop.Token));

        Assert.Equal("The screen is locked.", failure.Message);
    }

    [Fact]
    public void Screenshot_gives_the_same_picture_as_Look()
    {
        ActionResult result = Do("screenshot");

        Assert.False(result.Failed, result.Text);
        Assert.Equal("", result.Text);
        Assert.NotNull(result.Picture);
        Assert.Equal((1920, 1080), (result.Picture!.Width, result.Picture.Height));
        Assert.Equal(new[] { (WholeScreen, 1920, 1080) }, _screen.Grabs);
        Assert.Equal(new[] { (1920, 1080, 80) }, _packed);
        Assert.Empty(_hands.Log);
        Assert.False(_operator.Changed);
    }

    [Fact]
    public void A_screen_that_fails_makes_screenshot_fail_with_its_message()
    {
        _screen.Next = _ => throw new InvalidOperationException("The screen is locked.");

        ActionResult result = Do("screenshot");

        Assert.True(result.Failed);
        Assert.Equal("Error: The screen is locked.", result.Text);
        Assert.Null(result.Picture);
    }

    [Fact]
    public void A_screen_without_a_size_makes_an_action_fail_instead_of_throw()
    {
        _screen.Bounds = new ScreenBox(0, 0, 0, 0);

        ActionResult result = Do("screenshot");

        Assert.True(result.Failed);
        Assert.Equal("Error: The screen has no size.", result.Text);
    }

    // Zoom.

    [Fact]
    public void Zoom_takes_just_that_part_from_the_real_pixels_of_the_screen()
    {
        ActionResult result = Do("zoom", """{"region": [300, 150, 600, 300]}""");

        // 400 x 200 real pixels. They would fit 4.8 times, but 3 times is the most.
        Assert.False(result.Failed, result.Text);
        Assert.Equal("", result.Text);
        Assert.Equal(new[] { (new ScreenBox(400, 200, 400, 200), 1200, 600) }, _screen.Grabs);
        Assert.Equal((1200, 600), (result.Picture!.Width, result.Picture.Height));
        Assert.Empty(_hands.Log);
        Assert.False(_operator.Changed);
    }

    [Theory]
    // A quarter of the picture is 1280 x 720 real pixels: enlarged 1.5 times it fills the picture size.
    [InlineData("[0, 0, 960, 540]", 0, 0, 1280, 720, 1920, 1080)]
    // The whole picture: the real pixels are made smaller, as in a screenshot.
    [InlineData("[0, 0, 1920, 1080]", 0, 0, 2560, 1440, 1920, 1080)]
    // A wide strip keeps its shape: the width is what stops it.
    [InlineData("[0, 270, 1920, 540]", 0, 360, 2560, 360, 1920, 270)]
    // A tall strip keeps its shape: the height is what stops it.
    [InlineData("[900, 0, 960, 1080]", 1200, 0, 80, 1440, 60, 1080)]
    // The last pixel of the picture.
    [InlineData("[1919, 1079, 1920, 1080]", 2558, 1438, 2, 2, 6, 6)]
    public void Zoom_fits_the_part_into_the_picture_size_and_keeps_its_shape(
        string region, int x, int y, int width, int height, int zoomedWidth, int zoomedHeight)
    {
        ActionResult result = Do("zoom", $$"""{"region": {{region}}}""");

        Assert.False(result.Failed, result.Text);
        Assert.Equal(new[] { (new ScreenBox(x, y, width, height), zoomedWidth, zoomedHeight) }, _screen.Grabs);
    }

    [Theory]
    [InlineData(80, 90)]
    [InlineData(90, 90)]
    [InlineData(95, 95)]
    public void Zoom_is_packed_sharp_enough_to_read_small_text(int quality, int used)
    {
        _options.JpegQuality = quality;

        Do("zoom", """{"region": [300, 150, 600, 300]}""");

        Assert.Equal(new[] { (1200, 600, used) }, _packed);
    }

    [Fact]
    public void Zoom_rounds_decimal_corners()
    {
        Do("zoom", """{"region": [299.6, 150.2, 600.4, 299.5]}""");

        Assert.Equal(new[] { (new ScreenBox(400, 200, 400, 200), 1200, 600) }, _screen.Grabs);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"region": null}""")]
    [InlineData("""{"region": "all"}""")]
    [InlineData("""{"region": []}""")]
    [InlineData("""{"region": [300, 150, 600]}""")]
    [InlineData("""{"region": [300, 150, 600, 300, 5]}""")]
    [InlineData("""{"region": [300, 150, "600", 300]}""")]
    [InlineData("""{"region": [300, 150, null, 300]}""")]
    [InlineData("""{"region": [[300, 150], [600, 300]]}""")]
    public void Zoom_without_four_numbers_is_refused(string json)
    {
        Refused(Do("zoom", json), "region", "[x0, y0, x1, y1]");
    }

    [Theory]
    // The corners are the wrong way round.
    [InlineData("[600, 300, 300, 150]")]
    [InlineData("[600, 150, 300, 300]")]
    [InlineData("[300, 300, 600, 150]")]
    // No width, no height.
    [InlineData("[300, 150, 300, 300]")]
    [InlineData("[300, 150, 600, 150]")]
    // Outside the picture.
    [InlineData("[-1, 0, 600, 300]")]
    [InlineData("[0, -1, 600, 300]")]
    [InlineData("[0, 0, 1921, 300]")]
    [InlineData("[0, 0, 600, 1081]")]
    [InlineData("[0, 0, 2560, 1440]")]
    [InlineData("[0, 0, 1e30, 300]")]
    public void Zoom_on_a_bad_region_is_refused_and_says_the_picture_size(string region)
    {
        Refused(Do("zoom", $$"""{"region": {{region}}}"""), "region", "1920 x 1080");
    }

    [Fact]
    public void A_screen_that_fails_makes_zoom_fail_with_its_message()
    {
        _screen.Next = _ => throw new InvalidOperationException("The screen is locked.");

        ActionResult result = Do("zoom", """{"region": [300, 150, 600, 300]}""");

        Assert.True(result.Failed);
        Assert.Equal("Error: The screen is locked.", result.Text);
    }

    // Where the mouse is.

    [Theory]
    [InlineData(1280, 720, "X=960, Y=540")]
    [InlineData(0, 0, "X=0, Y=0")]
    [InlineData(2559, 1439, "X=1919, Y=1079")]
    [InlineData(400, 200, "X=300, Y=150")]
    public void Cursor_position_is_told_in_pixels_of_the_picture(int screenX, int screenY, string text)
    {
        _hands.At = (screenX, screenY);

        ActionResult result = Do("cursor_position");

        Assert.False(result.Failed, result.Text);
        Assert.Equal(text, result.Text);
        Assert.Null(result.Picture);
        Assert.Empty(_hands.Log);
        Assert.False(_operator.Changed);
    }

    // Waiting.

    [Theory]
    [InlineData("2", "nap 2000")]
    [InlineData("1.5", "nap 1500")]
    [InlineData("0.25", "nap 250")]
    [InlineData("300", "nap 300000")]
    public void Wait_waits_that_many_seconds_and_touches_nothing(string seconds, string nap)
    {
        ActionResult result = Do("wait", $$"""{"duration": {{seconds}}}""");

        Ok(result);
        Assert.Equal(new[] { nap }, _hands.Log);
        Assert.False(_operator.Changed);
    }

    [Fact]
    public void Wait_of_no_time_is_fine_and_does_not_wait()
    {
        Ok(Do("wait", """{"duration": 0}"""));

        Assert.Empty(_hands.Log);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"duration": null}""")]
    [InlineData("""{"duration": "long"}""")]
    [InlineData("""{"duration": [2]}""")]
    [InlineData("""{"duration": -1}""")]
    [InlineData("""{"duration": -0.001}""")]
    [InlineData("""{"duration": 300.5}""")]
    [InlineData("""{"duration": 1e30}""")]
    public void Wait_without_a_time_from_0_to_300_seconds_is_refused(string json)
    {
        Refused(Do("wait", json), "duration", "300");
    }

    [Fact]
    public void A_stop_during_a_wait_goes_up()
    {
        _onNap = _ => _stop.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => Do("wait", """{"duration": 60}"""));
    }

    [Fact]
    public void The_wait_of_the_class_itself_ends_at_once_when_a_stop_comes()
    {
        var plain = new Operator(_screen, _hands, _options);
        _stop.CancelAfter(50);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.ThrowsAny<OperationCanceledException>(() => plain.Do("wait", Json.In("""{"duration": 60}"""), _stop.Token));

        Assert.InRange(clock.ElapsedMilliseconds, 0, 10_000);
    }

    [Fact]
    public void The_wait_of_the_class_itself_really_waits()
    {
        var plain = new Operator(_screen, _hands, _options);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Ok(plain.Do("wait", Json.In("""{"duration": 0.2}"""), _stop.Token));

        Assert.InRange(clock.ElapsedMilliseconds, 150, 10_000);
    }

    // Things that are not actions.

    [Theory]
    [InlineData("fly")]
    [InlineData("")]
    [InlineData("Left_Click")]
    [InlineData("left_click ")]
    public void An_unknown_action_is_refused_by_name(string action)
    {
        Refused(Do(action), "Unknown action", action);
    }

    [Fact]
    public void A_missing_action_or_input_is_refused_and_does_not_throw()
    {
        Refused(_operator.Do(null!, Json.In(), _stop.Token), "Unknown action");
        Refused(_operator.Do("zoom", null!, _stop.Token), "region");
    }

    [Theory]
    [InlineData("screenshot", """{}""")]
    [InlineData("zoom", """{"region": [300, 150, 600, 300]}""")]
    [InlineData("left_click", """{"coordinate": [960, 540]}""")]
    [InlineData("right_click", """{"coordinate": [960, 540]}""")]
    [InlineData("middle_click", """{"coordinate": [960, 540]}""")]
    [InlineData("double_click", """{"coordinate": [960, 540]}""")]
    [InlineData("triple_click", """{"coordinate": [960, 540]}""")]
    [InlineData("left_click_drag", """{"start_coordinate": [100, 100], "coordinate": [960, 540]}""")]
    [InlineData("mouse_move", """{"coordinate": [960, 540]}""")]
    [InlineData("left_mouse_down", """{}""")]
    [InlineData("left_mouse_up", """{}""")]
    [InlineData("cursor_position", """{}""")]
    [InlineData("scroll", """{"coordinate": [960, 540], "scroll_direction": "down", "scroll_amount": 3}""")]
    [InlineData("type", """{"text": "hello"}""")]
    [InlineData("key", """{"text": "ctrl+s"}""")]
    [InlineData("hold_key", """{"text": "shift", "duration": 1}""")]
    [InlineData("wait", """{"duration": 1}""")]
    public void Every_one_of_the_17_actions_of_the_tool_set_is_carried_out(string action, string json)
    {
        ActionResult result = Do(action, json);

        Assert.False(result.Failed, result.Text);
        bool shows = action is "screenshot" or "zoom";
        Assert.Equal(shows, result.Picture != null);
        bool changes = action is not ("screenshot" or "zoom" or "cursor_position" or "wait");
        Assert.Equal(changes, _operator.Changed);
    }

    [Fact]
    public void LetGo_is_passed_on_to_the_hands()
    {
        _operator.LetGo();

        Assert.Equal(new[] { "letgo" }, _hands.Log);
    }

    // The mouse.

    private const string Middle = """{"coordinate": [960, 540]}""";

    [Fact]
    public void A_left_click_tells_the_app_moves_there_clicks_and_takes_a_breath()
    {
        Ok(Do("left_click", Middle));

        Assert.Equal(new[] { "point 1280,720", "move 1280,720", "click Left x1", "nap 80" }, BeforeCalm);
    }

    [Theory]
    [InlineData("left_click", "click Left x1")]
    [InlineData("right_click", "click Right x1")]
    [InlineData("middle_click", "click Middle x1")]
    [InlineData("double_click", "click Left x2")]
    [InlineData("triple_click", "click Left x3")]
    public void Each_click_presses_its_button_as_often_as_its_name_says(string action, string click)
    {
        Ok(Do(action, Middle));

        Assert.Equal(new[] { "move 1280,720", click }, Acts);
    }

    [Theory]
    [InlineData("left_click", "click Left x1")]
    [InlineData("right_click", "click Right x1")]
    [InlineData("middle_click", "click Middle x1")]
    [InlineData("double_click", "click Left x2")]
    [InlineData("triple_click", "click Left x3")]
    public void A_click_without_a_point_clicks_where_the_mouse_is(string action, string click)
    {
        Ok(Do(action));

        Assert.Equal(new[] { $"point {_hands.At.X},{_hands.At.Y}", click, "nap 80" }, BeforeCalm);
    }

    [Theory]
    [InlineData("[0, 0]", "move 0,0")]
    [InlineData("[1919, 1079]", "move 2559,1439")]
    [InlineData("[300, 150]", "move 400,200")]
    [InlineData("[959.6, 540.4]", "move 1280,720")]
    [InlineData("[959.5, 539.5]", "move 1280,720")]
    [InlineData("[960.0, 540.0]", "move 1280,720")]
    [InlineData("[-0.4, 1079.4]", "move 0,1439")]
    public void A_point_of_the_picture_whole_or_decimal_becomes_a_point_of_the_real_screen(string point, string move)
    {
        Ok(Do("left_click", $$"""{"coordinate": {{point}}}"""));

        Assert.Equal(new[] { move, "click Left x1" }, Acts);
    }

    [Fact]
    public void A_screen_that_does_not_start_at_zero_keeps_its_offset()
    {
        _screen.Bounds = new ScreenBox(-1920, 100, 1920, 1080);

        Do("left_click", """{"coordinate": [0, 0]}""");
        Do("left_click", """{"coordinate": [1919, 1079]}""");

        Assert.Equal(new[] { "point -1920,100", "move -1920,100", "click Left x1", "nap 80", "point -1,1179", "move -1,1179", "click Left x1", "nap 80" }, BeforeCalm);
    }

    [Fact]
    public void Each_action_uses_the_screen_of_the_moment()
    {
        Do("left_click", Middle);
        _screen.Bounds = new ScreenBox(0, 0, 1920, 1080);
        Do("left_click", Middle);

        Assert.Equal(new[] { "move 1280,720", "click Left x1", "move 960,540", "click Left x1" }, Acts);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(0)]
    [InlineData(400)]
    public void The_mouse_glides_to_its_point_in_the_time_from_the_options(int glideMs)
    {
        _options.GlideMs = glideMs;

        Do("left_click", Middle);
        Do("mouse_move", """{"coordinate": [300, 150]}""");

        Assert.Equal(new[] { glideMs, glideMs }, _watch.Glides);
    }

    [Fact]
    public void Mouse_move_tells_the_app_and_glides_to_the_point()
    {
        Ok(Do("mouse_move", Middle));

        Assert.Equal(new[] { "point 1280,720", "move 1280,720", "nap 80" }, _hands.Log);
    }

    [Fact]
    public void Left_mouse_down_presses_where_the_mouse_is_and_keeps_holding()
    {
        Ok(Do("left_mouse_down"));

        Assert.Equal(new[] { "down Left", "nap 80" }, _hands.Log);
    }

    [Fact]
    public void Left_mouse_up_lets_the_button_go_where_the_mouse_is()
    {
        Ok(Do("left_mouse_up"));

        Assert.Equal(new[] { "up Left", "nap 80" }, BeforeCalm);
    }

    [Fact]
    public void An_operator_works_without_anyone_to_tell_where_the_mouse_goes()
    {
        var plain = new Operator(_screen, _hands, _options, Nap, Pack);

        Ok(plain.Do("left_click", Json.In(Middle), _stop.Token));

        Assert.Equal(new[] { "move 1280,720", "click Left x1", "nap 80" }, BeforeCalm);
    }

    // Keys held during a click.

    [Theory]
    [InlineData("shift", "10")]
    [InlineData("ctrl", "11")]
    [InlineData("alt", "12")]
    [InlineData("super", "5B")]
    public void The_key_named_in_text_is_held_during_the_click_and_let_go_before_the_breath(string text, string key)
    {
        Ok(Do("left_click", $$"""{"coordinate": [960, 540], "text": "{{text}}"}"""));

        Assert.Equal(new[] { "point 1280,720", "move 1280,720", $"keydown {key}", "click Left x1", $"keyup {key}", "nap 80" }, BeforeCalm);
    }

    [Fact]
    public void Several_keys_go_down_in_order_and_come_up_the_other_way_round()
    {
        Ok(Do("left_click", """{"coordinate": [960, 540], "text": "ctrl+shift"}"""));

        Assert.Equal(new[] { "move 1280,720", "keydown 11", "keydown 10", "click Left x1", "keyup 10", "keyup 11" }, Acts);
    }

    [Theory]
    [InlineData("ctrl shift")]
    [InlineData("ctrl+shift ctrl")]
    [InlineData("Control_L+Shift_R")]
    public void The_keys_to_hold_are_understood_in_other_spellings_and_each_is_held_once(string text)
    {
        Ok(Do("left_click", $$"""{"text": "{{text}}"}"""));

        Assert.Equal(new[] { "keydown 11", "keydown 10", "click Left x1", "keyup 10", "keyup 11" }, Acts);
    }

    [Theory]
    [InlineData("right_click", "click Right x1")]
    [InlineData("middle_click", "click Middle x1")]
    [InlineData("double_click", "click Left x2")]
    [InlineData("triple_click", "click Left x3")]
    public void Every_kind_of_click_holds_the_keys_named_in_text(string action, string click)
    {
        Ok(Do(action, """{"text": "ctrl"}"""));

        Assert.Equal(new[] { "keydown 11", click, "keyup 11" }, Acts);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("null")]
    public void A_click_with_an_empty_text_holds_no_key(string text)
    {
        Ok(Do("left_click", $$"""{"text": {{text}}}"""));

        Assert.Equal(new[] { "click Left x1" }, Acts);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("ctrl+a")]
    [InlineData("Return")]
    [InlineData("shift+Tab")]
    [InlineData("ctrl a")]
    public void A_click_with_a_key_that_is_not_a_modifier_is_refused(string text)
    {
        Refused(Do("left_click", $$"""{"coordinate": [960, 540], "text": "{{text}}"}"""), "text", "shift, ctrl, alt, super");
    }

    [Fact]
    public void A_click_with_an_unknown_key_name_is_refused_in_the_words_of_the_key_names()
    {
        Keys.Parse("hyper", out string problem);

        ActionResult result = Do("left_click", """{"coordinate": [960, 540], "text": "hyper"}""");

        Refused(result, "Unknown key name: hyper");
        Assert.Equal("Error: " + problem, result.Text);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("[\"ctrl\"]")]
    [InlineData("true")]
    public void A_click_with_a_text_that_is_no_text_is_refused(string text)
    {
        Refused(Do("left_click", $$"""{"coordinate": [960, 540], "text": {{text}}}"""), "text");
    }

    // Wrong points.

    [Theory]
    [InlineData("[1920, 0]", "(1920, 0)")]
    [InlineData("[0, 1080]", "(0, 1080)")]
    [InlineData("[-1, 5]", "(-1, 5)")]
    [InlineData("[5000, 5000]", "(5000, 5000)")]
    [InlineData("[1919.5, 5]", "(1920, 5)")]
    [InlineData("[1e30, 5]", "(2147483647, 5)")]
    [InlineData("[5, -1e30]", "(5, -2147483648)")]
    public void A_point_outside_the_picture_is_refused_with_the_point_and_the_picture_size(string point, string named)
    {
        Refused(Do("left_click", $$"""{"coordinate": {{point}}}"""), named, "1920 x 1080");
    }

    [Theory]
    [InlineData("left_click")]
    [InlineData("right_click")]
    [InlineData("middle_click")]
    [InlineData("double_click")]
    [InlineData("triple_click")]
    [InlineData("mouse_move")]
    public void Every_action_with_a_point_refuses_one_outside_the_picture(string action)
    {
        Refused(Do(action, """{"coordinate": [1920, 1080]}"""), "(1920, 1080)", "1920 x 1080");
    }

    [Theory]
    [InlineData("\"960,540\"")]
    [InlineData("[960]")]
    [InlineData("[960, 540, 1]")]
    [InlineData("[960, \"540\"]")]
    [InlineData("[null, 540]")]
    [InlineData("[[960, 540]]")]
    [InlineData("{\"x\": 960, \"y\": 540}")]
    [InlineData("960")]
    [InlineData("true")]
    [InlineData("[]")]
    public void A_point_that_is_not_two_numbers_is_refused(string point)
    {
        Refused(Do("left_click", $$"""{"coordinate": {{point}}}"""), "coordinate", "[x, y]");
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"coordinate": null}""")]
    [InlineData("""{"Coordinate": [960, 540]}""")]
    public void Mouse_move_without_a_point_is_refused(string json)
    {
        Refused(Do("mouse_move", json), "coordinate", "missing");
    }

    // The wait between two actions of one group.

    /// <summary>The waits after the breath of the action, which is 80 ms with the usual options.</summary>
    private string[] AfterBreath => _hands.Log.Skip(_hands.Log.LastIndexOf("nap 80") + 1).ToArray();

    [Theory]
    [InlineData("key", """{"text": "super"}""")]
    [InlineData("key", """{"text": "super+r"}""")]
    [InlineData("key", """{"text": "Return"}""")]
    [InlineData("double_click", Middle)]
    [InlineData("type", """{"text": "notepad\n"}""")]
    public void What_may_open_a_window_waits_until_the_screen_was_still_for_a_while(string action, string json)
    {
        Ok(Do(action, json));

        Assert.Equal(new[] { "nap 100", "nap 100", "nap 100", "nap 100" }, AfterBreath);
    }

    [Theory]
    [InlineData("left_click", Middle)]
    [InlineData("right_click", Middle)]
    [InlineData("left_mouse_up", "{}")]
    [InlineData("key", """{"text": "ctrl+l"}""")]
    [InlineData("key", """{"text": "alt+F4"}""")]
    [InlineData("key", """{"text": "Escape"}""")]
    [InlineData("key", """{"text": "F5"}""")]
    public void What_may_change_a_window_waits_for_one_calm_look(string action, string json)
    {
        Ok(Do(action, json));

        Assert.Equal(new[] { "nap 60" }, AfterBreath);
    }

    [Theory]
    [InlineData("type", """{"text": "hello"}""")]
    [InlineData("key", """{"text": "Tab"}""")]
    [InlineData("key", """{"text": "a"}""")]
    [InlineData("key", """{"text": "Down"}""")]
    [InlineData("scroll", """{"scroll_direction": "down"}""")]
    [InlineData("mouse_move", Middle)]
    public void Other_actions_wait_no_longer_than_before(string action, string json)
    {
        Ok(Do(action, json));

        Assert.Empty(AfterBreath);
        Assert.Empty(_screen.Grabs);
    }

    [Fact]
    public void A_window_that_opens_late_starts_the_count_again_so_nothing_is_typed_before_it_is_there()
    {
        // Two looks without a change, then the window comes in on the third and is still from then on.
        _screen.Next = look => (byte)(look < 3 ? 0 : 200);

        Ok(Do("key", """{"text": "Return"}"""));

        Assert.Equal(7, AfterBreath.Length);
    }

    [Fact]
    public void A_screen_that_never_gets_still_holds_the_group_no_longer_than_the_longest_calm_wait()
    {
        _screen.Next = look => (byte)(look % 2 * 200);

        Ok(Do("key", """{"text": "Return"}"""));
        Assert.Equal(15, AfterBreath.Length);

        _hands.Log.Clear();
        Ok(Do("left_click", Middle));
        Assert.Equal(10, AfterBreath.Length);
    }

    [Fact]
    public void Words_typed_into_the_start_menu_wait_for_what_it_finds()
    {
        Do("key", """{"text": "super"}""");
        _hands.Log.Clear();

        Ok(Do("type", """{"text": "notepad"}"""));
        Assert.Equal(4, AfterBreath.Length);

        Do("key", """{"text": "Return"}""");
        _hands.Log.Clear();
        Ok(Do("type", """{"text": "hello"}"""));
        Assert.Empty(AfterBreath);
    }

    [Fact]
    public void Look_does_not_wait_again_after_the_long_wait()
    {
        Do("key", """{"text": "Return"}""");
        _hands.Log.Clear();

        _operator.Look(_stop.Token);

        Assert.Empty(_hands.Log);
        Assert.False(_operator.Changed);
    }

    [Theory]
    [InlineData("type", """{"text": "hello"}""")]
    [InlineData("wait", """{"duration": 1}""")]
    public void Look_waits_again_when_something_came_after_the_long_wait(string action, string json)
    {
        Do("key", """{"text": "Return"}""");
        Do(action, json);
        _hands.Log.Clear();

        _operator.Look(_stop.Token);

        Assert.Equal(new[] { "nap 120", "nap 120" }, _hands.Log);
    }

    [Fact]
    public void A_stop_during_the_wait_between_actions_goes_up_with_every_key_let_go()
    {
        _onNap = ms => { if (ms == 100) _stop.Cancel(); };

        Assert.Throws<OperationCanceledException>(() => Do("key", """{"text": "super"}"""));

        Assert.Equal(Acts.Count(line => line.Contains("down")), Acts.Count(line => line.Contains("up")));
        Assert.True(_operator.Changed);
    }

    [Fact]
    public void With_no_calm_wait_in_the_options_no_action_waits_for_the_screen()
    {
        _options.CalmMostMs = 0;

        Ok(Do("key", """{"text": "Return"}"""));

        Assert.Empty(AfterBreath);
    }

    // Changed, and the breath after an action.

    [Theory]
    [InlineData("left_click")]
    [InlineData("right_click")]
    [InlineData("middle_click")]
    [InlineData("double_click")]
    [InlineData("triple_click")]
    [InlineData("mouse_move")]
    [InlineData("left_mouse_down")]
    [InlineData("left_mouse_up")]
    public void After_a_mouse_action_the_screen_may_have_changed_and_the_program_gets_a_breath(string action)
    {
        _options.AfterActionMs = 35;

        Ok(Do(action, Middle));

        Assert.True(_operator.Changed);
        Assert.Equal("nap 35", BeforeCalm.Last());
        Assert.Single(BeforeCalm, line => line.StartsWith("nap "));
    }

    [Fact]
    public void With_no_breath_in_the_options_only_the_calm_look_is_waited_for()
    {
        _options.AfterActionMs = 0;

        Ok(Do("left_click", Middle));

        Assert.Equal(new[] { "nap 60" }, Naps);
    }

    [Fact]
    public void After_an_action_Look_waits_for_a_calm_screen_first()
    {
        Do("left_click", Middle);
        _hands.Log.Clear();
        _screen.Grabs.Clear();

        _operator.Look(_stop.Token);

        Assert.Equal(new[] { "nap 120", "nap 120" }, _hands.Log);
        Assert.Equal(new[] { (WholeScreen, 192, 108), (WholeScreen, 192, 108), (WholeScreen, 1920, 1080) }, _screen.Grabs);
        Assert.False(_operator.Changed);
    }

    [Fact]
    public void Look_waits_once_for_one_change()
    {
        Do("left_click", Middle);
        _operator.Look(_stop.Token);
        _hands.Log.Clear();
        _screen.Grabs.Clear();

        _operator.Look(_stop.Token);

        Assert.Empty(_hands.Log);
        Assert.Equal(new[] { (WholeScreen, 1920, 1080) }, _screen.Grabs);
    }

    [Fact]
    public void Screenshot_after_an_action_waits_for_calm_and_clears_Changed()
    {
        Do("left_click", Middle);
        _hands.Log.Clear();

        ActionResult result = Do("screenshot");

        Assert.NotNull(result.Picture);
        Assert.Equal(new[] { "nap 120", "nap 120" }, _hands.Log);
        Assert.False(_operator.Changed);
    }

    [Fact]
    public void Zoom_after_an_action_waits_for_calm_but_the_whole_screen_is_still_unseen()
    {
        Do("left_click", Middle);
        _hands.Log.Clear();
        _screen.Grabs.Clear();

        ActionResult result = Do("zoom", """{"region": [300, 150, 600, 300]}""");

        Assert.NotNull(result.Picture);
        Assert.Equal(new[] { "nap 120", "nap 120" }, _hands.Log);
        Assert.Equal(new[] { (WholeScreen, 192, 108), (WholeScreen, 192, 108), (new ScreenBox(400, 200, 400, 200), 1200, 600) }, _screen.Grabs);
        Assert.True(_operator.Changed);
    }

    [Fact]
    public void Cursor_position_and_wait_do_not_count_as_having_seen_the_screen()
    {
        Do("left_click", Middle);

        Do("cursor_position");
        Do("wait", """{"duration": 1}""");

        Assert.True(_operator.Changed);
    }

    [Fact]
    public void A_stop_during_the_wait_for_calm_goes_up_and_the_change_is_not_forgotten()
    {
        Do("left_click", Middle);
        _onNap = ms => { if (ms == 120) _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => _operator.Look(_stop.Token));

        Assert.True(_operator.Changed);
    }

    [Fact]
    public void A_wrong_input_does_not_count_as_a_change()
    {
        Do("left_click", """{"coordinate": [5000, 5000]}""");
        Do("mouse_move");

        Assert.False(_operator.Changed);
    }

    // Hands that fail, and a stop, in the middle of a mouse action.

    [Fact]
    public void Hands_that_fail_make_the_action_fail_with_their_message()
    {
        _hands.After = line => { if (line.StartsWith("click")) throw new InvalidOperationException("The mouse is gone."); };

        ActionResult result = Do("left_click", Middle);

        Assert.True(result.Failed);
        Assert.Equal("Error: The mouse is gone.", result.Text);
        Assert.Null(result.Picture);
    }

    [Fact]
    public void An_action_that_failed_halfway_still_counts_as_a_change_and_takes_no_breath()
    {
        _hands.After = line => { if (line.StartsWith("click")) throw new InvalidOperationException("The mouse is gone."); };

        Do("left_click", Middle);

        Assert.True(_operator.Changed);
        Assert.Empty(Naps);
    }

    [Fact]
    public void The_keys_held_for_a_click_are_let_go_when_the_click_fails()
    {
        _hands.After = line => { if (line.StartsWith("click")) throw new InvalidOperationException("The mouse is gone."); };

        ActionResult result = Do("left_click", """{"coordinate": [960, 540], "text": "ctrl+shift"}""");

        Assert.Equal("Error: The mouse is gone.", result.Text);
        Assert.Equal(new[] { "move 1280,720", "keydown 11", "keydown 10", "click Left x1", "keyup 10", "keyup 11" }, Acts);
    }

    [Fact]
    public void The_keys_held_for_a_click_are_let_go_when_the_hands_are_stopped()
    {
        _hands.After = line => { if (line.StartsWith("click")) throw new OperationCanceledException(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("left_click", """{"coordinate": [960, 540], "text": "ctrl+shift"}"""));

        Assert.Equal(new[] { "move 1280,720", "keydown 11", "keydown 10", "click Left x1", "keyup 10", "keyup 11" }, Acts);
    }

    [Fact]
    public void A_stop_that_comes_while_the_keys_go_down_lets_them_go_and_does_not_click()
    {
        _hands.After = line => { if (line == "keydown 11") _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("left_click", """{"coordinate": [960, 540], "text": "ctrl"}"""));

        Assert.Equal(new[] { "move 1280,720", "keydown 11", "keyup 11" }, Acts);
    }

    [Theory]
    [InlineData("left_click", """{"coordinate": [960, 540], "text": "super"}""")]
    [InlineData("scroll", """{"coordinate": [960, 540], "scroll_direction": "down", "text": "super"}""")]
    public void A_stop_that_comes_while_the_mouse_glides_presses_no_key_at_all(string action, string json)
    {
        // Pressed and let go alone, the super key would open the Start menu after the person said stop.
        _hands.After = line => { if (line == "move 1280,720") _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do(action, json));

        Assert.Equal(new[] { "move 1280,720" }, Acts);
    }

    [Fact]
    public void A_stop_that_comes_between_two_keys_going_down_presses_no_more_of_them()
    {
        _hands.After = line => { if (line == "keydown 11") _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("key", WithText("ctrl+shift+s")));

        Assert.Equal(new[] { "keydown 11", "keyup 11" }, Acts);
    }

    [Fact]
    public void A_key_that_fails_on_its_way_down_is_let_go_all_the_same()
    {
        _hands.After = line => { if (line == "keydown 10") throw new InvalidOperationException("The keyboard is gone."); };

        ActionResult result = Do("left_click", """{"coordinate": [960, 540], "text": "ctrl+shift"}""");

        Assert.Equal("Error: The keyboard is gone.", result.Text);
        Assert.Equal(new[] { "move 1280,720", "keydown 11", "keydown 10", "keyup 10", "keyup 11" }, Acts);
    }

    [Fact]
    public void One_key_that_cannot_be_let_go_does_not_keep_the_others_down_and_the_brain_is_told()
    {
        _hands.After = line => { if (line == "keyup 10") throw new InvalidOperationException("The key is stuck."); };

        ActionResult result = Do("left_click", """{"coordinate": [960, 540], "text": "ctrl+shift"}""");

        Assert.True(result.Failed);
        Assert.Equal("Error: The key is stuck.", result.Text);
        Assert.Equal(new[] { "move 1280,720", "keydown 11", "keydown 10", "click Left x1", "keyup 10", "keyup 11" }, Acts);
    }

    [Fact]
    public void A_key_that_cannot_be_let_go_does_not_turn_a_stop_into_a_result()
    {
        _hands.After = line =>
        {
            if (line.StartsWith("click")) throw new OperationCanceledException();
            if (line == "keyup 10") throw new InvalidOperationException("The key is stuck.");
        };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("left_click", """{"coordinate": [960, 540], "text": "ctrl+shift"}"""));

        Assert.Equal(new[] { "move 1280,720", "keydown 11", "keydown 10", "click Left x1", "keyup 10", "keyup 11" }, Acts);
    }

    [Theory]
    [InlineData("left_click")]
    [InlineData("double_click")]
    [InlineData("mouse_move")]
    [InlineData("left_mouse_down")]
    [InlineData("left_mouse_up")]
    [InlineData("screenshot")]
    [InlineData("cursor_position")]
    [InlineData("fly")]
    public void No_action_starts_once_a_stop_was_asked_for(string action)
    {
        _stop.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => Do(action, Middle));

        Assert.Empty(_hands.Log);
        Assert.Empty(_screen.Grabs);
        Assert.False(_operator.Changed);
    }

    [Fact]
    public void A_stop_right_before_the_mouse_moves_goes_up_and_nothing_is_clicked()
    {
        var stopping = new Operator(_screen, _hands, _options, Nap, Pack, (_, _) => _stop.Cancel());

        Assert.ThrowsAny<OperationCanceledException>(() => stopping.Do("left_click", Json.In(Middle), _stop.Token));

        Assert.Empty(_hands.Log);
    }

    [Fact]
    public void A_stop_during_the_breath_after_a_click_goes_up()
    {
        _onNap = _ => _stop.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => Do("left_click", Middle));

        Assert.Equal(new[] { "move 1280,720", "click Left x1" }, Acts);
    }

    [Fact]
    public void Left_mouse_down_lets_the_button_go_when_a_stop_comes_during_its_breath()
    {
        _onNap = _ => _stop.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => Do("left_mouse_down"));

        Assert.Equal(new[] { "down Left", "up Left" }, _hands.Log);
    }

    [Fact]
    public void Left_mouse_down_lets_the_button_go_when_the_press_fails()
    {
        _hands.After = line => { if (line == "down Left") throw new InvalidOperationException("The mouse is gone."); };

        ActionResult result = Do("left_mouse_down");

        Assert.Equal("Error: The mouse is gone.", result.Text);
        Assert.Equal(new[] { "down Left", "up Left" }, _hands.Log);
    }

    [Fact]
    public void The_button_of_left_mouse_down_stays_down_through_the_next_actions_until_left_mouse_up()
    {
        Ok(Do("left_mouse_down"));
        Ok(Do("mouse_move", Middle));
        Ok(Do("wait", """{"duration": 1}"""));
        Do("mouse_move", """{"coordinate": [5000, 5000]}""");
        Ok(Do("left_mouse_up"));

        Assert.Equal(new[] { "down Left", "move 1280,720", "up Left" }, Acts);
    }

    [Fact]
    public void What_a_failed_action_held_is_let_go_once_and_not_again_by_the_next_action()
    {
        _hands.After = line => { if (line.StartsWith("click")) throw new InvalidOperationException("The mouse is gone."); };
        Do("left_click", """{"text": "ctrl"}""");
        _hands.After = null;
        _hands.Log.Clear();

        Ok(Do("left_click", """{"text": "shift"}"""));

        Assert.Equal(new[] { "keydown 10", "click Left x1", "keyup 10" }, Acts);
    }

    // Dragging.

    /// <summary>From the picture point 100,100, which is the screen point 134,134, to the middle.</summary>
    private const string Drag = """{"start_coordinate": [100, 100], "coordinate": [960, 540]}""";

    private static readonly string DragPause = $"nap {Operator.DragPauseMs}";

    [Fact]
    public void A_drag_presses_at_the_start_waits_glides_to_the_end_waits_and_lets_go()
    {
        Ok(Do("left_click_drag", Drag));

        Assert.Equal(new[]
        {
            "point 134,134", "move 134,134", "down Left", DragPause,
            "point 1280,720", "move 1280,720", DragPause, "up Left", "nap 80",
        }, _hands.Log);
    }

    [Theory]
    [InlineData(90, 270)]
    [InlineData(200, 600)]
    [InlineData(50, 250)]
    [InlineData(0, 250)]
    public void The_drag_itself_glides_three_times_slower_and_never_faster_than_a_quarter_second(int glideMs, int dragMs)
    {
        _options.GlideMs = glideMs;

        Do("left_click_drag", Drag);

        Assert.Equal(new[] { glideMs, dragMs }, _watch.Glides);
    }

    [Fact]
    public void The_keys_named_in_text_are_held_for_the_whole_drag()
    {
        Ok(Do("left_click_drag", """{"start_coordinate": [100, 100], "coordinate": [960, 540], "text": "ctrl+shift"}"""));

        Assert.Equal(new[]
        {
            "move 134,134", "keydown 11", "keydown 10", "down Left",
            "move 1280,720", "up Left", "keyup 10", "keyup 11",
        }, Acts);
    }

    [Fact]
    public void A_drag_lets_the_button_and_the_keys_go_when_the_move_fails()
    {
        _hands.After = line => { if (line == "move 1280,720") throw new InvalidOperationException("The mouse is gone."); };

        ActionResult result = Do("left_click_drag", """{"start_coordinate": [100, 100], "coordinate": [960, 540], "text": "shift"}""");

        Assert.True(result.Failed);
        Assert.Equal("Error: The mouse is gone.", result.Text);
        Assert.Equal(new[] { "move 134,134", "keydown 10", "down Left", "move 1280,720", "up Left", "keyup 10" }, Acts);
        Assert.True(_operator.Changed);
    }

    [Fact]
    public void A_drag_lets_the_button_and_the_keys_go_when_the_move_is_stopped()
    {
        _hands.After = line => { if (line == "move 1280,720") throw new OperationCanceledException(); };

        Assert.ThrowsAny<OperationCanceledException>(() =>
            Do("left_click_drag", """{"start_coordinate": [100, 100], "coordinate": [960, 540], "text": "shift"}"""));

        Assert.Equal(new[] { "move 134,134", "keydown 10", "down Left", "move 1280,720", "up Left", "keyup 10" }, Acts);
    }

    [Fact]
    public void A_drag_lets_the_button_go_when_a_stop_comes_right_after_the_press()
    {
        _hands.After = line => { if (line == "down Left") _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("left_click_drag", Drag));

        Assert.Equal(new[] { "move 134,134", "down Left", "up Left" }, Acts);
    }

    [Fact]
    public void A_drag_lets_the_button_go_when_a_stop_comes_before_the_mouse_sets_off()
    {
        var stopping = new Operator(_screen, _hands, _options, Nap, Pack, (x, _) => { if (x == 1280) _stop.Cancel(); });

        Assert.ThrowsAny<OperationCanceledException>(() => stopping.Do("left_click_drag", Json.In(Drag), _stop.Token));

        Assert.Equal(new[] { "move 134,134", "down Left", "up Left" }, Acts);
    }

    [Fact]
    public void A_drag_lets_the_button_go_when_a_stop_comes_in_the_wait_before_the_release()
    {
        int pauses = 0;
        _onNap = ms => { if (ms == Operator.DragPauseMs && ++pauses == 2) _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("left_click_drag", Drag));

        Assert.Equal(new[] { "move 134,134", "down Left", "move 1280,720", "up Left" }, Acts);
    }

    [Fact]
    public void A_drag_does_not_press_when_a_stop_comes_on_the_way_to_the_start()
    {
        _hands.After = line => { if (line == "move 134,134") _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("left_click_drag", Drag));

        Assert.Equal(new[] { "move 134,134" }, Acts);
    }

    [Theory]
    [InlineData("""{}""", "start_coordinate")]
    [InlineData("""{"coordinate": [960, 540]}""", "start_coordinate")]
    [InlineData("""{"start_coordinate": [100, 100]}""", "coordinate")]
    [InlineData("""{"start_coordinate": [100, 100], "coordinate": null}""", "coordinate")]
    public void A_drag_without_both_points_is_refused_and_names_the_missing_one(string json, string missing)
    {
        Refused(Do("left_click_drag", json), $"The parameter {missing} is missing");
    }

    [Theory]
    [InlineData("""{"start_coordinate": [1920, 100], "coordinate": [960, 540]}""", "(1920, 100) in start_coordinate")]
    [InlineData("""{"start_coordinate": [100, 100], "coordinate": [960, 1080]}""", "(960, 1080) in coordinate")]
    [InlineData("""{"start_coordinate": [-5, -5], "coordinate": [9999, 9999]}""", "(-5, -5) in start_coordinate")]
    public void A_drag_with_a_point_outside_the_picture_is_refused_before_the_mouse_moves(string json, string named)
    {
        Refused(Do("left_click_drag", json), named, "1920 x 1080");
    }

    [Fact]
    public void A_drag_with_a_key_that_is_not_a_modifier_is_refused_before_the_mouse_moves()
    {
        Refused(Do("left_click_drag", """{"start_coordinate": [100, 100], "coordinate": [960, 540], "text": "a"}"""), "text", "shift, ctrl, alt, super");
    }

    // Scrolling.

    [Theory]
    [InlineData("up", "wheel 5")]
    [InlineData("down", "wheel -5")]
    [InlineData("left", "wheel -5 sideways")]
    [InlineData("right", "wheel 5 sideways")]
    public void Scroll_moves_to_the_point_and_turns_the_wheel_the_way_asked(string direction, string wheel)
    {
        Ok(Do("scroll", $$"""{"coordinate": [960, 540], "scroll_direction": "{{direction}}", "scroll_amount": 5}"""));

        Assert.Equal(new[] { "point 1280,720", "move 1280,720", wheel, "nap 80" }, _hands.Log);
        Assert.Equal(new[] { 90 }, _watch.Glides);
    }

    [Theory]
    [InlineData("up", "wheel 3")]
    [InlineData("down", "wheel -3")]
    [InlineData("left", "wheel -3 sideways")]
    [InlineData("right", "wheel 3 sideways")]
    public void Scroll_without_an_amount_turns_three_clicks_and_without_a_point_stays_where_the_mouse_is(string direction, string wheel)
    {
        Ok(Do("scroll", $$"""{"scroll_direction": "{{direction}}"}"""));

        Assert.Equal(new[] { $"point {_hands.At.X},{_hands.At.Y}", wheel, "nap 80" }, _hands.Log);
    }

    [Theory]
    [InlineData("1", "wheel -1")]
    [InlineData("100", "wheel -100")]
    [InlineData("2.6", "wheel -3")]
    [InlineData("7.0", "wheel -7")]
    [InlineData("null", "wheel -3")]
    public void Scroll_takes_from_1_to_100_clicks_whole_or_decimal(string amount, string wheel)
    {
        Ok(Do("scroll", $$"""{"scroll_direction": "down", "scroll_amount": {{amount}}}"""));

        Assert.Equal(new[] { wheel }, Acts);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("101")]
    [InlineData("0.4")]
    [InlineData("1e30")]
    [InlineData("\"five\"")]
    [InlineData("[3]")]
    [InlineData("true")]
    public void Scroll_by_an_amount_that_is_not_from_1_to_100_is_refused(string amount)
    {
        Refused(Do("scroll", $$"""{"coordinate": [960, 540], "scroll_direction": "down", "scroll_amount": {{amount}}}"""), "scroll_amount", "from 1 to 100");
    }

    [Theory]
    [InlineData("""{"coordinate": [960, 540]}""")]
    [InlineData("""{"coordinate": [960, 540], "scroll_direction": null}""")]
    [InlineData("""{"coordinate": [960, 540], "scroll_direction": "sideways"}""")]
    [InlineData("""{"coordinate": [960, 540], "scroll_direction": ""}""")]
    [InlineData("""{"coordinate": [960, 540], "scroll_direction": 5}""")]
    [InlineData("""{"coordinate": [960, 540], "scroll_direction": ["down"]}""")]
    public void Scroll_without_one_of_the_four_directions_is_refused(string json)
    {
        Refused(Do("scroll", json), "scroll_direction", "\"up\"", "\"down\"", "\"left\"", "\"right\"");
    }

    [Theory]
    [InlineData("Down")]
    [InlineData("DOWN")]
    [InlineData(" down ")]
    public void A_direction_written_another_way_is_still_understood(string direction)
    {
        Ok(Do("scroll", $$"""{"scroll_direction": "{{direction}}"}"""));

        Assert.Equal(new[] { "wheel -3" }, Acts);
    }

    [Fact]
    public void The_keys_named_in_text_are_held_while_the_wheel_turns()
    {
        Ok(Do("scroll", """{"coordinate": [960, 540], "scroll_direction": "up", "scroll_amount": 2, "text": "ctrl"}"""));

        Assert.Equal(new[] { "point 1280,720", "move 1280,720", "keydown 11", "wheel 2", "keyup 11", "nap 80" }, _hands.Log);
    }

    [Fact]
    public void Scroll_lets_the_keys_go_when_the_wheel_fails()
    {
        _hands.After = line => { if (line.StartsWith("wheel")) throw new InvalidOperationException("The wheel is gone."); };

        ActionResult result = Do("scroll", """{"scroll_direction": "up", "text": "ctrl+shift"}""");

        Assert.Equal("Error: The wheel is gone.", result.Text);
        Assert.Equal(new[] { "keydown 11", "keydown 10", "wheel 3", "keyup 10", "keyup 11" }, Acts);
    }

    [Fact]
    public void Scroll_at_a_point_outside_the_picture_is_refused()
    {
        Refused(Do("scroll", """{"coordinate": [1920, 5], "scroll_direction": "down"}"""), "(1920, 5)", "1920 x 1080");
    }

    [Fact]
    public void Scroll_with_a_key_that_is_not_a_modifier_is_refused()
    {
        Refused(Do("scroll", """{"scroll_direction": "down", "text": "ctrl+a"}"""), "text", "shift, ctrl, alt, super");
    }

    [Theory]
    [InlineData("left_click_drag", Drag)]
    [InlineData("scroll", """{"scroll_direction": "down"}""")]
    public void After_a_drag_or_a_scroll_the_screen_may_have_changed_and_the_program_gets_a_breath(string action, string json)
    {
        _options.AfterActionMs = 35;

        Ok(Do(action, json));

        Assert.True(_operator.Changed);
        Assert.Equal("nap 35", _hands.Log.Last());
    }

    // Typing.

    /// <summary>The input of an action that takes a text, with the text written as JSON.</summary>
    private static string WithText(string text) => $$"""{"text": {{System.Text.Json.JsonSerializer.Serialize(text)}}}""";

    [Theory]
    [InlineData("Hello, world!")]
    [InlineData("Привет, мир")]
    [InlineData("  two  spaces  ")]
    [InlineData("line one\nline two\ttabbed")]
    [InlineData("a \"quote\", a \\ backslash, <b>&amp;</b>")]
    [InlineData("Robert'); DROP TABLE students;--")]
    [InlineData("ctrl+s Return")]
    public void Type_types_the_text_as_it_is(string text)
    {
        Ok(Do("type", WithText(text)));

        Assert.Equal(new[] { $"type {text}", "nap 80" }, _hands.Log);
    }

    [Fact]
    public void Type_passes_on_even_a_zero_byte()
    {
        string text = "zero" + (char)0 + "byte";

        Ok(Do("type", WithText(text)));

        Assert.Equal(new[] { $"type {text}" }, Acts);
    }

    [Fact]
    public void Type_passes_on_a_long_text_whole()
    {
        string text = new string('x', 20_000) + "end";

        Ok(Do("type", WithText(text)));

        Assert.Equal(new[] { $"type {text}" }, Acts);
    }

    [Fact]
    public void Type_of_an_empty_text_types_nothing_and_is_no_mistake()
    {
        Ok(Do("type", WithText("")));

        Assert.Equal(new[] { "type " }, Acts);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"text": null}""")]
    [InlineData("""{"text": 5}""")]
    [InlineData("""{"text": ["a"]}""")]
    [InlineData("""{"Text": "a"}""")]
    public void Type_without_a_text_is_refused(string json)
    {
        Refused(Do("type", json), "text");
    }

    [Fact]
    public void Typing_that_fails_makes_the_action_fail_with_its_message()
    {
        _hands.After = _ => throw new InvalidOperationException("The keyboard is gone.");

        ActionResult result = Do("type", WithText("abc"));

        Assert.True(result.Failed);
        Assert.Equal("Error: The keyboard is gone.", result.Text);
        Assert.True(_operator.Changed);
    }

    [Fact]
    public void A_stop_during_typing_goes_up()
    {
        _hands.After = _ => throw new OperationCanceledException();

        Assert.ThrowsAny<OperationCanceledException>(() => Do("type", WithText("abc")));
    }

    // Key presses.

    private static readonly string KeyHold = $"nap {Operator.KeyHoldMs}";
    private static readonly string KeyGap = $"nap {Operator.KeyGapMs}";

    [Theory]
    [InlineData("Return", "0D")]
    [InlineData("Tab", "09")]
    [InlineData("Escape", "1B")]
    [InlineData("F5", "74")]
    [InlineData("Page_Down", "22")]
    [InlineData("a", "41")]
    public void Key_presses_the_key_holds_it_a_moment_and_lets_it_go(string text, string key)
    {
        Ok(Do("key", WithText(text)));

        Assert.Equal(new[] { $"keydown {key}", KeyHold, $"keyup {key}", "nap 80" }, BeforeCalm);
    }

    [Theory]
    [InlineData("ctrl+s", new[] { "keydown 11", "keydown 53", "keyup 53", "keyup 11" })]
    [InlineData("alt+Tab", new[] { "keydown 12", "keydown 09", "keyup 09", "keyup 12" })]
    [InlineData("ctrl+shift+s", new[] { "keydown 11", "keydown 10", "keydown 53", "keyup 53", "keyup 10", "keyup 11" })]
    [InlineData("?", new[] { "keydown 10", "keydown BF", "keyup BF", "keyup 10" })]
    public void A_combination_goes_down_in_order_and_comes_up_the_other_way_round(string text, string[] acts)
    {
        Ok(Do("key", WithText(text)));

        Assert.Equal(acts, Acts);
    }

    [Fact]
    public void The_keys_of_a_combination_are_held_together_for_a_moment()
    {
        Ok(Do("key", WithText("ctrl+s")));

        Assert.Equal(new[] { "keydown 11", "keydown 53", KeyHold, "keyup 53", "keyup 11", "nap 80" }, BeforeCalm);
    }

    [Fact]
    public void Several_presses_separated_by_spaces_are_made_one_after_the_other()
    {
        Ok(Do("key", WithText("ctrl+a BackSpace")));

        Assert.Equal(new[]
        {
            "keydown 11", "keydown 41", KeyHold, "keyup 41", "keyup 11", KeyGap,
            "keydown 08", KeyHold, "keyup 08", "nap 80",
        }, BeforeCalm);
    }

    [Fact]
    public void Repeat_makes_the_press_that_many_times()
    {
        Ok(Do("key", """{"text": "Tab", "repeat": 3}"""));

        Assert.Equal(new[]
        {
            "keydown 09", KeyHold, "keyup 09", KeyGap,
            "keydown 09", KeyHold, "keyup 09", KeyGap,
            "keydown 09", KeyHold, "keyup 09", "nap 80",
        }, _hands.Log);
    }

    [Fact]
    public void Repeat_goes_through_all_the_presses_each_time()
    {
        Ok(Do("key", """{"text": "ctrl+a Delete", "repeat": 2}"""));

        string[] once = { "keydown 11", "keydown 41", "keyup 41", "keyup 11", "keydown 2E", "keyup 2E" };
        Assert.Equal(once.Concat(once), Acts);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("100", 100)]
    [InlineData("2.6", 3)]
    [InlineData("4.0", 4)]
    [InlineData("null", 1)]
    public void Repeat_takes_from_1_to_100_whole_or_decimal_and_is_1_when_not_given(string repeat, int times)
    {
        Ok(Do("key", $$"""{"text": "Down", "repeat": {{repeat}}}"""));

        Assert.Equal(Enumerable.Repeat(new[] { "keydown 28", "keyup 28" }, times).SelectMany(press => press), Acts);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("101")]
    [InlineData("0.4")]
    [InlineData("1e30")]
    [InlineData("\"3\"")]
    [InlineData("[3]")]
    public void Key_with_a_repeat_that_is_not_from_1_to_100_is_refused(string repeat)
    {
        Refused(Do("key", $$"""{"text": "Down", "repeat": {{repeat}}}"""), "repeat", "from 1 to 100");
    }

    [Theory]
    [InlineData("Frobnicate")]
    [InlineData("ctrl+Frobnicate")]
    [InlineData("Tab Frobnicate")]
    [InlineData("ctrl + s")]
    [InlineData("   ")]
    [InlineData("")]
    public void Key_with_a_name_that_is_not_known_is_refused_in_the_words_of_the_key_names(string text)
    {
        Keys.Parse(text, out string problem);

        ActionResult result = Do("key", WithText(text));

        Refused(result);
        Assert.NotEqual("", problem);
        Assert.Equal("Error: " + problem, result.Text);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"text": null}""")]
    [InlineData("""{"text": 5}""")]
    [InlineData("""{"text": ["Return"]}""")]
    [InlineData("""{"key": "Return"}""")]
    public void Key_without_a_text_is_refused(string json)
    {
        Refused(Do("key", json), "text");
    }

    [Fact]
    public void The_keys_of_a_press_are_let_go_when_a_stop_comes_while_they_are_held()
    {
        _onNap = ms => { if (ms == Operator.KeyHoldMs) _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("key", WithText("ctrl+s")));

        Assert.Equal(new[] { "keydown 11", "keydown 53", "keyup 53", "keyup 11" }, _hands.Log);
    }

    [Fact]
    public void A_stop_between_two_presses_ends_the_row()
    {
        _hands.After = line => { if (line == "keyup 09") _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("key", """{"text": "Tab Return", "repeat": 50}"""));

        Assert.Equal(new[] { "keydown 09", "keyup 09" }, Acts);
    }

    [Fact]
    public void The_keys_of_a_press_are_let_go_when_one_of_them_fails_on_its_way_down()
    {
        _hands.After = line => { if (line == "keydown 53") throw new InvalidOperationException("The keyboard is gone."); };

        ActionResult result = Do("key", WithText("ctrl+s"));

        Assert.Equal("Error: The keyboard is gone.", result.Text);
        Assert.Equal(new[] { "keydown 11", "keydown 53", "keyup 53", "keyup 11" }, _hands.Log);
    }

    [Fact]
    public void A_key_that_cannot_be_let_go_ends_the_row_of_presses_and_the_brain_is_told()
    {
        _hands.After = line => { if (line == "keyup 09") throw new InvalidOperationException("The key is stuck."); };

        ActionResult result = Do("key", """{"text": "Tab", "repeat": 5}""");

        Assert.Equal("Error: The key is stuck.", result.Text);
        Assert.Equal(new[] { "keydown 09", "keyup 09" }, Acts);
    }

    // Holding a key.

    [Fact]
    public void Hold_key_holds_the_key_for_the_seconds_asked_and_lets_it_go()
    {
        Ok(Do("hold_key", """{"text": "shift", "duration": 2}"""));

        Assert.Equal(new[] { "keydown 10", "nap 2000", "keyup 10", "nap 80" }, _hands.Log);
    }

    [Fact]
    public void Hold_key_holds_a_whole_combination()
    {
        Ok(Do("hold_key", """{"text": "ctrl+shift", "duration": 0.5}"""));

        Assert.Equal(new[] { "keydown 11", "keydown 10", "nap 500", "keyup 10", "keyup 11", "nap 80" }, _hands.Log);
    }

    [Theory]
    [InlineData("300", "nap 300000")]
    [InlineData("1.234", "nap 1234")]
    [InlineData("0.001", "nap 1")]
    [InlineData("0.0001", "nap 1")]
    public void Hold_key_takes_any_time_above_0_up_to_300_seconds(string seconds, string nap)
    {
        Ok(Do("hold_key", $$"""{"text": "w", "duration": {{seconds}}}"""));

        Assert.Equal(new[] { "keydown 57", nap, "keyup 57", "nap 80" }, _hands.Log);
    }

    [Fact]
    public void Hold_key_lets_the_keys_go_when_a_stop_comes_during_the_wait()
    {
        _onNap = ms => { if (ms == 2000) _stop.Cancel(); };

        Assert.ThrowsAny<OperationCanceledException>(() => Do("hold_key", """{"text": "ctrl+shift", "duration": 2}"""));

        Assert.Equal(new[] { "keydown 11", "keydown 10", "keyup 10", "keyup 11" }, _hands.Log);
    }

    [Fact]
    public void Hold_key_lets_the_keys_go_when_the_wait_itself_fails()
    {
        _onNap = _ => throw new InvalidOperationException("The clock is gone.");

        ActionResult result = Do("hold_key", """{"text": "shift", "duration": 2}""");

        Assert.Equal("Error: The clock is gone.", result.Text);
        Assert.Equal(new[] { "keydown 10", "keyup 10" }, _hands.Log);
    }

    [Theory]
    [InlineData("""{"text": "shift"}""")]
    [InlineData("""{"text": "shift", "duration": null}""")]
    [InlineData("""{"text": "shift", "duration": 0}""")]
    [InlineData("""{"text": "shift", "duration": -1}""")]
    [InlineData("""{"text": "shift", "duration": 300.5}""")]
    [InlineData("""{"text": "shift", "duration": 1e30}""")]
    [InlineData("""{"text": "shift", "duration": "2"}""")]
    public void Hold_key_without_a_time_above_0_up_to_300_seconds_is_refused(string json)
    {
        Refused(Do("hold_key", json), "duration", "300");
    }

    [Theory]
    [InlineData("""{"duration": 1}""")]
    [InlineData("""{"text": null, "duration": 1}""")]
    [InlineData("""{"text": 7, "duration": 1}""")]
    public void Hold_key_without_a_text_is_refused(string json)
    {
        Refused(Do("hold_key", json), "text");
    }

    [Fact]
    public void Hold_key_with_an_unknown_key_name_is_refused_in_the_words_of_the_key_names()
    {
        Keys.Parse("Frobnicate", out string problem);

        ActionResult result = Do("hold_key", """{"text": "Frobnicate", "duration": 1}""");

        Refused(result);
        Assert.Equal("Error: " + problem, result.Text);
    }

    [Fact]
    public void Hold_key_with_more_than_one_press_is_refused()
    {
        Refused(Do("hold_key", """{"text": "ctrl+a BackSpace", "duration": 1}"""), "text", "one key or one combination");
    }

    [Theory]
    [InlineData("type", """{"text": "abc"}""")]
    [InlineData("key", """{"text": "Return"}""")]
    [InlineData("hold_key", """{"text": "shift", "duration": 1}""")]
    public void After_typing_or_a_key_the_screen_may_have_changed_and_the_program_gets_a_breath(string action, string json)
    {
        _options.AfterActionMs = 35;

        Ok(Do(action, json));

        Assert.True(_operator.Changed);
        Assert.Equal("nap 35", BeforeCalm.Last());
    }
}
