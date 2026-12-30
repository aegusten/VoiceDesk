using System.Runtime.InteropServices;

namespace VoiceDesk.Core.Win;

/// <summary>
/// The real screen, read through GDI. Windows that set WDA_EXCLUDEFROMCAPTURE on themselves are
/// left out of these pictures by Windows itself, which is how the bar stays out of them.
/// </summary>
public sealed class WinScreen : IScreen
{
    /// <summary>The main screen. Real pixels as long as the program is DPI aware, which its manifest says.</summary>
    public ScreenBox Bounds => new(0, 0, Native.GetSystemMetrics(Native.SM_CXSCREEN), Native.GetSystemMetrics(Native.SM_CYSCREEN));

    public Frame Grab(ScreenBox area, int width, int height)
    {
        IntPtr screen = Native.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw new InvalidOperationException("The screen could not be opened for reading.");
        try
        {
            return Copy(screen, area, width, height);
        }
        finally
        {
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>
    /// Copies an area of a drawing surface into raw pixels: top row first, 4 bytes per pixel (blue,
    /// green, red, unused). Apart from Grab only the tests call it, with a picture in memory in
    /// place of the screen.
    /// </summary>
    internal static Frame Copy(IntPtr source, ScreenBox area, int width, int height)
    {
        if (area.Width <= 0 || area.Height <= 0 || width <= 0 || height <= 0)
            throw new ArgumentException("The area and the picture both need a size.");
        if ((long)width * height * 4 > int.MaxValue)
            throw new ArgumentException("The picture is too large.");

        IntPtr memory = IntPtr.Zero, bitmap = IntPtr.Zero, before = IntPtr.Zero;
        try
        {
            memory = Native.CreateCompatibleDC(source);
            if (memory == IntPtr.Zero) throw new InvalidOperationException("No memory surface could be made for the picture.");

            // A negative height asks for the top row first.
            var info = new Native.BITMAPINFO
            {
                bmiHeader = new Native.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = Native.BI_RGB,
                },
            };
            bitmap = Native.CreateDIBSection(memory, ref info, Native.DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("No memory could be had for the picture.");
            before = Native.SelectObject(memory, bitmap);

            // CAPTUREBLT brings in see-through windows that lie on top, which a plain copy leaves out.
            const uint how = Native.SRCCOPY | Native.CAPTUREBLT;
            bool copied;
            if (area.Width == width && area.Height == height)
            {
                copied = Native.BitBlt(memory, 0, 0, width, height, source, area.X, area.Y, how);
            }
            else
            {
                // HALFTONE blends the pixels it folds together, so small text stays readable. Windows
                // asks for the brush origin to be set again after this mode is chosen.
                Native.SetStretchBltMode(memory, Native.HALFTONE);
                Native.SetBrushOrgEx(memory, 0, 0, IntPtr.Zero);
                copied = Native.StretchBlt(memory, 0, 0, width, height, source, area.X, area.Y, area.Width, area.Height, how);
            }
            if (!copied) throw new InvalidOperationException($"The screen could not be read (error {Marshal.GetLastWin32Error()}).");

            Native.GdiFlush();
            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return new Frame(width, height, pixels);
        }
        finally
        {
            if (before != IntPtr.Zero) Native.SelectObject(memory, before);
            if (bitmap != IntPtr.Zero) Native.DeleteObject(bitmap);
            if (memory != IntPtr.Zero) Native.DeleteDC(memory);
        }
    }
}
