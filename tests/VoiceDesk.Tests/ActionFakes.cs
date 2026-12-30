namespace VoiceDesk.Tests;

// More stand-ins, for the tests of the computer actions and of the wait for a calm screen.

/// <summary>
/// Passes everything on to other hands and keeps how long each mouse move was told to glide.
/// FakeHands writes down where the mouse went, but not how fast.
/// </summary>
internal sealed class GlideWatch : IHands
{
    private readonly IHands _hands;

    public GlideWatch(IHands hands) => _hands = hands;

    /// <summary>The glide time of every move, in order.</summary>
    public List<int> Glides { get; } = new();

    public (int X, int Y) Where() => _hands.Where();

    public void Move(int x, int y, int glideMs, CancellationToken stop)
    {
        Glides.Add(glideMs);
        _hands.Move(x, y, glideMs, stop);
    }

    public void Down(MouseButton button) => _hands.Down(button);
    public void Up(MouseButton button) => _hands.Up(button);
    public void Click(MouseButton button, int times) => _hands.Click(button, times);
    public void Wheel(int notches, bool sideways) => _hands.Wheel(notches, sideways);
    public void Type(string text, CancellationToken stop) => _hands.Type(text, stop);
    public void KeyDown(int vk) => _hands.KeyDown(vk);
    public void KeyUp(int vk) => _hands.KeyUp(vk);
    public void LetGo() => _hands.LetGo();
}

/// <summary>A screen whose pictures a test paints pixel by pixel, to pretend that small spots of it change.</summary>
internal sealed class PaintedScreen : IScreen
{
    public ScreenBox Bounds { get; set; } = new(0, 0, 2560, 1440);
    public List<(ScreenBox Area, int Width, int Height)> Grabs { get; } = new();

    /// <summary>Paints the picture of each grab (by its number, from 0). The pixels start out all zero.</summary>
    public Action<int, byte[]>? Paint;

    public Frame Grab(ScreenBox area, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        Paint?.Invoke(Grabs.Count, pixels);
        Grabs.Add((area, width, height));
        return new Frame(width, height, pixels);
    }
}
