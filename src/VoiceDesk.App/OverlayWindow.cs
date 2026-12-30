using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VoiceDesk.Core;

namespace VoiceDesk.App;

/// <summary>
/// The drawing layer: a see-through window over the whole screen that shows the arrows, boxes and
/// notes of the brain. It is only looked at: clicks fall through it, it never has the keyboard and
/// it is left out of screen pictures. It is on the screen only while something is drawn.
/// </summary>
internal sealed class OverlayWindow : Window, IOverlay
{
    private readonly OverlayCanvas _canvas = new();
    private readonly DispatcherTimer _leave;
    private IntPtr _handle;
    private bool _closed;

    /// <summary>
    /// False before <see cref="Start"/>, and after it when Windows refused to leave the layer out of
    /// screen pictures. Then the brain can see the drawing: clear it before a picture is taken.
    /// </summary>
    internal bool LeftOutOfScreenPictures { get; private set; }

    /// <summary>What is drawn now.</summary>
    internal IReadOnlyList<Mark> Marks => _canvas.Marks;

    public OverlayWindow()
    {
        Title = "VoiceDesk drawing";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        Content = _canvas;

        // The window leaves the screen a moment after the drawing does. Windows keeps the last picture of
        // a hidden see-through window and shows it again first, so that picture has to be the empty one.
        _leave = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
        _leave.Tick += (_, _) => Leave();
    }

    /// <summary>
    /// Gives the layer its window, still hidden. Call it once, on the thread that made the layer.
    /// Without it the layer keeps what it is told to draw but never comes on the screen.
    /// </summary>
    public void Start()
    {
        if (_closed || _handle != IntPtr.Zero) return;
        new WindowInteropHelper(this).EnsureHandle();
    }

    /// <summary>
    /// Draws these shapes in place of what was drawn before, over the screen of the view. May be
    /// called from any thread. The layer comes on the screen by itself and takes no keyboard.
    /// </summary>
    public void Show(IReadOnlyList<Shape> shapes, View view)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Show(shapes, view));
            return;
        }

        if (_closed) return;
        if (shapes == null || shapes.Count == 0 || view == null)
        {
            Wipe();
            return;
        }

        // First onto its screen, so the scale read next is the scale of that screen.
        if (_handle != IntPtr.Zero) WindowNative.Cover(_handle, view.Screen);
        IReadOnlyList<Mark> marks = OverlayRules.Plan(shapes, view, VisualTreeHelper.GetDpi(this).DpiScaleX);
        if (marks.Count == 0)
        {
            Wipe();
            return;
        }

        _leave.Stop();
        _canvas.Draw(marks);
        if (_handle == IntPtr.Zero) return;

        if (!IsVisible) Show();
        // Again, in real pixels: showing a window may move or size it by rules of its own.
        WindowNative.Cover(_handle, view.Screen);
    }

    /// <summary>Wipes the drawing and takes the layer off the screen. May be called from any thread.</summary>
    public void Clear()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(Clear);
            return;
        }

        Wipe();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        WindowNative.AddStyles(_handle, WindowNative.Transparent | WindowNative.Layered | WindowNative.NoActivate | WindowNative.ToolWindow);
        LeftOutOfScreenPictures = WindowNative.LeaveOutOfScreenPictures(_handle);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _leave.Stop();
        _canvas.Draw(null);
        base.OnClosed(e);
    }

    private void Wipe()
    {
        _canvas.Draw(null);
        if (!_closed && IsVisible) _leave.Start();
    }

    private void Leave()
    {
        _leave.Stop();
        if (!_closed && IsVisible && _canvas.Marks.Count == 0) Hide();
    }
}
