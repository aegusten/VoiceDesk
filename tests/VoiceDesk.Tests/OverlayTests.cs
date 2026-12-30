using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoiceDesk.App;

namespace VoiceDesk.Tests;

/// <summary>The rules of the drawing layer that need no window at all.</summary>
[Collection(Sta.OneAtATime)]
public class OverlayRulesTests
{
    // The picture is the screen, pixel for pixel.
    private static readonly View Same = new(new ScreenBox(0, 0, 1920, 1080), 1920);

    // The picture is three quarters of the screen: 1920 x 1080 of 2560 x 1440.
    private static readonly View Smaller = new(new ScreenBox(0, 0, 2560, 1440), 1920);

    // A second screen, left of the first and a little lower.
    private static readonly View Aside = new(new ScreenBox(-1920, 200, 1920, 1080), 1920);

    private static readonly Rect WholeWindow = new(0, 0, 1920, 1080);

    private static (Point Root, Point A, Point B) HeadOf(Point from, Point tip) =>
        OverlayRules.HeadOf(from, tip) ?? throw new InvalidOperationException("The arrow got no head.");

    private static IReadOnlyList<Mark> Plan(params Shape[] shapes) => OverlayRules.Plan(shapes, Same, 1);

    private static void Near(Rect expected, Rect actual)
    {
        Assert.Equal(expected.X, actual.X, 9);
        Assert.Equal(expected.Y, actual.Y, 9);
        Assert.Equal(expected.Width, actual.Width, 9);
        Assert.Equal(expected.Height, actual.Height, 9);
    }

    // ---- colors

    [Fact]
    public void Every_color_the_brain_may_name_has_an_ink_of_its_own()
    {
        var inks = Shapes.Colors.Select(name => OverlayRules.Ink(name)).ToList();

        Assert.Equal(5, inks.Count);
        Assert.Equal(inks.Count, inks.Distinct().Count());
        Assert.All(inks, ink => Assert.Equal(255, ink.A));
    }

    [Theory]
    [InlineData("RED", "red")]
    [InlineData("Yellow", "yellow")]
    [InlineData(" blue ", "blue")]
    public void A_color_is_known_in_any_letter_case(string given, string known)
    {
        Assert.Equal(OverlayRules.Ink(known), OverlayRules.Ink(given));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("purple")]
    [InlineData("#00FF00")]
    [InlineData("green; drop table")]
    public void An_unknown_color_is_painted_in_the_first_one(string? name)
    {
        Assert.Equal(OverlayRules.Ink(Shapes.Colors[0]), OverlayRules.Ink(name));
    }

    // ---- from the picture to the window

    [Fact]
    public void A_point_lands_on_the_middle_of_its_screen_pixel()
    {
        Assert.Equal(new Point(100.5, 50.5), OverlayRules.Spot(Same, 100, 50, 1));
        Assert.Equal(new Point(0.5, 0.5), OverlayRules.Spot(Same, 0, 0, 1));
        Assert.Equal(new Point(1919.5, 1079.5), OverlayRules.Spot(Same, 1919, 1079, 1));
    }

    [Fact]
    public void A_point_of_a_smaller_picture_is_scaled_up_to_the_screen()
    {
        // 960.5 of 1920 across a screen of 2560 is 1280.67, so it is screen pixel 1280.
        Assert.Equal(new Point(1280.5, 720.5), OverlayRules.Spot(Smaller, 960, 540, 1));
        Assert.Equal(new Point(2559.5, 1439.5), OverlayRules.Spot(Smaller, 1919, 1079, 1));
    }

    [Fact]
    public void A_box_covers_the_screen_pixels_of_its_picture_pixels()
    {
        Assert.Equal(new Rect(100, 50, 200, 100), OverlayRules.Area(Same, 100, 50, 300, 150, 1));

        // 300 of 1920 across 2560 is 400 and 600 is 800: everything grows by a third.
        Assert.Equal(new Rect(400, 200, 400, 200), OverlayRules.Area(Smaller, 300, 150, 600, 300, 1));
    }

    [Fact]
    public void The_window_lies_on_its_screen_so_a_screen_that_starts_elsewhere_changes_nothing()
    {
        Assert.Equal(OverlayRules.Spot(Same, 100, 50, 1), OverlayRules.Spot(Aside, 100, 50, 1));
        Assert.Equal(OverlayRules.Area(Same, 100, 50, 300, 150, 1), OverlayRules.Area(Aside, 100, 50, 300, 150, 1));
        Assert.Equal(OverlayRules.Room(Same, 1), OverlayRules.Room(Aside, 1));
    }

    [Fact]
    public void The_window_is_as_large_as_its_screen()
    {
        Assert.Equal(new Size(1920, 1080), OverlayRules.Room(Same, 1));
        Assert.Equal(new Size(2560, 1440), OverlayRules.Room(Smaller, 1));
    }

