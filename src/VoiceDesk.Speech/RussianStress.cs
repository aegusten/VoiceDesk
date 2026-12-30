using System.Text.RegularExpressions;

namespace VoiceDesk.Speech;

/// <summary>
/// Shows the voice where the stress of a Russian word is, by the sign U+0301 behind the stressed vowel.
/// The voice guesses it from the letters alone and is sometimes wrong.
/// </summary>
/// <remarks>
/// Only whole words from the list are touched. A form that is not in the list, such as another case, stays as it is.
/// There is no ready list on purpose. With the Supertonic voice the signs did harm: of 72 common words sent through the voice
/// and back through the speech model, 5 that were right without the sign came back wrong with it and 2 the other way round,
/// and in sentences none got better. A word belongs in the list only when a person hears it said wrong.
/// </remarks>
public sealed partial class RussianStress
{
    private const char Sign = '\u0301';

    [GeneratedRegex(@"[\u0400-\u052F\u0301]+")]
    private static partial Regex Word();

    private readonly Dictionary<string, int> _places = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="words">Words with their stress sign. A later one replaces an earlier one, and one that is not written right is left out.</param>
    public RussianStress(IEnumerable<string> words)
    {
        foreach (string word in words)
        {
            int place = word.IndexOf(Sign);
            if (place < 1 || place != word.LastIndexOf(Sign)) continue;
            if (!"аеиоуыэюя".Contains(char.ToLowerInvariant(word[place - 1]))) continue;
            if (Word().Match(word).Length != word.Length) continue;
            _places[word.Remove(place, 1)] = place;
        }
    }

    /// <summary>The text with the stress sign put into the words that are known. A word that has a sign already is not touched.</summary>
    public string Mark(string text) =>
        Word().Replace(text, word => _places.TryGetValue(word.Value, out int place) ? word.Value.Insert(place, "\u0301") : word.Value);
}
