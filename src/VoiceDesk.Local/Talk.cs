using VoiceDesk.Core;

namespace VoiceDesk.Local;

/// <summary>One piece of a line: words or a picture.</summary>
internal sealed record Part(string? Text, Picture? Picture)
{
    public static Part Of(string text) => new(text, null);
    public static Part Of(Picture picture) => new(null, picture);
}

/// <summary>
/// One line of the conversation. A person line holds what the person and the screen gave, the other
/// lines are the model's own words. Note is the one short sentence left of the line once it has
/// left the window, or null when nothing is left. Asks marks a model line that waits for the person.
/// </summary>
internal sealed record Line(bool Person, IReadOnlyList<Part> Parts, string? Note = null, bool Asks = false);

/// <summary>
/// The conversation the brain keeps, in the shape the model was trained on: the request, a list of
/// the steps done so far, and a window with only the newest rounds and their pictures.
/// It never changes. Adding gives a new one, so a round that fails leaves the old one as it was.
/// </summary>
internal sealed class Talk
{
    public static readonly Talk Empty = new(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<Line>());

    /// <summary>The most requests of the person that are kept.</summary>
    public const int MostRequests = 4;

    /// <summary>
    /// What the person asked for, oldest first, only the last few. They are kept apart from the steps,
    /// so a long task can never push its own request out of sight.
    /// </summary>
    public IReadOnlyList<string> Requests { get; }

    /// <summary>What the person asked for last.</summary>
    public string? Request => Requests.Count > 0 ? Requests[^1] : null;

    /// <summary>What happened before the lines below, oldest first, one short sentence each.</summary>
    public IReadOnlyList<string> Steps { get; }

    /// <summary>The newest rounds, as they were said.</summary>
    public IReadOnlyList<Line> Lines { get; }

    private Talk(IReadOnlyList<string> requests, IReadOnlyList<string> steps, IReadOnlyList<Line> lines)
    {
        Requests = requests;
        Steps = steps;
        Lines = lines;
    }

    /// <summary>True when the model's last line was a question and the person has not answered yet.</summary>
    public bool Waits => Lines.Count > 0 && Lines[^1] is { Person: false, Asks: true };

    /// <summary>The size of the newest picture. 0 x 0 when there is none.</summary>
    public (int Width, int Height) NewestPicture
    {
        get
        {
            Picture? newest = Lines.SelectMany(l => l.Parts).LastOrDefault(p => p.Picture != null)?.Picture;
            return newest == null ? (0, 0) : (newest.Width, newest.Height);
        }
    }

    /// <summary>A new request of the person. The few before it stay beside it.</summary>
    public Talk Ask(string words) => new(Requests.Append(words).TakeLast(MostRequests).ToList(), Steps, Lines);

    /// <summary>A new line at the end. Two lines in a row from the same side become one.</summary>
    public Talk Add(bool person, IEnumerable<Part> parts, string? note = null, bool asks = false)
    {
        var lines = new List<Line>(Lines);
        var added = parts.ToList();
        if (lines.Count > 0 && lines[^1].Person == person)
        {
            Line last = lines[^1];
            string? both = last.Note == null ? note : note == null ? last.Note : last.Note + " " + note;
            lines[^1] = new Line(person, last.Parts.Concat(added).ToList(), both, asks);
        }
        else
        {
            lines.Add(new Line(person, added, note, asks));
        }
        return new Talk(Requests, Steps, lines);
    }

    /// <summary>
    /// Keeps the rounds with the newest pictures as they were said. Every line before them leaves only
    /// its note, as a step. The oldest steps go when there are too many or they are too long.
    /// </summary>
    public Talk Fit(int keepPictures, int mostSteps, int mostChars)
    {
        if (Lines.Count == 0) return this;
        int keep = Math.Max(0, keepPictures);

        // The window starts at the line that holds the oldest of the pictures to keep.
        int start = 0, seen = 0;
        for (int i = Lines.Count - 1; i >= 0 && keep > 0; i--)
        {
            seen += Pictures(Lines[i]);
            if (seen >= keep)
            {
                start = i;
                break;
            }
        }

        // Without pictures to go by, it is as long as that many rounds would be. It opens with the person.
        int most = keep == 0 ? 1 : 2 * keep + 1;
        start = Math.Max(start, Lines.Count - most);
        while (start < Lines.Count - 1 && !Lines[start].Person) start++;

        var steps = new List<string>(Steps);
        steps.AddRange(Lines.Take(start).Where(l => l.Note != null).Select(l => l.Note!));
        while (steps.Count > Math.Max(0, mostSteps) || (steps.Count > 0 && steps.Sum(s => s.Length) > mostChars))
            steps.RemoveAt(0);

        // A line can hold more pictures than may stay. The older ones in it are taken out.
        var lines = Lines.Skip(start).ToList();
        int tooMany = lines.Sum(Pictures) - keep;
        for (int i = 0; i < lines.Count && tooMany > 0; i++)
        {
            if (Pictures(lines[i]) == 0) continue;
            var parts = new List<Part>(lines[i].Parts.Count);
            foreach (Part part in lines[i].Parts)
            {
                if (part.Picture != null && tooMany > 0) tooMany--;
                else parts.Add(part);
            }
            lines[i] = lines[i] with { Parts = parts };
        }

        return new Talk(Requests, steps, lines);
    }

    private static int Pictures(Line line) => line.Parts.Count(p => p.Picture != null);
}