    [Fact]
    public void On_a_screen_at_150_percent_the_units_of_the_window_are_larger_than_pixels()
    {
        Point spot = OverlayRules.Spot(Same, 100, 50, 1.5);
        Assert.Equal(100.5 / 1.5, spot.X, 9);
        Assert.Equal(50.5 / 1.5, spot.Y, 9);

        Near(new Rect(100 / 1.5, 50 / 1.5, 200 / 1.5, 100 / 1.5), OverlayRules.Area(Same, 100, 50, 300, 150, 1.5));
        Assert.Equal(new Size(1280, 720), OverlayRules.Room(Same, 1.5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_scale_that_makes_no_sense_counts_as_one(double scale)
    {
        Assert.Equal(new Point(100.5, 50.5), OverlayRules.Spot(Same, 100, 50, scale));
        Assert.Equal(new Rect(100, 50, 200, 100), OverlayRules.Area(Same, 100, 50, 300, 150, scale));
        Assert.Equal(new Size(1920, 1080), OverlayRules.Room(Same, scale));
    }

    // ---- the head of an arrow

    [Fact]
    public void The_head_of_a_long_arrow_sits_at_its_end_and_is_as_wide_on_both_sides()
    {
        var (root, a, b) = HeadOf(new Point(100, 100), new Point(300, 100));

        Assert.Equal(new Point(300 - OverlayRules.HeadLength, 100), root);
        Assert.Equal(root.X, a.X, 9);
        Assert.Equal(root.X, b.X, 9);
        Assert.Equal(OverlayRules.HeadWidth / 2, Math.Abs(a.Y - 100), 9);
        Assert.Equal(OverlayRules.HeadWidth / 2, Math.Abs(b.Y - 100), 9);
        Assert.Equal(200, a.Y + b.Y, 9);
        Assert.NotEqual(a, b);
    }

    [Theory]
    [InlineData(100, 100, 300, 100)]   // to the right
    [InlineData(300, 100, 100, 100)]   // to the left
    [InlineData(100, 300, 100, 100)]   // up
    [InlineData(100, 100, 100, 300)]   // down
    [InlineData(100, 100, 260, 220)]   // down and to the right
    [InlineData(500, 400, 120, 80)]    // up and to the left
    public void A_head_points_the_way_the_arrow_goes(double x0, double y0, double x1, double y1)
    {
        Point from = new(x0, y0), tip = new(x1, y1);
        var (root, a, b) = HeadOf(from, tip);
        Vector along = tip - from;
        along.Normalize();

        // The root lies on the line, one head length before the tip.
        Assert.Equal(OverlayRules.HeadLength, (tip - root).Length, 9);
        Assert.Equal(0, Vector.CrossProduct(along, tip - root), 9);
        Assert.True(along * (tip - root) > 0, "The head points backwards.");

        // The sides stand at right angles to the line, one on each side and equally far.
        Assert.Equal(0, along * (a - root), 9);
        Assert.Equal(0, along * (b - root), 9);
        Assert.Equal(OverlayRules.HeadWidth / 2, (a - root).Length, 9);
        Assert.Equal(OverlayRules.HeadWidth / 2, (b - root).Length, 9);
        Assert.True(Vector.CrossProduct(along, a - root) * Vector.CrossProduct(along, b - root) < 0, "Both sides are on one side.");
    }

    [Fact]
    public void The_head_of_a_short_arrow_takes_half_of_it_so_a_line_is_left()
    {
        var (root, a, b) = HeadOf(new Point(100, 100), new Point(110, 100));

        Assert.Equal(new Point(105, 100), root);
        double half = 5 * OverlayRules.HeadWidth / OverlayRules.HeadLength / 2;
        Assert.Equal(half, (a - root).Length, 9);
        Assert.Equal(half, (b - root).Length, 9);
    }

    [Fact]
    public void An_arrow_exactly_two_heads_long_gets_the_whole_head()
    {
        var (root, _, _) = HeadOf(new Point(100, 100), new Point(100 + 2 * OverlayRules.HeadLength, 100));
        Assert.Equal(new Point(100 + OverlayRules.HeadLength, 100), root);
    }

    [Fact]
    public void An_arrow_without_length_has_no_head()
    {
        Assert.Null(OverlayRules.HeadOf(new Point(7, 7), new Point(7, 7)));
        Assert.Null(OverlayRules.HeadOf(new Point(double.NaN, 7), new Point(7, 7)));
    }

    // ---- keeping a note on the screen

    [Theory]
    [InlineData(100, 50, 100, 50)]          // fits
    [InlineData(0, 0, 0, 0)]
    [InlineData(1720, 1040, 1720, 1040)]    // touches the right and the bottom edge: 1720 + 200 = 1920, 1040 + 40 = 1080
    [InlineData(1721, 50, 1720, 50)]        // one over the right edge
    [InlineData(100, 1041, 100, 1040)]      // one over the bottom edge
    [InlineData(1919, 1079, 1720, 1040)]    // at the last pixel of the screen
    [InlineData(-5, -9, 0, 0)]
    public void A_note_is_moved_until_all_of_it_is_on_the_screen(double x, double y, double fitX, double fitY)
    {
        Assert.Equal(new Point(fitX, fitY), OverlayRules.Fit(new Point(x, y), new Size(200, 40), new Size(1920, 1080)));
    }

    [Fact]
    public void A_note_larger_than_the_screen_starts_at_its_top_left_corner()
    {
        Assert.Equal(new Point(0, 0), OverlayRules.Fit(new Point(300, 300), new Size(5000, 3000), new Size(1920, 1080)));
    }

    // ---- from shapes to marks

    [Fact]
    public void An_arrow_becomes_a_line_and_a_head_in_its_color()
    {
        Color green = OverlayRules.Ink("green");
        Point from = new(100.5, 100.5), tip = new(300.5, 100.5);
        var (root, a, b) = HeadOf(from, tip);

        Assert.Equal(new Mark[] { new Shaft(from, root, green), new Head(tip, a, b, green) }, Plan(new Arrow(100, 100, 300, 100, "green")));
    }

    [Fact]
    public void A_box_becomes_an_outline_that_runs_around_it_not_over_it()
    {
        var line = new Rect(100, 50, 200, 100);
        line.Inflate(OverlayRules.Thick / 2, OverlayRules.Thick / 2);

        Assert.Equal(new Mark[] { new Outline(line, OverlayRules.Ink("blue")) }, Plan(new Box(100, 50, 300, 150, "blue")));
    }

    [Fact]
    public void The_outline_of_a_box_at_the_edge_stays_on_the_screen()
    {
        Rect line = Assert.IsType<Outline>(Assert.Single(Plan(new Box(0, 0, 1919, 1079, "red")))).Line;

        double half = OverlayRules.Thick / 2;
        Assert.Equal(new Rect(half, half, 1920 - OverlayRules.Thick, 1080 - OverlayRules.Thick), line);
    }

    [Fact]
    public void A_note_becomes_a_plate_that_starts_at_its_point_and_holds_its_text()
    {
        var plate = Assert.IsType<Plate>(Assert.Single(Plan(new Label(100, 50, "Click here", "yellow"))));

        Assert.Equal(new Point(100, 50), plate.Area.TopLeft);
        Assert.Equal("Click here", plate.Text);
        Assert.Equal(OverlayRules.Ink("yellow"), plate.Color);

        FormattedText words = OverlayRules.Words("Click here", plate.Color, 1);
        Assert.Equal(Math.Ceiling(words.Width) + 2 * OverlayRules.Pad, plate.Area.Width);
        Assert.Equal(Math.Ceiling(words.Height) + 2 * OverlayRules.Pad, plate.Area.Height);
        Assert.True(words.Height < 2 * OverlayRules.TextSize, "A few words take one line.");
    }

    [Fact]
    public void A_long_note_is_wrapped_and_kept_on_the_screen()
    {
        string text = string.Join(" ", Enumerable.Repeat("word", 40));
        Assert.Equal(199, text.Length);

        // Its point is the last corner of the screen, the worst place for a note.
        var plate = Assert.IsType<Plate>(Assert.Single(Plan(new Label(1919, 1079, text, "white"))));

        Assert.Equal(text, plate.Text);
        Assert.True(plate.Area.Width <= OverlayRules.MostTextWidth + 2 * OverlayRules.Pad, $"{plate.Area.Width} wide");
        Assert.True(plate.Area.Height > 3 * OverlayRules.TextSize, $"{plate.Area.Height} high is not several lines");
        Assert.True(WholeWindow.Contains(plate.Area), $"The plate at {plate.Area} leaves the screen.");
    }

    [Fact]
    public void A_note_of_one_endless_word_is_broken_to_the_same_width()
    {
        var plate = Assert.IsType<Plate>(Assert.Single(Plan(new Label(1000, 500, new string('W', Shapes.LongestText), "white"))));

        Assert.True(plate.Area.Width <= OverlayRules.MostTextWidth + 2 * OverlayRules.Pad, $"{plate.Area.Width} wide");
        Assert.True(WholeWindow.Contains(plate.Area), $"The plate at {plate.Area} leaves the screen.");
    }

    [Theory]
    [InlineData("Нажмите сюда")]
    [InlineData("<b>bold</b> & \"quotes\" {0} %s")]
    [InlineData("a\U0001F600b")]
    [InlineData("two\nlines")]
    public void The_text_of_a_note_is_kept_as_it_is(string text)
    {
        var plate = Assert.IsType<Plate>(Assert.Single(Plan(new Label(100, 50, text, "red"))));

        Assert.Equal(text, plate.Text);
        Assert.True(WholeWindow.Contains(plate.Area), $"The plate at {plate.Area} leaves the screen.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public void A_note_without_text_is_left_out(string? text)
    {
        // The reader of the draw call refuses these, but a shape can also be made by hand.
        Assert.Empty(Plan(new Label(100, 50, text!, "red")));
    }

    [Fact]
    public void Shapes_are_painted_in_the_order_they_were_given()
    {
        var marks = Plan(
            new Box(100, 50, 300, 150, "red"),
            new Arrow(400, 400, 320, 160, "yellow"),
            new Label(410, 410, "Click here", "green"),
            new Box(500, 500, 600, 600, "blue"));

        Assert.Equal(
            new[] { typeof(Outline), typeof(Shaft), typeof(Head), typeof(Plate), typeof(Outline) },
            marks.Select(mark => mark.GetType()));
        Assert.Equal(
            new[] { "red", "yellow", "yellow", "green", "blue" }.Select(name => OverlayRules.Ink(name)),
            marks.Select(mark => mark.Color));
    }

    [Fact]
    public void The_most_shapes_of_one_call_all_get_their_marks()
    {
        Shape[] boxes = Enumerable.Range(0, Shapes.Most).Select(i => (Shape)new Box(i * 50, 100, i * 50 + 40, 140, "red")).ToArray();

        var marks = Plan(boxes);

        Assert.Equal(Shapes.Most, marks.Count);
        Assert.Equal(Shapes.Most, marks.Distinct().Count());
    }

    [Fact]
    public void Nothing_to_draw_gives_no_marks()
    {
        Assert.Empty(OverlayRules.Plan(null, Same, 1));
        Assert.Empty(OverlayRules.Plan(Array.Empty<Shape>(), Same, 1));
    }

    private sealed record Circle(int X, int Y, string Color) : Shape(Color);

    [Fact]
    public void A_shape_the_layer_does_not_know_is_left_out_without_harm()
    {
        var marks = Plan(new Circle(5, 5, "red"), null!, new Box(100, 50, 300, 150, "red"));

        Assert.IsType<Outline>(Assert.Single(marks));
    }

    [Fact]
    public void An_arrow_that_ends_where_it_starts_is_left_out()
    {
        // The reader of the draw call refuses it, but a shape can also be made by hand.
        Assert.Empty(Plan(new Arrow(50, 50, 50, 50, "red")));
    }

    [Fact]
    public void Points_outside_the_picture_are_pulled_to_the_edge_of_the_screen()
    {
        var marks = Plan(new Arrow(-500, -500, 99999, 99999, "red"));

        Assert.Equal(new Point(0.5, 0.5), Assert.IsType<Shaft>(marks[0]).From);
        Assert.Equal(new Point(1919.5, 1079.5), Assert.IsType<Head>(marks[1]).Tip);
    }

    [Fact]
    public void The_largest_numbers_there_are_do_not_break_the_plan()
    {
        var marks = Plan(
            new Arrow(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue, "red"),
            new Box(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue, "red"),
            new Label(int.MaxValue, int.MaxValue, "far away", "red"));

        foreach (Mark mark in marks)
        {
            Rect room = mark switch
            {
                Shaft shaft => new Rect(shaft.From, shaft.To),
                Head head => new Rect(head.Tip, head.Tip),
                Outline outline => outline.Line,
                Plate plate => plate.Area,
                _ => Rect.Empty,
            };
            Assert.True(WholeWindow.Contains(room), $"{mark} leaves the screen.");
        }
        Assert.Contains(marks, mark => mark is Outline);
        Assert.Contains(marks, mark => mark is Plate);
    }

    [Fact]
    public void A_drawing_for_a_smaller_picture_on_a_screen_at_150_percent_lands_on_the_right_spot()
    {
        // Picture point 960, 540 is screen pixel 1280, 720, and its middle is 853.67, 480.33 in the units of the window.
        var marks = OverlayRules.Plan(new Shape[] { new Arrow(0, 540, 960, 540, "red"), new Box(300, 150, 600, 300, "red") }, Smaller, 1.5);

        Point tip = Assert.IsType<Head>(marks[1]).Tip;
        Assert.Equal(1280.5 / 1.5, tip.X, 9);
        Assert.Equal(720.5 / 1.5, tip.Y, 9);

        var line = new Rect(400 / 1.5, 200 / 1.5, 400 / 1.5, 200 / 1.5);
        line.Inflate(OverlayRules.Thick / 2, OverlayRules.Thick / 2);
        Near(line, Assert.IsType<Outline>(marks[2]).Line);
    }
}

/// <summary>What the drawing layer paints, read from the painter itself. No window and no screen is used.</summary>
[Collection(Sta.OneAtATime)]
public class OverlayCanvasTests
{
    private const int Wide = 400, High = 300;

    private static readonly Color Red = OverlayRules.Ink("red");
    private static readonly Color Green = OverlayRules.Ink("green");

    /// <summary>The pixels the canvas paints, 4 bytes each: blue, green, red and how solid it is.</summary>
    private sealed class Painting
    {
        private readonly byte[] _pixels;

        public Painting(OverlayCanvas canvas)
        {
            var size = new Size(Wide, High);
            canvas.Measure(size);
            canvas.Arrange(new Rect(size));
            canvas.UpdateLayout();
            var bitmap = new RenderTargetBitmap(Wide, High, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            _pixels = new byte[Wide * High * 4];
            bitmap.CopyPixels(_pixels, Wide * 4, 0);
        }

        public Color At(int x, int y)
        {
            int i = (y * Wide + x) * 4;
            return Color.FromArgb(_pixels[i + 3], _pixels[i + 2], _pixels[i + 1], _pixels[i]);
        }

        public bool IsEmpty => _pixels.All(part => part == 0);

        public bool Any(Rect area, Func<Color, bool> wanted)
        {
            for (int y = (int)area.Top; y < (int)area.Bottom; y++)
                for (int x = (int)area.Left; x < (int)area.Right; x++)
                    if (wanted(At(x, y))) return true;
            return false;
        }
    }

    [Fact]
    public void A_new_canvas_paints_nothing_and_never_takes_the_mouse()
    {
        Sta.Run(() =>
        {
            var canvas = new OverlayCanvas();

            Assert.Empty(canvas.Marks);
            Assert.True(new Painting(canvas).IsEmpty);
            Assert.False(canvas.IsHitTestVisible);
            Assert.False(canvas.Focusable);
        });
    }

    [Fact]
    public void An_outline_is_painted_on_its_line_and_leaves_the_inside_free()
    {
        Sta.Run(() =>
        {
            var canvas = new OverlayCanvas();
            canvas.Draw(new Mark[] { new Outline(new Rect(100, 80, 200, 120), Red) });
            var painting = new Painting(canvas);

            // The line is 4 thick, so around row 80 it fills the rows 78 to 81.
            Assert.Equal(Red, painting.At(200, 79));
            Assert.Equal(Red, painting.At(200, 80));
            Assert.Equal(Red, painting.At(200, 199));
            Assert.Equal(Red, painting.At(200, 200));
            Assert.Equal(Red, painting.At(99, 140));
            Assert.Equal(Red, painting.At(100, 140));
            Assert.Equal(Red, painting.At(299, 140));
            Assert.Equal(Red, painting.At(300, 140));

            Assert.Equal(0, painting.At(200, 140).A);
            Assert.Equal(0, painting.At(110, 90).A);
            Assert.Equal(0, painting.At(20, 20).A);
            Assert.Equal(0, painting.At(380, 280).A);
        });
    }

    [Fact]
    public void An_arrow_is_painted_as_a_line_with_a_filled_head()
    {
        Sta.Run(() =>
        {
            var canvas = new OverlayCanvas();
            canvas.Draw(new Mark[]
            {
                new Shaft(new Point(50, 150), new Point(300, 150), Green),
                new Head(new Point(330, 150), new Point(300, 141), new Point(300, 159), Green),
            });
            var painting = new Painting(canvas);

            Assert.Equal(Green, painting.At(150, 149));
            Assert.Equal(Green, painting.At(150, 150));
            Assert.Equal(Green, painting.At(310, 150));
            Assert.Equal(Green, painting.At(305, 145));

            Assert.Equal(0, painting.At(150, 120).A);
            Assert.Equal(0, painting.At(360, 150).A);
            // Above the slope of the head, well clear of its edge.
            Assert.Equal(0, painting.At(322, 135).A);
        });
    }

    [Fact]
    public void A_note_is_painted_as_bright_text_on_a_dark_plate()
    {
        Sta.Run(() =>
        {
            var view = new View(new ScreenBox(0, 0, Wide, High), 1920);
            var plate = Assert.IsType<Plate>(Assert.Single(OverlayRules.Plan(new Shape[] { new Label(40, 40, "Click here", "yellow") }, view, 1)));
            var canvas = new OverlayCanvas();
            canvas.Draw(new Mark[] { plate });
            var painting = new Painting(canvas);

            // The left margin of the plate, half way down: no letter reaches here.
            Color margin = painting.At((int)plate.Area.Left + 3, (int)(plate.Area.Top + plate.Area.Height / 2));
            Assert.True(margin.A >= 200, $"The plate is too thin to read on: {margin}");
            Assert.True(margin.R < 80 && margin.G < 80 && margin.B < 80, $"The plate is not dark: {margin}");

            // The stroke of a letter is thinner than two pixels, so its yellow is mixed with a little of the plate.
            Assert.True(painting.Any(plate.Area, color => color.R > 160 && color.G > 130 && color.B < 110), "No yellow letter on the plate.");
            Assert.Equal(0, painting.At((int)plate.Area.Right + 20, (int)plate.Area.Bottom + 20).A);
        });
    }

    [Fact]
    public void A_note_stays_readable_when_a_line_drawn_after_it_crosses_it()
    {
        Sta.Run(() =>
        {
            var plate = new Plate(new Rect(100, 100, 200, 40), "Click here", Red);
            // The line runs down through the left margin of the plate, from above it to below it.
            var shaft = new Shaft(new Point(104, 60), new Point(104, 180), Green);
            var canvas = new OverlayCanvas();
            canvas.Draw(new Mark[] { plate, shaft });
            var painting = new Painting(canvas);

            Assert.Equal(Green, painting.At(104, 70));
            Assert.Equal(Green, painting.At(104, 170));
            Color onPlate = painting.At(104, 120);
            Assert.True(onPlate.R < 80 && onPlate.G < 80 && onPlate.B < 80, $"The line cuts through the note: {onPlate}");
        });
    }

    [Fact]
    public void A_new_drawing_takes_the_place_of_the_old_one()
    {
        Sta.Run(() =>
        {
            var canvas = new OverlayCanvas();
            canvas.Draw(new Mark[] { new Outline(new Rect(100, 80, 200, 120), Red) });
            Assert.Equal(Red, new Painting(canvas).At(200, 80));

            var shaft = new Shaft(new Point(50, 250), new Point(300, 250), Green);
            canvas.Draw(new Mark[] { shaft });
            var painting = new Painting(canvas);

            Assert.Equal(new Mark[] { shaft }, canvas.Marks);
            Assert.Equal(0, painting.At(200, 80).A);
            Assert.Equal(Green, painting.At(150, 250));
        });
    }

    [Fact]
    public void Drawing_nothing_wipes_the_canvas()
    {
        Sta.Run(() =>
        {
            var canvas = new OverlayCanvas();
            var outline = new Outline(new Rect(100, 80, 200, 120), Red);

            canvas.Draw(new Mark[] { outline });
            canvas.Draw(Array.Empty<Mark>());
            Assert.Empty(canvas.Marks);
            Assert.True(new Painting(canvas).IsEmpty);

            canvas.Draw(new Mark[] { outline });
            canvas.Draw(null);
            Assert.Empty(canvas.Marks);
            Assert.True(new Painting(canvas).IsEmpty);
        });
    }

    [Fact]
    public void The_canvas_keeps_its_own_list_of_marks()
    {
        Sta.Run(() =>
        {
            var canvas = new OverlayCanvas();
            var marks = new List<Mark> { new Outline(new Rect(100, 80, 200, 120), Red) };
            canvas.Draw(marks);

            // The caller empties its list. What is on the screen must not change behind the back of the canvas.
            marks.Clear();

            Assert.Single(canvas.Marks);
        });
    }
}

/// <summary>The drawing layer itself, built on a thread of its own and never given a window.</summary>
[Collection(Sta.OneAtATime)]
public class OverlayTests
{
    private static readonly View Whole = new(new ScreenBox(0, 0, 2560, 1440), 1920);

    private static readonly Shape[] Drawing =
    {
        new Box(100, 50, 300, 150, "red"),
        new Arrow(400, 400, 320, 160, "red"),
        new Label(410, 410, "Click here", "yellow"),
    };

    private static readonly Shape[] OneBox = { new Box(500, 500, 600, 600, "blue") };

    private static IReadOnlyList<Mark> Planned(OverlayWindow overlay, Shape[] shapes) =>
        OverlayRules.Plan(shapes, Whole, VisualTreeHelper.GetDpi(overlay).DpiScaleX);

    [Fact]
    public void A_new_layer_is_see_through_on_top_and_out_of_the_way()
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();

            Assert.True(overlay.AllowsTransparency);
            Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(overlay.Background).Color);
            Assert.Equal(WindowStyle.None, overlay.WindowStyle);
            Assert.Equal(ResizeMode.NoResize, overlay.ResizeMode);
            Assert.Equal(WindowStartupLocation.Manual, overlay.WindowStartupLocation);
            Assert.True(overlay.Topmost);
            Assert.False(overlay.ShowInTaskbar);
            Assert.False(overlay.ShowActivated);
            Assert.False(overlay.Focusable);
            Assert.False(overlay.IsHitTestVisible);

            Assert.False(overlay.IsVisible);
            Assert.False(overlay.LeftOutOfScreenPictures);
            Assert.Empty(overlay.Marks);
        });
    }

    [Fact]
    public void A_drawing_is_kept_but_a_layer_that_was_not_started_does_not_appear()
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();

            overlay.Show(Drawing, Whole);

            Assert.Equal(4, overlay.Marks.Count);
            Assert.Equal(Planned(overlay, Drawing), overlay.Marks);
            Assert.False(overlay.IsVisible);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(overlay).Handle);
        });
    }

    [Fact]
    public void The_layer_paints_through_a_canvas_that_fills_it()
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();
            var canvas = Assert.IsType<OverlayCanvas>(overlay.Content);

            overlay.Show(Drawing, Whole);

            Assert.Equal(overlay.Marks, canvas.Marks);
            Assert.Equal(HorizontalAlignment.Stretch, canvas.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Stretch, canvas.VerticalAlignment);
        });
    }

    [Fact]
    public void A_new_drawing_takes_the_place_of_the_old_one()
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();

            overlay.Show(Drawing, Whole);
            overlay.Show(OneBox, Whole);

            Assert.Equal(Planned(overlay, OneBox), overlay.Marks);
            Assert.IsType<Outline>(Assert.Single(overlay.Marks));
        });
    }

    [Fact]
    public void Clear_wipes_the_drawing()
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();
            overlay.Show(Drawing, Whole);

            overlay.Clear();

            Assert.Empty(overlay.Marks);
            Assert.False(overlay.IsVisible);
        });
    }

    [Fact]
    public void Clear_on_a_new_layer_does_nothing()
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();

            overlay.Clear();
            overlay.Clear();

            Assert.Empty(overlay.Marks);
            Assert.False(overlay.IsVisible);
        });
    }

    [Fact]
    public void A_drawing_of_nothing_wipes_like_clear()
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();

            overlay.Show(Drawing, Whole);
            overlay.Show(Array.Empty<Shape>(), Whole);
            Assert.Empty(overlay.Marks);

            overlay.Show(Drawing, Whole);
            overlay.Show(null!, Whole);
            Assert.Empty(overlay.Marks);

            // Without a view nobody knows where the points are.
            overlay.Show(Drawing, Whole);
            overlay.Show(Drawing, null!);
            Assert.Empty(overlay.Marks);
        });
    }

    [Fact]
    public void Calls_from_another_thread_reach_the_layer_in_their_order()
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();

            // Touching a window from the wrong thread throws, so this also proves the hand-over.
            Task.Run(() =>
            {
                overlay.Show(Drawing, Whole);
                overlay.Clear();
                overlay.Show(OneBox, Whole);
            }).Wait();
            Assert.Empty(overlay.Marks);

            Sta.Pump();
            Assert.Equal(Planned(overlay, OneBox), overlay.Marks);

            Task.Run(() =>
            {
                overlay.Show(Drawing, Whole);
                overlay.Clear();
            }).Wait();
            Sta.Pump();
            Assert.Empty(overlay.Marks);
        });
    }

    [Fact]
    public void A_closed_layer_takes_calls_without_harm_and_draws_nothing()
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();
            overlay.Show(Drawing, Whole);

            overlay.Close();
            overlay.Show(OneBox, Whole);
            overlay.Start();
            overlay.Clear();

            Assert.Empty(overlay.Marks);
            Assert.False(overlay.IsVisible);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(overlay).Handle);
        });
    }
}

