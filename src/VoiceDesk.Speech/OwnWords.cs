using System.Text;

namespace VoiceDesk.Speech;

/// <summary>Tells the words of VoiceDesk itself, heard back through the microphone, from those of the person.</summary>
internal static class OwnWords
{
    /// <summary>So much of the text has to be its own, in the same order. A guess: the speech model hears some words of an echo wrongly.</summary>
    private const double Mostly = 0.7;

    /// <summary>Alone these are never dropped: a stop too many does less harm than one that is not heard.</summary>
    private static readonly HashSet<string> Stops = ["stop", "no", "wait", "cancel", "стоп", "нет", "стой", "подожди", "отмена", "хватит"];

    /// <summary>With a stop these are the words that decide something. When VoiceDesk did not say them, the person did.</summary>
    private static readonly HashSet<string> Yes = ["yes", "да"];

    /// <summary>True when the text is mostly what VoiceDesk was just saying.</summary>
    /// <param name="said">What it said, in as many ways of writing as are known.</param>
    public static bool Are(string heard, string said)
    {
        string[] words = Split(heard), own = Split(said);
        if (words.Length == 0 || own.Length == 0 || words.All(Stops.Contains)) return false;
        if (words.Any(word => (Stops.Contains(word) || Yes.Contains(word)) && !own.Contains(word))) return false;
        return InOrder(words, own) >= Mostly * words.Length;
    }

    /// <summary>How many of the words also come in the other text, in the same order.</summary>
    private static int InOrder(string[] words, string[] own)
    {
        var most = new int[own.Length + 1];
        foreach (string word in words)
        {
            int corner = 0;
            for (int i = 1; i <= own.Length; i++)
            {
                int above = most[i];
                most[i] = word == own[i - 1] ? corner + 1 : Math.Max(above, most[i - 1]);
                corner = above;
            }
        }
        return most[^1];
    }

    private static string[] Split(string text)
    {
        var bare = new StringBuilder();
        foreach (char c in text.ToLowerInvariant())
            // An apostrophe is written or not. The two Russian letters are written for each other.
            if (c is not ('\'' or '\u2019')) bare.Append(c == 'ё' ? 'е' : char.IsLetterOrDigit(c) ? c : ' ');
        return bare.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}
