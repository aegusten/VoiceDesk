using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VoiceDesk.Core;

/// <summary>A rectangle on the real screen, in real pixels.</summary>
public readonly record struct ScreenBox(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>Raw pixels, 4 bytes each (blue, green, red, unused), top row first.</summary>
public sealed class Frame
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Bgra { get; }

    public Frame(int width, int height, byte[] bgra)
    {
        if (width <= 0 || height <= 0 || bgra.Length != width * height * 4)
            throw new ArgumentException("The pixels do not fit the size.");
        Width = width;
        Height = height;
        Bgra = bgra;
    }
}

/// <summary>A picture packed for sending to the brain.</summary>
public sealed record Picture(byte[] Bytes, string MediaType, int Width, int Height);

/// <summary>
/// How the real screen maps to the smaller picture the brain sees. The brain names points in the
/// picture; the mouse needs points on the screen.
/// </summary>
public sealed class View
{
    /// <summary>The longest side a picture may have, and the most picture tokens, for the models used here.</summary>
    public const int LongestAllowed = 2576, MostTokens = 4784;

    public ScreenBox Screen { get; }
    public int Width { get; }
    public int Height { get; }

    /// <summary>Picture size divided by screen size. 1 when nothing is scaled.</summary>
    public double Scale { get; }

    public View(ScreenBox screen, int longestSide)
    {
        if (screen.Width <= 0 || screen.Height <= 0) throw new ArgumentException("The screen has no size.");
        Screen = screen;
        int limit = Math.Clamp(longestSide, 320, LongestAllowed);
        double scale = Math.Min(1.0, (double)limit / Math.Max(screen.Width, screen.Height));
        (Width, Height) = Sized(screen, scale);

        // The other limit of the models: a picture costs one token per 28 x 28 pixels.
        while (Tokens(Width, Height) > MostTokens)
        {
            scale *= 0.97;
            (Width, Height) = Sized(screen, scale);
        }

        Scale = (double)Width / screen.Width;
    }

    private static (int, int) Sized(ScreenBox s, double scale) =>
        (Math.Max(1, (int)Math.Round(s.Width * scale)), Math.Max(1, (int)Math.Round(s.Height * scale)));

    public static int Tokens(int width, int height) => (int)(Math.Ceiling(width / 28.0) * Math.Ceiling(height / 28.0));

    public bool Holds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

    /// <summary>The middle of a picture pixel, on the real screen.</summary>
    public (int X, int Y) ToScreen(int x, int y)
    {
        int sx = Screen.X + (int)((x + 0.5) * Screen.Width / Width);
        int sy = Screen.Y + (int)((y + 0.5) * Screen.Height / Height);
        return (Math.Clamp(sx, Screen.X, Screen.Right - 1), Math.Clamp(sy, Screen.Y, Screen.Bottom - 1));
    }

    public (int X, int Y) ToPicture(int screenX, int screenY)
    {
        int x = (int)((screenX - Screen.X) * (double)Width / Screen.Width);
        int y = (int)((screenY - Screen.Y) * (double)Height / Screen.Height);
        return (Math.Clamp(x, 0, Width - 1), Math.Clamp(y, 0, Height - 1));
    }

    /// <summary>A box in the picture, corner to corner, as a box on the real screen.</summary>
    public ScreenBox ToScreen(int x0, int y0, int x1, int y1)
    {
        int left = Screen.X + (int)Math.Floor(x0 * (double)Screen.Width / Width);
        int top = Screen.Y + (int)Math.Floor(y0 * (double)Screen.Height / Height);
        int right = Screen.X + (int)Math.Ceiling(x1 * (double)Screen.Width / Width);
        int bottom = Screen.Y + (int)Math.Ceiling(y1 * (double)Screen.Height / Height);
        left = Math.Clamp(left, Screen.X, Screen.Right - 1);
        top = Math.Clamp(top, Screen.Y, Screen.Bottom - 1);
        right = Math.Clamp(right, left + 1, Screen.Right);
        bottom = Math.Clamp(bottom, top + 1, Screen.Bottom);
        return new ScreenBox(left, top, right - left, bottom - top);
    }
}

public static class PictureCodec
{
    /// <summary>Packs raw pixels as JPEG. Screen text stays readable from quality 75 up, at a fifth of the size of PNG.</summary>
    public static Picture Jpeg(Frame frame, int quality)
    {
        var source = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null, frame.Bgra, frame.Width * 4);
        var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 30, 100) };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        return new Picture(memory.ToArray(), "image/jpeg", frame.Width, frame.Height);
    }
}
