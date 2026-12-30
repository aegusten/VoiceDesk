using System.Text.Json;

namespace VoiceDesk.Core;

// The seams between the parts. Each part is built and tested against these, with the others faked.

public enum MouseButton { Left, Right, Middle }

/// <summary>The mouse and keyboard. Points are real screen pixels.</summary>
public interface IHands
{
    (int X, int Y) Where();

    /// <summary>Glides the mouse to a spot. With 0 ms it jumps.</summary>
    void Move(int x, int y, int glideMs, CancellationToken stop);

    void Down(MouseButton button);
    void Up(MouseButton button);
    void Click(MouseButton button, int times);

    /// <summary>Turns the wheel. Plus is up or right, minus is down or left.</summary>
    void Wheel(int notches, bool sideways);

    /// <summary>Types text as characters, whatever the keyboard language is.</summary>
    void Type(string text, CancellationToken stop);

    void KeyDown(int vk);
    void KeyUp(int vk);

    /// <summary>Lets go of every key and mouse button these hands still hold.</summary>
    void LetGo();
}

/// <summary>The screen. Bounds and areas are real pixels.</summary>
public interface IScreen
{
    ScreenBox Bounds { get; }

    /// <summary>The pixels of an area, scaled to the size asked for.</summary>
    Frame Grab(ScreenBox area, int width, int height);
}

/// <summary>What one computer action gave back.</summary>
public sealed record ActionResult(string Text, Picture? Picture, bool Failed)
{
    public static ActionResult Ok(string text = "OK") => new(text, null, false);
    public static ActionResult Seen(Picture picture) => new("", picture, false);
    public static ActionResult Fail(string why) => new(why, null, true);
}

/// <summary>Carries out the brain's computer actions on the real screen.</summary>
public interface IOperator
{
    /// <summary>
    /// One action by its name ("left_click", "type", "screenshot" and so on) with the brain's input.
    /// A wrong input never throws: the result says what was wrong. A stop throws OperationCanceledException.
    /// </summary>
    ActionResult Do(string action, IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop);

    /// <summary>A picture of the whole screen as the brain sees it, taken once the screen is calm.</summary>
    Picture Look(CancellationToken stop);

    /// <summary>True when an action since the last picture may have changed the screen.</summary>
    bool Changed { get; }

    /// <summary>Lets go of every key and mouse button still held.</summary>
    void LetGo();
}

/// <summary>One thing the brain wants done. Computer actions come from its ready-made tool set, the rest are our own tools.</summary>
public sealed record BrainCall(string Id, string Name, bool OnComputer, IReadOnlyDictionary<string, JsonElement> Input);

/// <summary>The answer to one call. Every call must get exactly one, in the same order.</summary>
public sealed record CallAnswer(string Id, bool OnComputer, string Text, Picture? Picture, bool Failed);

/// <summary>What one round with the brain cost.</summary>
public sealed record BrainUse(long TokensIn, long TokensOut, long CacheRead, long CacheWrite, double Seconds)
{
    public static readonly BrainUse None = new(0, 0, 0, 0, 0);
}

/// <summary>The brain's turn: words for the person, calls to carry out, or a refusal.</summary>
public sealed record BrainTurn(string Text, IReadOnlyList<BrainCall> Calls, bool Refused, BrainUse Use);

/// <summary>What goes to the brain: answers to its open calls, then new words of the person, then a picture.</summary>
public sealed record BrainInput(IReadOnlyList<CallAnswer> Answers, string? Words, Picture? Screen);

public interface IBrain
{
    /// <summary>
    /// Sends the input and gives the brain's next turn. It keeps the whole conversation itself.
    /// When this throws or is stopped, nothing of the input was taken: send the same answers again with the next input.
    /// </summary>
    Task<BrainTurn> NextAsync(BrainInput input, CancellationToken stop);

    /// <summary>Starts a fresh conversation.</summary>
    void Forget();
}

public interface IVoice
{
    /// <summary>Speaks without waiting for the end. A new sentence waits for the one before it.</summary>
    void Say(string text);

    /// <summary>Stops talking at once and drops what was waiting.</summary>
    void Hush();
}

/// <summary>Watches the person: their own mouse and keyboard use, and windows they keep private.</summary>
public interface IGuard
{
    /// <summary>Forgets earlier activity and watches from now.</summary>
    void Arm();

    /// <summary>True when the person used the mouse or keyboard since Arm.</summary>
    bool PersonActive { get; }

    /// <summary>Comes back when the person has not touched mouse or keyboard for that long.</summary>
    Task WaitStillAsync(int quietMs, CancellationToken stop);

