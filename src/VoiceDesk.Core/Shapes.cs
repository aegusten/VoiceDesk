using System.Text.Json;

namespace VoiceDesk.Core;

/// <summary>Something the brain may draw on top of the screen. All points are pixels of the picture the brain sees.</summary>
public abstract record Shape(string Color);

/// <summary>A line from the first point to the second, with a head at the second.</summary>
public sealed record Arrow(int X0, int Y0, int X1, int Y1, string Color) : Shape(Color);

/// <summary>An outline around a part of the picture, corner to corner.</summary>
public sealed record Box(int X0, int Y0, int X1, int Y1, string Color) : Shape(Color);

/// <summary>A short text. The point is its top left corner. Named Label because Note is the line for the bar.</summary>
public sealed record Label(int X, int Y, string Text, string Color) : Shape(Color);

/// <summary>The drawing layer over the screen. The loop talks to this, so it can be faked in tests.</summary>
public interface IOverlay
{
    /// <summary>Draws these shapes in place of what was drawn before.</summary>
    void Show(IReadOnlyList<Shape> shapes, View view);

    void Clear();
}

/// <summary>
/// Reads the input of our draw tool. The brain writes it freely, so nothing here trusts it:
/// a wrong input never throws, it comes back as one plain sentence the brain can act on.
/// </summary>
public static class Shapes
{
    /// <summary>The most shapes in one drawing. More than this hides the screen instead of explaining it.</summary>
    public const int Most = 20;

    /// <summary>The longest text of a note, so a note stays a note and does not cover the screen.</summary>
    public const int LongestText = 200;

    public static readonly IReadOnlyList<string> Kinds = new[] { "arrow", "box", "note" };

    /// <summary>The first one is used when a shape names no color.</summary>
    public static readonly IReadOnlyList<string> Colors = new[] { "red", "yellow", "green", "blue", "white" };

    public const string ToolDescription =
        "Draws arrows, boxes and short notes on top of the person's screen, so they can see where something is. " +
        "Call it when the person asks where something is, how to do something themselves, or to be shown or pointed to something, for example \"show me where to click\", " +
        "\"which button is it\" or \"mark the save icon\". Do not call it for work they want you to do with the mouse and keyboard.\n\n" +
        "All points are pixels of your latest screen picture, the same as for mouse actions: x counts from the left edge " +
        "and y from the top edge. Each call replaces what was drawn before, so send every shape that should be visible, " +
        "1 to 20 in one call.\n\n" +
        "The person sees the drawing but you do not: it is left out of your screen pictures, and clicks pass through it. " +
        "So do not take a new picture to check it. After the call, tell the person in a few words what the shapes point at.";

    /// <summary>
    /// Only words that the brain takes in every mode: no counts or lengths, and no extra parts.
    /// The counts are said in the descriptions and checked in <see cref="Parse"/>.
    /// </summary>
    public const string ToolInputSchema = """
        {
          "type": "object",
          "properties": {
            "shapes": {
              "type": "array",
              "description": "The shapes to draw, 1 to 20. They replace the earlier drawing.",
              "items": {
                "anyOf": [
                  {
                    "type": "object",
                    "description": "An arrow that points at something. Its head is at \"to\".",
                    "properties": {
                      "kind": { "type": "string", "enum": ["arrow"] },
                      "from": { "type": "array", "items": { "type": "integer" }, "description": "Where the arrow starts, as [x, y]." },
                      "to": { "type": "array", "items": { "type": "integer" }, "description": "Where the arrow points, as [x, y]. Put it on the thing you mean." },
                      "color": { "type": "string", "enum": ["red", "yellow", "green", "blue", "white"], "description": "Red when left out." }
                    },
                    "required": ["kind", "from", "to"],
                    "additionalProperties": false
                  },
                  {
                    "type": "object",
                    "description": "An outline around a part of the screen.",
                    "properties": {
                      "kind": { "type": "string", "enum": ["box"] },
                      "region": { "type": "array", "items": { "type": "integer" }, "description": "The corners as [x0, y0, x1, y1]: top left, then bottom right. x1 must be larger than x0 and y1 larger than y0." },
                      "color": { "type": "string", "enum": ["red", "yellow", "green", "blue", "white"], "description": "Red when left out." }
                    },
                    "required": ["kind", "region"],
                    "additionalProperties": false
                  },
                  {
                    "type": "object",
                    "description": "A short text on a dark background.",
                    "properties": {
                      "kind": { "type": "string", "enum": ["note"] },
                      "at": { "type": "array", "items": { "type": "integer" }, "description": "The top left corner of the note, as [x, y]. Put it beside the thing, not on top of it." },
                      "text": { "type": "string", "description": "1 to 200 characters, in the person's language. A few words are best." },
                      "color": { "type": "string", "enum": ["red", "yellow", "green", "blue", "white"], "description": "Red when left out." }
                    },
                    "required": ["kind", "at", "text"],
                    "additionalProperties": false
                  }
                ]
              }
            }
          },
          "required": ["shapes"],
          "additionalProperties": false
        }
        """;

