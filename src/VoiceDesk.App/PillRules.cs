using System.Windows;
using System.Windows.Media;
using VoiceDesk.Core;

namespace VoiceDesk.App;

/// <summary>What VoiceDesk is up to, as the mark on the pill shows it.</summary>
internal enum PillState { Idle, Working, Paused, Problem }

/// <summary>The parts of the pill and its captions that can be checked without a window.</summary>
internal static class PillRules
{
    /// <summary>The space kept to the edge of the work area, and between the pill and its captions.</summary>
    public const double Edge = 12, Gap = 8;

    /// <summary>How close, in real pixels, the mouse of VoiceDesk may come before the pill lets clicks through.</summary>
    public const int Reach = 30;

    /// <summary>The captions show at most this many letters. The voice still says all of it.</summary>
    public const int MostSaid = 600, MostHeard = 160;

    public static Point Start(Rect work, Size pill, double? left, double? top) =>
        left is double x && top is double y && double.IsFinite(x) && double.IsFinite(y)
            ? Inside(work, pill, new Point(x, y))
            : Inside(work, pill, new Point(work.Left + (work.Width - pill.Width) / 2, work.Bottom - pill.Height - 2 * Edge));

    public static Point Inside(Rect work, Size size, Point at) => new(
        Math.Max(work.Left + Edge, Math.Min(at.X, work.Right - size.Width - Edge)),
        Math.Max(work.Top + Edge, Math.Min(at.Y, work.Bottom - size.Height - Edge)));

    /// <summary>Captions go above the pill, or below it when there is no room above.</summary>
    public static Point Captions(Rect work, Rect pill, Size captions)
    {
        double top = pill.Top - Gap - captions.Height;
        if (top < work.Top + Edge) top = pill.Bottom + Gap;
        return Inside(work, captions, new Point(pill.Left + (pill.Width - captions.Width) / 2, top));
    }

    /// <summary>How long a finished answer stays: long enough to read it.</summary>
    public static TimeSpan Stays(int letters) => TimeSpan.FromMilliseconds(Math.Clamp(3000 + letters * 45, 3500, 15000));

    public static string Cut(string? text, int most)
    {
        string plain = (text ?? "").Trim();
        if (plain.Length <= most) return plain;
        string cut = plain[..(most - 3)];
        if (char.IsHighSurrogate(cut[^1])) cut = cut[..^1];
        return cut.TrimEnd() + "...";
    }

    public static Color Mark(PillState state, bool hearing, bool speaking, bool live) =>
        hearing ? Color.FromRgb(0x3D, 0xDC, 0x84)
        : state == PillState.Problem ? Color.FromRgb(0xFF, 0x5A, 0x52)
        : state == PillState.Paused ? Color.FromRgb(0xFF, 0xB0, 0x20)
        : speaking ? Color.FromRgb(0xC0, 0x8C, 0xFF)
        : state == PillState.Working ? Color.FromRgb(0x4D, 0xA3, 0xFF)
        : live ? Color.FromRgb(0x2A, 0x9D, 0x62)
        : Color.FromRgb(0x7A, 0x80, 0x8A);

    public static string Word(PillState state, bool hearing, bool speaking, bool live) =>
        hearing ? "Hearing you"
        : state == PillState.Problem ? "Problem"
        : state == PillState.Paused ? "Paused"
        : speaking ? "Speaking"
        : state == PillState.Working ? "Working"
        : live ? "Listening"
        : "Microphone off";

    public static bool IsNear(ScreenBox box, int x, int y) =>
        x >= box.X - Reach && x < box.Right + Reach && y >= box.Y - Reach && y < box.Bottom + Reach;
}