/// <summary>Needs the drawing layer really on the screen. Left out of the plain run.</summary>
[Collection("Desktop")]
[Trait("Category", "Desktop")]
public class OverlayDesktopTests
{
    // A corner of the screen, so the test covers little of what the person is doing.
    private static readonly View Corner = new(new ScreenBox(40, 40, 400, 300), 1920);

    private static readonly View OtherCorner = new(new ScreenBox(120, 90, 480, 320), 1920);

    private static readonly Shape[] Drawing =
    {
        new Box(100, 50, 300, 150, "red"),
        new Arrow(350, 250, 310, 160, "red"),
        new Label(20, 200, "Click here", "yellow"),
    };

    /// <summary>Starts a layer, runs the check and closes the layer whatever the check did.</summary>
    private static void Started(Action<OverlayWindow, IntPtr> check)
    {
        Sta.Run(() =>
        {
            var overlay = new OverlayWindow();
            overlay.Start();
            try
            {
                check(overlay, new WindowInteropHelper(overlay).Handle);
            }
            finally
            {
                overlay.Close();
            }
        });
    }

    private static ScreenBox Where(IntPtr handle) =>
        WindowNative.Place(handle) ?? throw new InvalidOperationException("Windows does not know the layer.");

    /// <summary>Keeps the thread of the layer at work until the check holds, for the given time at most.</summary>
    private static void Wait(Func<bool> done, int mostMs)
    {
        DateTime giveUp = DateTime.UtcNow.AddMilliseconds(mostMs);
        while (!done() && DateTime.UtcNow < giveUp)
        {
            Sta.Pump();
            Thread.Sleep(20);
        }
    }

