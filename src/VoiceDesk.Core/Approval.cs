namespace VoiceDesk.Core;

// The seams of the approval lock: what is read from the screen, and how the person is asked.

/// <summary>What sort of thing is under the mouse or has the keyboard, as far as the lock cares.</summary>
public enum PartKind
{
    /// <summary>Anything else: a link, a row, a picture, a pane.</summary>
    Other,
    /// <summary>A button or a menu item: a click does what its name says.</summary>
    Button,
    /// <summary>A tick box, a tab, a scroll bar: a click on it can be taken back.</summary>
    Inert,
    /// <summary>A place to type in, a whole editor too.</summary>
    TextBox,
    /// <summary>A page that is read and not typed into.</summary>
    Document,
}

/// <summary>One part of the screen as Windows describes it, never as the brain does.</summary>
public sealed record ScreenPart
{
    /// <summary>False when the program did not answer in time or the question failed.</summary>
    public bool Read { get; init; } = true;

    public PartKind Kind { get; init; }
    public string Name { get; init; } = "";

    /// <summary>The title of the window it is in.</summary>
    public string Window { get; init; } = "";

    /// <summary>The program of that window, in small letters and without ".exe".</summary>
    public string Program { get; init; } = "";

    /// <summary>Tells two parts with the same name apart. Empty when Windows gives none.</summary>
    public string Id { get; init; } = "";

    /// <summary>The title and the words of the dialog it is in. Null when it is in none.</summary>
    public string? Dialog { get; init; }

    /// <summary>The button Return presses while the keyboard is elsewhere in the dialog. Null when not known.</summary>
    public string? DefaultButton { get; init; }

    public bool Terminal { get; init; }

    /// <summary>It is a window, a list or a page, and not one thing in it.</summary>
    public bool Whole { get; init; }

    /// <summary>The last lines a terminal shows, the newest last.</summary>
    public IReadOnlyList<string> Lines { get; init; } = Array.Empty<string>();

    public static ScreenPart Unread(string window) => new() { Read = false, Window = window };
}

/// <summary>Reads names from the screen. Never throws and never takes long: what cannot be read comes back as unread.</summary>
public interface INames
{
    ScreenPart At(int x, int y);

    /// <summary>What has the keyboard. With nothing focused it is a part without a name.</summary>
    ScreenPart Focus();

    /// <summary>Wakes the program in front, without waiting: browsers build their names only once somebody asks.</summary>
    void Wake();
}

/// <summary>What the person is shown: what will happen and in which window.</summary>
public sealed record Question(string What, string Where);

public enum Verdict
{
    Refused,
    Allowed,
    /// <summary>The person did something else instead of answering.</summary>
    TookOver,
}

public interface IApprover
{
    /// <summary>
    /// Asks the person and gives their answer. The question is off the screen when this comes back. The
    /// token ends the wait: the person stopped the task, or gave no answer in time.
    /// </summary>
    Task<Verdict> AskAsync(Question question, CancellationToken stop);
}
