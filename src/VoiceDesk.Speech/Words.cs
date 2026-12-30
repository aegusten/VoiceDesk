using System.Text;
using System.Text.RegularExpressions;

namespace VoiceDesk.Speech;

/// <summary>Plain rules on text: which alphabet it is in, and what the speech model made up.</summary>
public static partial class Words
{
    /// <summary>
    /// Phrases the speech model gives when nobody spoke, in lower case and without signs.
    /// The first three were seen from this model (large-v3-turbo) on made-up clips: silence, a click and a short tone.
    /// The others are known habits of the model, from the subtitles it learned from. They were not seen here.
    /// </summary>
    private static readonly HashSet<string> MadeUp = new()
    {
        "thank you",
        "you",
        "bye",
        "thanks for watching",
        "thank you for watching",
        "спасибо за просмотр",
        "продолжение следует",
        "субтитры сделал dimatorzok",
    };

    private static readonly char[] SentenceEnds = { '.', '!', '?', '…' };

    /// <summary>A note of the model about a sound, like [BLANK_AUDIO] or (silence): brackets that start a word.</summary>
    [GeneratedRegex(@"(?<!\S)(\[[^\]]*\]|\([^)]*\))")]
    private static partial Regex Notes();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Gaps();

    /// <summary>
    /// True when the text holds a Cyrillic letter. Such text has to go to a Russian voice:
    /// the English voices of Windows skip Russian words without a sound.
    /// </summary>
    public static bool HasCyrillic(string text)
    {
        foreach (char c in text)
            if (c is >= '\u0400' and <= '\u052F') return true;
        return false;
    }

    /// <summary>
    /// What the speech model heard, without what it made up. Empty when nothing real is left.
    /// Notes in brackets and text without a letter or digit are never speech.
    /// A phrase like "Thank you." is only thrown away when the clip was faint, because a person may really say it.
    /// </summary>
    public static string Tidy(string? heard, bool faint)
    {
        string text = Gaps().Replace(Notes().Replace(heard ?? "", " "), " ").Trim();
        if (!text.Any(char.IsLetterOrDigit)) return "";
        return faint && IsMadeUp(text) ? "" : text;
    }

    /// <summary>True when every sentence of the text is a known made-up phrase.</summary>
    private static bool IsMadeUp(string text) =>
        text.Split(SentenceEnds, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(sentence => MadeUp.Contains(Bare(sentence)));

    /// <summary>A sentence in lower case with only its letters, digits and spaces.</summary>
    private static string Bare(string sentence)
    {
        var bare = new StringBuilder();
        foreach (char c in sentence.ToLowerInvariant())
            if (char.IsLetterOrDigit(c) || c == ' ') bare.Append(c);
        return bare.ToString().Trim();
    }
}