    [Fact]
    public void A_started_layer_has_a_window_that_is_not_on_the_screen_yet()
    {
        Started((overlay, handle) =>
        {
            Assert.NotEqual(IntPtr.Zero, handle);
            Assert.False(overlay.IsVisible);
            Assert.Empty(overlay.Marks);
        });
    }

    [Fact]
    public void A_drawing_makes_the_layer_appear_exactly_over_the_screen_of_its_view()
    {
        Started((overlay, handle) =>
        {
            overlay.Show(Drawing, Corner);
            Sta.Pump();

            Assert.True(overlay.IsVisible);
            Assert.Equal(Corner.Screen, Where(handle));
            Assert.Equal(4, overlay.Marks.Count);
        });
    }

    [Fact]
    public void The_shown_layer_never_takes_the_keyboard()
    {
        Started((overlay, handle) =>
        {
            overlay.Show(Drawing, Corner);
            Sta.Pump();

            Assert.False(overlay.IsActive);
            Assert.NotEqual(handle, WindowNative.GetForegroundWindow());

            int wanted = WindowNative.NoActivate | WindowNative.ToolWindow | WindowNative.OnTop;
            Assert.Equal(wanted, WindowNative.Styles(handle) & wanted);
        });
    }

    [Fact]
    public void A_click_on_a_painted_line_goes_to_the_window_below()
    {
        Started((overlay, handle) =>
        {
            overlay.Show(Drawing, Corner);
            Sta.Pump();

            int wanted = WindowNative.Transparent | WindowNative.Layered;
            Assert.Equal(wanted, WindowNative.Styles(handle) & wanted);

            // Time for the drawing to reach the screen. An empty pixel lets a click through whatever the window is told.
            Wait(() => false, 300);

            // The middle of the top line of the box: a pixel the layer has painted solid.
            double scale = VisualTreeHelper.GetDpi(overlay).DpiScaleX;
            Rect line = overlay.Marks.OfType<Outline>().First().Line;
            int x = Corner.Screen.X + (int)((line.Left + line.Width / 2) * scale);
            int y = Corner.Screen.Y + (int)(line.Top * scale);
            Assert.NotEqual(handle, WindowNative.At(x, y));
        });
    }

