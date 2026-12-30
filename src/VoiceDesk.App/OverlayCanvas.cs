using System.Windows;
using System.Windows.Media;

namespace VoiceDesk.App;

/// <summary>Paints the marks of the drawing layer. It needs no window, so its picture can be checked in a test.</summary>
internal sealed class OverlayCanvas : FrameworkElement
{
    /// <summary>A dark rim under every line, so a mark can be seen on a page of its own color.</summary>
    private const double Rim = 1.5;

    /// <summary>How round the corners of an outline are.</summary>
    private const double Round = 2;

    private static readonly Color Dark = Color.FromArgb(0xB0, 0x10, 0x11, 0x13);
    private static readonly Brush PlateFill = Frozen(new SolidColorBrush(Color.FromArgb(0xEB, 0x1E, 0x1F, 0x22)));
    // A gray edge, so the dark plate can be told from a dark page.
    private static readonly Pen PlateEdge = Line(Color.FromRgb(0x6A, 0x6E, 0x76), 1);
    private static readonly Pen RimLine = Line(Dark, OverlayRules.Thick + 2 * Rim);
    private static readonly Pen HeadRim = Line(Dark, 2 * Rim);

    private IReadOnlyList<Mark> _marks = Array.Empty<Mark>();

    public OverlayCanvas()
    {
        // The layer is only looked at. Nothing in it may catch the mouse or the keyboard.
        IsHitTestVisible = false;
        Focusable = false;
    }

    /// <summary>What is painted now.</summary>
    public IReadOnlyList<Mark> Marks => _marks;

    /// <summary>Paints these marks in place of the ones before. Nothing or null wipes the canvas.</summary>
    public void Draw(IReadOnlyList<Mark>? marks)
    {
        // A copy, so the painting cannot change when the caller changes its list.
        _marks = marks == null || marks.Count == 0 ? Array.Empty<Mark>() : marks.ToArray();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext paint)
    {
        // First every rim, then every color: the rim of a head must not cut through the line it sits on.
        foreach (Mark mark in _marks)
        {
            switch (mark)
            {
                case Shaft shaft:
                    paint.DrawLine(RimLine, shaft.From, shaft.To);
                    break;
                case Head head:
                    paint.DrawGeometry(null, HeadRim, Triangle(head));
                    break;
                case Outline outline:
                    paint.DrawRoundedRectangle(null, RimLine, outline.Line, Round, Round);
                    break;
            }
        }

        foreach (Mark mark in _marks)
        {
            switch (mark)
            {
                case Shaft shaft:
                    paint.DrawLine(Line(shaft.Color, OverlayRules.Thick), shaft.From, shaft.To);
                    break;
                case Head head:
                    paint.DrawGeometry(Fill(head.Color), null, Triangle(head));
                    break;
                case Outline outline:
                    paint.DrawRoundedRectangle(null, Line(outline.Color, OverlayRules.Thick), outline.Line, Round, Round);
                    break;
            }
        }

        // The notes come last. A line across a note makes it hard to read, a note across a line does no harm.
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (Plate plate in _marks.OfType<Plate>())
        {
            paint.DrawRoundedRectangle(PlateFill, PlateEdge, plate.Area, 6, 6);
            paint.DrawText(
                OverlayRules.Words(plate.Text, plate.Color, pixelsPerDip),
                new Point(plate.Area.X + OverlayRules.Pad, plate.Area.Y + OverlayRules.Pad));
        }
    }

    private static Geometry Triangle(Head head)
    {
        var triangle = new StreamGeometry();
        using (StreamGeometryContext path = triangle.Open())
        {
            path.BeginFigure(head.Tip, isFilled: true, isClosed: true);
            path.LineTo(head.SideA, isStroked: true, isSmoothJoin: true);
            path.LineTo(head.SideB, isStroked: true, isSmoothJoin: true);
        }
        triangle.Freeze();
        return triangle;
    }

    private static Brush Fill(Color color) => Frozen(new SolidColorBrush(color));

    private static Pen Line(Color color, double thick)
    {
        var pen = new Pen(Fill(color), thick)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }

    private static T Frozen<T>(T brush) where T : Freezable
    {
        brush.Freeze();
        return brush;
    }
}
