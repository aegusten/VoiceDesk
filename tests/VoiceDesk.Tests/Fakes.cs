using System.Text.Json;

namespace VoiceDesk.Tests;

// Stand-ins for the real mouse, screen, brain and voice. No test in the plain run touches the real ones.

internal static class Json
{
    /// <summary>The input of a brain call, from its JSON text.</summary>
    public static IReadOnlyDictionary<string, JsonElement> In(string json = "{}")
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }
}

/// <summary>Writes down everything the hands are told, as short lines.</summary>
internal sealed class FakeHands : IHands
{
    public List<string> Log { get; } = new();
    public (int X, int Y) At = (0, 0);

    /// <summary>Runs after each logged line, so a test can make something happen in the middle of an action.</summary>
    public Action<string>? After;

    private void Add(string line)
    {
        Log.Add(line);
        After?.Invoke(line);
    }

    public (int X, int Y) Where() => At;

    public void Move(int x, int y, int glideMs, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        At = (x, y);
        Add($"move {x},{y}");
    }

    public void Down(MouseButton button) => Add($"down {button}");
    public void Up(MouseButton button) => Add($"up {button}");
    public void Click(MouseButton button, int times) => Add($"click {button} x{times}");
    public void Wheel(int notches, bool sideways) => Add($"wheel {notches}{(sideways ? " sideways" : "")}");

    public void Type(string text, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        Add($"type {text}");
    }

    public void KeyDown(int vk) => Add($"keydown {vk:X2}");
    public void KeyUp(int vk) => Add($"keyup {vk:X2}");
    public void LetGo() => Add("letgo");
}

/// <summary>A screen of one flat color. Tests change the color to pretend the screen changed.</summary>
internal sealed class FakeScreen : IScreen
{
    public ScreenBox Bounds { get; set; } = new(0, 0, 2560, 1440);
    public List<(ScreenBox Area, int Width, int Height)> Grabs { get; } = new();

    /// <summary>The color of the next pictures. A test may also set <see cref="Next"/> for full control.</summary>
    public byte Shade;

    /// <summary>When set, gives the shade for each grab in turn (by its number, from 0).</summary>
    public Func<int, byte>? Next;

    public Frame Grab(ScreenBox area, int width, int height)
    {
        byte shade = Next != null ? Next(Grabs.Count) : Shade;
        Grabs.Add((area, width, height));
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, shade);
        return new Frame(width, height, pixels);
    }
}

/// <summary>Answers every action with OK and remembers what was asked.</summary>
internal sealed class FakeOperator : IOperator
{
    public List<string> Done { get; } = new();
    public int Looks;
    public int LetGoes;
    public bool Changed { get; set; }

    /// <summary>Decides the result of an action. Default: OK.</summary>
    public Func<string, IReadOnlyDictionary<string, JsonElement>, ActionResult>? Answer;

    /// <summary>Runs before each action, so a test can stop or take over in the middle of a group.</summary>
    public Action<string>? Before;

    public ActionResult Do(string action, IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop)
    {
        Before?.Invoke(action);
        stop.ThrowIfCancellationRequested();
        Done.Add(action);
        Changed = action is not ("screenshot" or "zoom" or "cursor_position" or "wait");
        return Answer?.Invoke(action, input) ?? ActionResult.Ok();
    }

    public Picture Look(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        Looks++;
        Changed = false;
        return new Picture(new byte[] { (byte)Looks }, "image/jpeg", 1920, 1080);
    }

    public void LetGo() => LetGoes++;
}

/// <summary>A brain that plays back turns written by the test and keeps what it was sent.</summary>
internal sealed class FakeBrain : IBrain
{
    public Queue<BrainTurn> Turns { get; } = new();
    public List<BrainInput> Got { get; } = new();
    public int Forgotten;

    /// <summary>Runs when the brain is asked, before it answers.</summary>
    public Func<BrainInput, CancellationToken, Task>? OnAsk;

    public async Task<BrainTurn> NextAsync(BrainInput input, CancellationToken stop)
    {
        Got.Add(input);
        if (OnAsk != null) await OnAsk(input, stop);
        stop.ThrowIfCancellationRequested();
        return Turns.Count > 0 ? Turns.Dequeue() : Says("Done.");
    }

    public void Forget() => Forgotten++;

    public static BrainTurn Says(string text) => new(text, Array.Empty<BrainCall>(), false, BrainUse.None);

    public static BrainTurn Does(params BrainCall[] calls) => new("", calls, false, BrainUse.None);

    private static int _id;

    /// <summary>A computer action, like the brain's tool set sends them.</summary>
    public static BrainCall Act(string name, string json = "{}") => new($"call_{++_id}", name, true, Json.In(json));

    /// <summary>One of our own tools, such as say.</summary>
    public static BrainCall Tool(string name, string json = "{}") => new($"call_{++_id}", name, false, Json.In(json));
}

internal sealed class FakeVoice : IVoice
{
    public List<string> Said { get; } = new();
    public int Hushes;
    public void Say(string text) => Said.Add(text);
    public void Hush() => Hushes++;
}

internal sealed class FakeGuard : IGuard
{
    public bool PersonActive { get; set; }
    public int Arms;
    public List<int> Waits { get; } = new();
    public string? Private;

    public void Arm()
    {
        Arms++;
        PersonActive = false;
    }

    public Task WaitStillAsync(int quietMs, CancellationToken stop)
    {
        Waits.Add(quietMs);
        PersonActive = false;
        return Task.CompletedTask;
    }

    public string? PrivateWindow() => Private;
}