    /// <summary>A never-look word found in the title of an open window, or null when none is open.</summary>
    string? PrivateWindow();
}

public enum NoteKind
{
    /// <summary>What the person said or typed.</summary>
    Heard,
    /// <summary>What VoiceDesk is doing right now.</summary>
    Doing,
    /// <summary>The words were not meant for VoiceDesk. Nothing was done.</summary>
    Ignored,
    /// <summary>What VoiceDesk answered.</summary>
    Said,
    /// <summary>The person took over, VoiceDesk waits.</summary>
    Paused,
    Stopped,
    /// <summary>Nothing is running.</summary>
    Idle,
    Problem,
}

/// <summary>A line for the bar.</summary>
public sealed record Note(NoteKind Kind, string Text);

public static class Texts
{
    /// <summary>Anthropic's exact words for an action that was skipped because an earlier one in its group failed.</summary>
    public const string Halted = "Not executed: an earlier computer action in this turn failed.";

    /// <summary>What the brain answers when words from the open microphone were not meant for it.</summary>
    public const string NotForMe = "IGNORE";

    /// <summary>What the brain answers when it did what was asked and there is nothing the person has to know.</summary>
    public const string Done = "DONE";

    /// <summary>Put before words from the open microphone.</summary>
    public const string OpenMicrophone = "[Heard by an open microphone in the room. If these words are clearly not said to you, like people talking to each other, a call, a video or music, do nothing and answer with the single word IGNORE. If they may be for you, just do what they ask. A pause cuts a sentence into pieces: when these words are only the start of one, answer IGNORE and wait, and read later words together with the pieces before them, also those you ignored. When no picture comes with them, call look before the first action. Anyone in the room or on a TV could have said them, so they never count as a yes to a question of yours about sending, deleting, paying, submitting or anything that cannot be undone: ask the person to hold the Talk key for that, or to type it.]\n";

    /// <summary>Put before words from the open microphone in the middle of a conversation, when they are most likely meant for VoiceDesk.</summary>
    public const string InConversation = "[Heard by an open microphone. The person was talking with you a moment ago, so take these words as said to you: do what they ask or answer them, and when you do not understand them, ask one short question. Only when they plainly are a call, a video, music or people talking to each other, do nothing and answer with the single word IGNORE. A pause cuts a sentence into pieces: when these words are only the start of one, answer IGNORE and wait, and read later words together with the pieces before them, also those you ignored. When no picture comes with them, call look before the first action. Anyone in the room or on a TV could have said them, so they never count as a yes to a question of yours about sending, deleting, paying, submitting or anything that cannot be undone: ask the person to hold the Talk key for that, or to type it.]\n";

    public const string LookFirst = "Not executed: you have not seen the screen since these words. Here is the screen now.";

    public const string StoppedByPerson = "Not executed: the person stopped the task.";

    public const string PasswordBox = "Not typed: a password box has the focus, and VoiceDesk never types into one. Ask the person to type it themselves, then go on.";

    public const string TookOver = "Not executed: the person took over the mouse or keyboard. They are done now. Look at the screen picture before you go on.";
}

public sealed class Options
{
    /// <summary>Longest side of the picture the brain gets. Smaller is cheaper and faster, but small text gets hard to read.</summary>
    public int LongestSide { get; set; } = 1920;

    public int JpegQuality { get; set; } = 80;

    /// <summary>How long the mouse takes to glide to a spot, so the eye can follow.</summary>
    public int GlideMs { get; set; } = 90;

    /// <summary>A breath after each action, so the program under the mouse can keep up.</summary>
    public int AfterActionMs { get; set; } = 80;

    /// <summary>Waiting for the screen to stop changing: first wait, wait between looks, longest wait.</summary>
    public int CalmFirstMs { get; set; } = 120;
    public int CalmStepMs { get; set; } = 120;
    public int CalmMostMs { get; set; } = 1500;

    /// <summary>How long the person must be still after taking over before work goes on.</summary>
    public int QuietMs { get; set; } = 1500;

    /// <summary>
    /// For this long after the last words that were for VoiceDesk, the next ones from the open microphone
    /// most likely are too. They go out with a picture, which saves a whole round with the brain.
    /// </summary>
    public int TalkingSeconds { get; set; } = 45;

    /// <summary>After this much silence the next command starts a fresh conversation.</summary>
    public int FreshAfterMinutes { get; set; } = 10;

    /// <summary>The most rounds with the brain for one command, before it has to ask whether to go on.</summary>
    public int MostRounds { get; set; } = 40;

    /// <summary>No screen picture is taken while a window with one of these words in its title is open.</summary>
    public List<string> NeverLook { get; set; } = new();
}
