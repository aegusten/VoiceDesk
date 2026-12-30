using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VoiceDesk.Core;

namespace VoiceDesk.App;

/// <summary>One thing the drawing layer paints. Points are WPF units from the top left corner of its window.</summary>
internal abstract record Mark(Color Color);

/// <summary>The line of an arrow. It ends where the head begins.</summary>
internal sealed record Shaft(Point From, Point To, Color Color) : Mark(Color);

/// <summary>The head of an arrow, a filled triangle.</summary>
internal sealed record Head(Point Tip, Point SideA, Point SideB, Color Color) : Mark(Color);

/// <summary>The outline of a box. The rectangle is the middle of its line.</summary>
internal sealed record Outline(Rect Line, Color Color) : Mark(Color);

/// <summary>A note: its text on a dark plate.</summary>
internal sealed record Plate(Rect Area, string Text, Color Color) : Mark(Color);

/// <summary>
/// The parts of the drawing layer that can be checked without a window: where a point of the
/// brain's picture lands in the window, the form of an arrow head, the colors, and where a note fits.
/// </summary>
internal static class OverlayRules
{
    /// <summary>How thick the line of an arrow or a box is, in WPF units.</summary>
    public const double Thick = 4;

    /// <summary>The head of an arrow, from its tip back along the line, and across.</summary>
    public const double HeadLength = 22;
    public const double HeadWidth = 18;

    public const double TextSize = 16;

    /// <summary>The widest a note gets before its text goes on to the next line.</summary>
    public const double MostTextWidth = 360;

    /// <summary>The space between the text of a note and the edge of its plate.</summary>
    public const double Pad = 8;

    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    // Bright ones, so a mark stands out on a light page and on a dark one.
    private static readonly Dictionary<string, Color> Inks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["red"] = Color.FromRgb(0xFF, 0x3B, 0x30),
        ["yellow"] = Color.FromRgb(0xFF, 0xD6, 0x0A),
        ["green"] = Color.FromRgb(0x34, 0xC7, 0x59),
        ["blue"] = Color.FromRgb(0x2E, 0x9B, 0xFF),
        ["white"] = Color.FromRgb(0xFF, 0xFF, 0xFF),
    };

    /// <summary>The color to paint with. A name that is not known gets the first color, as a shape without a color does.</summary>
    public static Color Ink(string? name) =>
        Inks.TryGetValue((name ?? "").Trim(), out Color ink) ? ink : Inks[Shapes.Colors[0]];

    /// <summary>A point of the picture as the middle of its screen pixel, in the units of the window.</summary>
    public static Point Spot(View view, int x, int y, double scale)
    {
        scale = Sane(scale);
        (int screenX, int screenY) = view.ToScreen(x, y);
        return new Point((screenX - view.Screen.X + 0.5) / scale, (screenY - view.Screen.Y + 0.5) / scale);
    }

    /// <summary>A box of the picture, corner to corner, in the units of the window.</summary>
    public static Rect Area(View view, int x0, int y0, int x1, int y1, double scale)
    {
        scale = Sane(scale);
        ScreenBox box = view.ToScreen(x0, y0, x1, y1);
        return new Rect((box.X - view.Screen.X) / scale, (box.Y - view.Screen.Y) / scale, box.Width / scale, box.Height / scale);
    }

    /// <summary>The size of the window in its own units. It lies exactly on the screen of the view.</summary>
    public static Size Room(View view, double scale)
    {
        scale = Sane(scale);
        return new Size(view.Screen.Width / scale, view.Screen.Height / scale);
    }

    /// <summary>
    /// The head of an arrow: where it meets the line, and its two sides. A short arrow gets a head
    /// of half its length, so some line is left. Null when the arrow has no length and so no direction.
    /// </summary>
    public static (Point Root, Point SideA, Point SideB)? HeadOf(Point from, Point tip)
    {
        Vector along = tip - from;
        double length = along.Length;
        if (!(length > 0) || double.IsInfinity(length)) return null;
        along /= length;

        double back = Math.Min(HeadLength, length / 2);
        double half = back * HeadWidth / HeadLength / 2;
        Point root = tip - along * back;
        var across = new Vector(-along.Y, along.X);
        return (root, root + across * half, root - across * half);
    }

    /// <summary>Where a note of that size goes so that all of it is in the window. When it is too large, its start is kept.</summary>
    public static Point Fit(Point at, Size size, Size window) =>
        new(Math.Max(0, Math.Min(at.X, window.Width - size.Width)), Math.Max(0, Math.Min(at.Y, window.Height - size.Height)));

    /// <summary>The text of a note, laid out and wrapped at the widest a note gets. Signs in it are only text, never commands.</summary>
    public static FormattedText Words(string text, Color color, double pixelsPerDip)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, TextSize, brush, Sane(pixelsPerDip))
        {
            MaxTextWidth = MostTextWidth,
        };
    }

    /// <summary>
    /// What to paint for these shapes, in their order. A shape that cannot be painted is left out:
    /// an arrow without length, a note without text, a kind this layer does not know.
    /// </summary>
    public static IReadOnlyList<Mark> Plan(IReadOnlyList<Shape>? shapes, View view, double scale)
    {
        var marks = new List<Mark>();
        if (shapes == null) return marks;

        scale = Sane(scale);
        Size room = Room(view, scale);
        foreach (Shape shape in shapes)
        {
            switch (shape)
            {
                case Arrow arrow:
                {
                    Point from = Spot(view, arrow.X0, arrow.Y0, scale);
                    Point tip = Spot(view, arrow.X1, arrow.Y1, scale);
                    if (HeadOf(from, tip) is not var (root, sideA, sideB)) break;
                    Color ink = Ink(arrow.Color);
                    marks.Add(new Shaft(from, root, ink));
                    marks.Add(new Head(tip, sideA, sideB, ink));
                    break;
                }

                case Box box:
                {
                    // The line runs around the box, so the thing in it stays free. At the edge of the screen it moves in.
                    if (room.Width <= Thick || room.Height <= Thick) break;
                    Rect line = Area(view, box.X0, box.Y0, box.X1, box.Y1, scale);
                    line.Inflate(Thick / 2, Thick / 2);
                    line.Intersect(new Rect(Thick / 2, Thick / 2, room.Width - Thick, room.Height - Thick));
                    if (!line.IsEmpty) marks.Add(new Outline(line, Ink(box.Color)));
                    break;
                }

                case Label label when !string.IsNullOrWhiteSpace(label.Text):
                {
                    Color ink = Ink(label.Color);
                    FormattedText words = Words(label.Text, ink, scale);
                    var size = new Size(Math.Ceiling(words.Width) + 2 * Pad, Math.Ceiling(words.Height) + 2 * Pad);
                    (int screenX, int screenY) = view.ToScreen(label.X, label.Y);
                    var corner = new Point((screenX - view.Screen.X) / scale, (screenY - view.Screen.Y) / scale);
                    marks.Add(new Plate(new Rect(Fit(corner, size, room), size), label.Text, ink));
                    break;
                }
            }
        }
        return marks;
    }

    /// <summary>A scale no screen can have counts as 1, so a wrong number never throws the drawing off the screen.</summary>
    private static double Sane(double scale) => scale > 0 && !double.IsInfinity(scale) ? scale : 1;
}
