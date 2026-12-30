using System.Text.Json;

namespace VoiceDesk.Local;

/// <summary>One action the model asked for, already in the action names and picture pixels the Operator knows.</summary>
public sealed record ModelAction(string Name, IReadOnlyDictionary<string, JsonElement> Input);

/// <summary>
/// One answer of the model, read.
/// Text is for the person. Keep is what goes into the conversation as the model's own words.
/// Problem is null when the answer could be read, otherwise it says in plain words what was wrong.
/// Finished is set when the model ended the task: true for done, false for gave up.
/// Asks is true when the text is a question to the person and the task goes on with their answer.
/// Mouse is where this answer leaves the mouse, in the model's own units. Null when it does not move it.
/// </summary>
public sealed record ModelAnswer(
    string Text,
    IReadOnlyList<ModelAction> Actions,
    string Keep,
    string? Problem = null,
    bool? Finished = null,
    bool Asks = false,
    IReadOnlyList<double>? Mouse = null);

/// <summary>
/// How one family of models wants to be asked and how it answers. Each model on this PC writes its
/// actions in its own way and points in its own grid, so that part sits here and nowhere else.
/// </summary>
public interface IModelFormat
{
    /// <summary>The part of the instructions that tells the model which actions exist and how to write them.</summary>
    string HowToAnswer { get; }

    /// <summary>One or two lines, put with the rules, that tell the model which of its actions speak to the person.</summary>
    string HowToSpeak { get; }

    /// <summary>
    /// The words that open the conversation: what the person asked for, and the steps done before the
    /// pictures the model still sees. They stand in front of the oldest of those pictures.
    /// </summary>
    string Task(string request, IReadOnlyList<string> steps);

    /// <summary>
    /// Reads one answer. Never throws: an answer that cannot be used comes back with a Problem.
    /// Points are turned into pixels of the newest picture the model was given. A size of 0 means it has none.
    /// Mouse is where the model's earlier answers left the mouse, in its own units, or null when that is not known.
    /// </summary>
    ModelAnswer Read(string? content, bool cutOff, int pictureWidth, int pictureHeight, IReadOnlyList<double>? mouse);
}
