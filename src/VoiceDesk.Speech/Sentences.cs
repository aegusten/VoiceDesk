using System.Text.RegularExpressions;

namespace VoiceDesk.Speech;

/// <summary>One sentence to speak and its language, "en" or "ru".</summary>
internal readonly record struct Sentence(string Text, string Language);

/// <summary>Cuts a text into sentences, so the first can be heard while the others are still being made.</summary>
internal static partial class Sentences
{
    /// <summary>A longer sentence is cut at a comma or a gap: the voice makes a piece as a whole, and the person waits for it.</summary>
    public const int Longest = 250;

    /// <summary>Short forms whose dot ends no sentence even before a capital letter. Those with a dot inside, like "e.g.", need no entry.</summary>
    private static readonly HashSet<string> ShortForms = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mr", "Mrs", "Ms", "Dr", "Prof", "St", "vs", "г-н", "г-жа", "им", "ул", "стр", "рис",
    };

    /// <summary>The signs that may end a sentence, with the quotes and brackets that close after them.</summary>
    [GeneratedRegex("""[.!?…]+["'»”’)\]]*(?= )""")]
    private static partial Regex Ends();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Gaps();

    /// <summary>The sentences in their order. A piece without a letter or digit is left out: there is nothing to say in it.</summary>
    public static List<Sentence> Split(string? text)
    {
        var sentences = new List<Sentence>();
        if (string.IsNullOrWhiteSpace(text)) return sentences;

        string whole = Language(text);
        foreach (string line in text.Split('\n', '\r'))
            foreach (string sentence in SplitLine(Gaps().Replace(line, " ").Trim()))
                foreach (string piece in Shorten(sentence))
                    if (piece.Any(char.IsLetterOrDigit))
                        // "42." has no letters of its own, so it is read in the language around it.
                        sentences.Add(new Sentence(piece, piece.Any(char.IsLetter) ? Language(piece) : whole));
        return sentences;
    }

    private static string Language(string text) => Words.HasCyrillic(text) ? "ru" : "en";

    private static IEnumerable<string> SplitLine(string line)
    {
        int start = 0;
        foreach (Match end in Ends().Matches(line))
        {
            int after = end.Index + end.Length;
            // The line is trimmed and has single gaps, so a sign always stands behind the gap.
            if (char.IsLower(line[after + 1])) continue;
            if (end.Value == "." && KeepsGoing(line[start..end.Index])) continue;
            yield return line[start..after];
            start = after + 1;
        }
        yield return line[start..];
    }

    /// <summary>True when the dot after this text belongs to a list number, a first letter of a name or a short form.</summary>
    private static bool KeepsGoing(string before)
    {
        if (before.Length > 0 && before.All(char.IsDigit)) return true;
        string word = before[(before.LastIndexOf(' ') + 1)..].TrimStart('"', '\'', '«', '“', '(', '[');
        if (word.Length == 1) return char.IsUpper(word[0]) && word is not ("I" or "Я");
        return ShortForms.Contains(word) || word.Split('.') is { Length: > 1 } parts && parts.All(part => part.Length == 1 && char.IsLetter(part[0]));
    }

    private static IEnumerable<string> Shorten(string sentence)
    {
        while (sentence.Length > Longest)
        {
            // A cut in the first half would leave a stump, so there the next best place is taken.
            int cut = sentence.LastIndexOfAny([',', ';', ':'], Longest - 1) + 1;
            if (cut < Longest / 2 || sentence[cut] != ' ') cut = sentence.LastIndexOf(' ', Longest);
            if (cut < Longest / 2) cut = char.IsLowSurrogate(sentence[Longest]) ? Longest - 1 : Longest;
            yield return sentence[..cut];
            sentence = sentence[cut..].TrimStart();
        }
        yield return sentence;
    }
}
