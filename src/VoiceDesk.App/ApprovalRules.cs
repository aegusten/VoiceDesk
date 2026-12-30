using System.Windows;
using VoiceDesk.Core;
using VoiceDesk.Core.Win;

namespace VoiceDesk.App;

/// <summary>The parts of the question that can be checked without a window.</summary>
internal static class ApprovalRules
{
    /// <summary>Allow does nothing for this long: a click that was already on its way was not meant for it.</summary>
    public const int DeafMs = 700;

    /// <summary>The click must be this fresh. An older one belongs to something else.</summary>
    public const int FreshMs = 1000;

    /// <summary>The hand must be still for this long after the answer before VoiceDesk moves the mouse again.</summary>
    public const int StillMs = 400;

    /// <summary>
    /// True when this click was made by the person's own hand, went down and up on Allow, and began
    /// after the question could be read. Without a watch on the mouse there is no such click, so
    /// nothing is ever allowed then.
    /// </summary>
    public static bool IsYes(OwnClick? click, ScreenBox? allow, long shownMs, long nowMs) =>
        click != null && allow is { } box
        && Holds(box, click.DownX, click.DownY) && Holds(box, click.UpX, click.UpY)
        && click.DownMs >= shownMs + DeafMs
        && nowMs - click.UpMs <= FreshMs;

    public static bool Holds(ScreenBox box, int x, int y) => x >= box.X && x < box.Right && y >= box.Y && y < box.Bottom;

    /// <summary>What the person does on the way to the question and on it is no take-over. Anything else is.</summary>
    public static bool Excused(PersonInput kind, int x, int y, ScreenBox? question) =>
        kind == PersonInput.Move || (kind == PersonInput.Button && question is { } box && Holds(box, x, y));

    /// <summary>Above the pill and its captions, or below them when there is no room.</summary>
    public static Point Place(Rect work, Rect pill, Size question) => PillRules.Captions(work, pill, question);
}
