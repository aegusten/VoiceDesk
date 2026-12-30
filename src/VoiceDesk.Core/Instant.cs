using System.Text.Json;

namespace VoiceDesk.Core;

/// <summary>
/// A few small commands that mean the same on every screen, so they run at once without the brain.
/// Only when the whole sentence is one of them: "scroll down to the prices" needs eyes and goes to the
/// brain. Nothing here sends, deletes or closes anything. The idea comes from Freefall (MIT).
/// </summary>
public sealed record Instant(string Action, IReadOnlyDictionary<string, JsonElement> Input)
{
    /// <summary>True when it does no harm even if somebody else in the room said it.</summary>
    public bool Harmless => Action == "scroll";

    private static readonly Dictionary<string, Instant> Known = Table(
        (Scroll("down", 5), new[] { "scroll down", "scroll", "down", "прокрути вниз", "листай вниз", "вниз" }),
        (Scroll("up", 5), new[] { "scroll up", "up", "прокрути вверх", "листай вверх", "вверх" }),
        (Key("Page_Down"), new[] { "page down", "next page", "следующая страница" }),
        (Key("Page_Up"), new[] { "page up", "previous page", "предыдущая страница" }),
        (Key("ctrl+Home"), new[] { "go to the top", "scroll to the top", "в начало" }),
        (Key("ctrl+End"), new[] { "go to the bottom", "scroll to the bottom", "в конец" }),
        (Key("ctrl+c"), new[] { "copy", "copy that", "copy this", "копируй", "скопируй" }),
        (Key("ctrl+z"), new[] { "undo", "undo that", "отмени действие" }),
        (Key("ctrl+a"), new[] { "select all", "выдели все", "выдели всё" }));

    public static Instant? Find(string? words)
    {
        string plain = string.Join(' ', (words ?? "").Trim().TrimEnd('.', '!').ToLowerInvariant()
            .Replace(",", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        foreach (string polite in new[] { "please ", "пожалуйста " })
            if (plain.StartsWith(polite, StringComparison.Ordinal)) plain = plain[polite.Length..];
        foreach (string polite in new[] { " please", " пожалуйста" })
            if (plain.EndsWith(polite, StringComparison.Ordinal)) plain = plain[..^polite.Length];
        return Known.GetValueOrDefault(plain);
    }

    private static Instant Key(string text) => new("key", Values(new { text }));

    private static Instant Scroll(string way, int amount) =>
        new("scroll", Values(new { scroll_direction = way, scroll_amount = amount }));

    private static IReadOnlyDictionary<string, JsonElement> Values(object input) =>
        JsonSerializer.SerializeToElement(input).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private static Dictionary<string, Instant> Table(params ValueTuple<Instant, string[]>[] rows)
    {
        var table = new Dictionary<string, Instant>();
        foreach (var (what, names) in rows)
            foreach (string name in names) table[name] = what;
        return table;
    }
}