    [Fact]
    public void The_shown_layer_is_left_out_of_screen_pictures()
    {
        Started((overlay, handle) =>
        {
            overlay.Show(Drawing, Corner);
            Sta.Pump();

            Assert.True(overlay.LeftOutOfScreenPictures);
            Assert.True(WindowNative.IsLeftOutOfScreenPictures(handle));
        });
    }

    [Fact]
    public void Clear_takes_the_layer_off_the_screen_and_a_new_drawing_brings_it_back()
    {
        Started((overlay, handle) =>
        {
            overlay.Show(Drawing, Corner);
            Sta.Pump();
            Assert.True(overlay.IsVisible);

            overlay.Clear();
            Sta.Pump();
            Assert.Empty(overlay.Marks);

            // The empty window stays a moment longer, so the picture Windows keeps of it is the empty one.
            Wait(() => !overlay.IsVisible, 5000);
            Assert.False(overlay.IsVisible);

            overlay.Show(Drawing, Corner);
            Sta.Pump();
            Assert.True(overlay.IsVisible);
            Assert.False(overlay.IsActive);
            Assert.NotEqual(handle, WindowNative.GetForegroundWindow());
            Assert.True(WindowNative.IsLeftOutOfScreenPictures(handle));
        });
    }

    [Fact]
    public void A_drawing_for_another_screen_area_moves_the_layer_there()
    {
        Started((overlay, handle) =>
        {
            overlay.Show(Drawing, Corner);
            Sta.Pump();

            overlay.Show(Drawing, OtherCorner);
            Sta.Pump();

            Assert.Equal(OtherCorner.Screen, Where(handle));
        });
    }

    [Fact]
    public void A_drawing_from_another_thread_appears_without_taking_the_keyboard()
    {
        Started((overlay, handle) =>
        {
            Task.Run(() => overlay.Show(Drawing, Corner)).Wait();
            Sta.Pump();

            Assert.True(overlay.IsVisible);
            Assert.False(overlay.IsActive);
            Assert.NotEqual(handle, WindowNative.GetForegroundWindow());
        });
    }
}