    /// <summary>
    /// The shapes of one draw call, or null with the reason in plain words. One wrong shape refuses
    /// the whole call, so the person never sees half a drawing.
    /// </summary>
    public static List<Shape>? Parse(IReadOnlyDictionary<string, JsonElement> input, View view, out string problem)
    {
        problem = "";
        if (!input.TryGetValue("shapes", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
        {
            problem = "Give the shapes as a list named \"shapes\".";
            return null;
        }

        int count = list.GetArrayLength();
        if (count == 0)
        {
            problem = $"The list of shapes is empty. Give 1 to {Most} shapes.";
            return null;
        }
        if (count > Most)
        {
            problem = $"There are {count} shapes. Give 1 to {Most} shapes.";
            return null;
        }

        var shapes = new List<Shape>(count);
        foreach (JsonElement entry in list.EnumerateArray())
        {
            Shape? shape = One(entry, view, out string wrong);
            if (shape == null)
            {
                problem = $"Shape {shapes.Count + 1}: {wrong}";
                return null;
            }
            shapes.Add(shape);
        }
        return shapes;
    }

    private static Shape? One(JsonElement entry, View view, out string wrong)
    {
        wrong = "";
        if (entry.ValueKind != JsonValueKind.Object)
            return Refuse(out wrong, $"it must be an object with a \"kind\": {Listed(Kinds)}.");

        if (Part(entry, "kind") is not { } kindPart)
            return Refuse(out wrong, $"the kind is missing. Use {Listed(Kinds)}.");
        string? kind = Known(kindPart, Kinds);
        if (kind == null)
            return Refuse(out wrong, $"the kind {Shown(kindPart)} is not known. Use {Listed(Kinds)}.");

        string color = Colors[0];
        if (Part(entry, "color") is { } colorPart)
        {
            string? named = Known(colorPart, Colors);
            if (named == null)
                return Refuse(out wrong, $"the color {Shown(colorPart)} is not known. Use {Listed(Colors)}.");
            color = named;
        }

        switch (kind)
        {
            case "arrow":
            {
                if (!Numbers(entry, "from", 2, out int[] from))
                    return Refuse(out wrong, "an arrow needs \"from\" as two numbers, [x, y].");
                if (!Numbers(entry, "to", 2, out int[] to))
                    return Refuse(out wrong, "an arrow needs \"to\" as two numbers, [x, y].");
                if (!view.Holds(from[0], from[1]))
                    return Refuse(out wrong, Outside("\"from\" is", from[0], from[1], view));
                if (!view.Holds(to[0], to[1]))
                    return Refuse(out wrong, Outside("\"to\" is", to[0], to[1], view));
                // An arrow without length has no direction, so there is nothing to draw.
                if (from[0] == to[0] && from[1] == to[1])
                    return Refuse(out wrong, $"the arrow starts and ends at the same point, {from[0]}, {from[1]}.");
                return new Arrow(from[0], from[1], to[0], to[1], color);
            }

            case "box":
            {
                if (!Numbers(entry, "region", 4, out int[] r))
                    return Refuse(out wrong, "a box needs \"region\" as four numbers, [x0, y0, x1, y1].");
                if (!view.Holds(r[0], r[1]))
                    return Refuse(out wrong, Outside("\"region\" has a corner", r[0], r[1], view));
                if (!view.Holds(r[2], r[3]))
                    return Refuse(out wrong, Outside("\"region\" has a corner", r[2], r[3], view));
                if (r[2] <= r[0] || r[3] <= r[1])
                    return Refuse(out wrong, $"a box needs x1 larger than x0 and y1 larger than y0, but the region is [{r[0]}, {r[1]}, {r[2]}, {r[3]}].");
                return new Box(r[0], r[1], r[2], r[3], color);
            }

            default:
            {
                if (!Numbers(entry, "at", 2, out int[] at))
                    return Refuse(out wrong, "a note needs \"at\" as two numbers, [x, y].");
                if (!view.Holds(at[0], at[1]))
                    return Refuse(out wrong, Outside("\"at\" is", at[0], at[1], view));
                string? text = Part(entry, "text") is { ValueKind: JsonValueKind.String } words ? words.GetString()!.Trim() : null;
                if (string.IsNullOrEmpty(text))
                    return Refuse(out wrong, $"a note needs \"text\" of 1 to {LongestText} characters.");
                if (text.Length > LongestText)
                    return Refuse(out wrong, $"the \"text\" of the note has {text.Length} characters. Keep it to 1 to {LongestText}.");
                return new Label(at[0], at[1], text, color);
            }
        }
    }

    private static Shape? Refuse(out string wrong, string why)
    {
        wrong = why;
        return null;
    }

    /// <summary>A named part of a shape. A part set to null counts as left out.</summary>
    private static JsonElement? Part(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value : null;

    /// <summary>The word as we spell it, when the part is one of the known words in any letter case.</summary>
    private static string? Known(JsonElement part, IReadOnlyList<string> words)
    {
        if (part.ValueKind != JsonValueKind.String) return null;
        string given = part.GetString()!;
        return words.FirstOrDefault(word => word.Equals(given, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A list of that many numbers, each rounded to a whole pixel.</summary>
    private static bool Numbers(JsonElement entry, string name, int count, out int[] values)
    {
        values = new int[count];
        if (Part(entry, name) is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() != count) return false;

        int i = 0;
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out double value)) return false;
            values[i++] = Pixel(value);
        }
        return true;
    }

    /// <summary>
    /// The nearest whole pixel, with a half rounded away from zero. A number too big for any screen
    /// stays too big: .NET turns it into the largest whole number, never into a point inside.
    /// </summary>
    private static int Pixel(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    private static string Outside(string what, int x, int y, View view) =>
        $"{what} at {x}, {y}, outside the picture. The picture is {view.Width} by {view.Height}, " +
        $"so x goes from 0 to {view.Width - 1} and y from 0 to {view.Height - 1}.";

    /// <summary>"arrow, box or note".</summary>
    private static string Listed(IReadOnlyList<string> words) =>
        string.Join(", ", words.Take(words.Count - 1)) + " or " + words[^1];

    /// <summary>A wrong value as the brain wrote it, cut short and on one line so a huge value cannot flood the answer.</summary>
    private static string Shown(JsonElement value)
    {
        string raw = value.GetRawText().ReplaceLineEndings(" ");
        return raw.Length <= 40 ? raw : raw[..40] + "...";
    }
}
