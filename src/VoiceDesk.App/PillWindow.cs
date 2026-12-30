using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using VoiceDesk.Core;

namespace VoiceDesk.App;

/// <summary>
/// The whole of VoiceDesk on the screen: a small pill with a state mark, a microphone switch, a
/// keyboard button and, while something runs, a stop button. It is dragged by any part that is no
/// button and stays where it is dropped. The words are not in it but next to it.
/// </summary>
internal sealed class PillWindow : Window
{
    private const string MicOn = "M8,1 A2.6,2.6 0 0 1 10.6,3.6 V7.6 A2.6,2.6 0 0 1 5.4,7.6 V3.6 A2.6,2.6 0 0 1 8,1 Z M3.2,7.4 A4.8,4.8 0 0 0 12.8,7.4 M8,12.2 V15 M5.4,15 H10.6";
    private const string MicOff = MicOn + " M2,1.5 L14,14.5";
    private const string Keys = "M1.5,4 H14.5 V12.5 H1.5 Z M4,6.6 H4.6 M7.2,6.6 H7.8 M10.4,6.6 H11 M4.6,9.9 H11.4";
    private const string Square = "M4,4 H12 V12 H4 Z";

    private static readonly Brush Bright = Solid(0xF2, 0xF3, 0xF5);
    private static readonly Brush On = Solid(0x3D, 0xDC, 0x84);
    private static readonly Brush Red = Solid(0xFF, 0x6B, 0x63);

    private readonly CaptionWindow _captions = new();
    private readonly Ellipse _mark = new() { Width = 12, Height = 12, Margin = new Thickness(6, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _mic, _keys, _stop;
    private readonly TextBox _box;
    private readonly DispatcherTimer _back = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    private PillState _state;
    private bool _live, _hearing, _speaking, _placed, _running;
    private volatile bool _typing;
    private IntPtr _handle;

    /// <summary>The window that had the keyboard before the person opened the text box.</summary>
    private IntPtr _before;

    /// <summary>All of these come on the thread of the pill: do not block it.</summary>
    public event Action<string>? Typed;
    public event Action? StopClicked;
    public event Action<bool>? LiveToggled;
    public event Action<double, double>? MovedTo;

    /// <summary>The text box was opened or closed. <see cref="IsTyping"/> says which, from any thread.</summary>
    public event Action<bool>? Typing;
    public bool IsTyping => _typing;

    public bool LeftOutOfScreenPictures { get; private set; }

    public PillWindow()
    {
        Title = "VoiceDesk";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Segoe UI");

        _mic = Icon("micButton", MicOff, "Turn the microphone on", () => LiveToggled?.Invoke(!_live));
        _keys = Icon("keyboardButton", Keys, "Type instead", ToggleBox);
        _stop = Icon("stopButton", Square, "Stop (or press Esc twice)", () => StopClicked?.Invoke());
        _stop.Foreground = Red;
        _stop.Visibility = Visibility.Collapsed;

        _box = new TextBox
        {
            Width = 260,
            Margin = new Thickness(6, 0, 8, 0),
            FontSize = 14,
            Foreground = Bright,
            CaretBrush = Bright,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _box.PreviewMouseDown += (_, _) => TakeKeyboard();
        _box.PreviewKeyDown += (_, e) => e.Handled = BoxKey(e.Key);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 32 };
        foreach (UIElement part in new UIElement[] { _mark, _mic, _keys, _box, _stop }) row.Children.Add(part);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x1B, 0x1C, 0x20)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(6, 3, 6, 3),
            Cursor = Cursors.SizeAll,
            Child = row,
        };

        AutomationProperties.SetAutomationId(_box, "commandBox");
        AutomationProperties.SetName(_box, "Type a command");
        AutomationProperties.SetAutomationId(_mark, "stateMark");

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            DragMove(); // comes back when the button is let go
            Settle();
            MovedTo?.Invoke(Left, Top);
        };
        LocationChanged += (_, _) => PlaceCaptions();
        SizeChanged += (_, _) => Settle();
        _captions.SizeChanged += (_, _) => PlaceCaptions();
        _back.Tick += (_, _) => ComeBack();
        // A smaller or unplugged screen must not leave the pill outside of it.
        EventHandler changed = (_, _) => Dispatcher.BeginInvoke(Settle);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += changed;
        Closed += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= changed;
            _captions.Close();
        };
        Paint();
    }

    internal CaptionWindow Captions => _captions;

    /// <summary>The place the pill and its words take up now, so that a question can go next to them.</summary>
    internal Rect Taken
    {
        get
        {
            var all = new Rect(Left, Top, ActualWidth, ActualHeight);
            if (_captions.Opacity > 0 && _captions.ActualWidth > 0)
                all.Union(new Rect(_captions.Left, _captions.Top, _captions.ActualWidth, _captions.ActualHeight));
            return all;
        }
    }

    /// <summary>Puts the pill at its saved place, or at the bottom middle. Call it before the window is shown.</summary>
    public void PlaceAt(double? left, double? top)
    {
        ((UIElement)Content).Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Point at = PillRules.Start(SystemParameters.WorkArea, ((UIElement)Content).DesiredSize, left, top);
        (Left, Top, _placed) = (at.X, at.Y, true);
    }

    /// <summary>Shows a note from the loop. May be called from any thread.</summary>
    public void Show(Note note) => Ui(() =>
    {
        switch (note.Kind)
        {
            case NoteKind.Heard:
                CloseBox();
                _running = true;
                _state = PillState.Working;
                _captions.Heard(note.Text);
                break;
            case NoteKind.Doing:
                _state = PillState.Working;
                _captions.Says(note.Text);
                break;
            case NoteKind.Ignored:
                _captions.Leave();
                break;
            case NoteKind.Said:
                _captions.Says(note.Text);
                break;
            case NoteKind.Paused:
                _state = PillState.Paused;
                _captions.Says(note.Text);
                break;
            case NoteKind.Stopped:
                _captions.Says(note.Text);
                break;
            case NoteKind.Problem:
                _state = PillState.Problem;
                _captions.Says(note.Text, problem: true);
                break;
            case NoteKind.Idle:
                _running = false;
                if (note.Text.Length > 0) _captions.Says(note.Text);
                // A problem stays on the mark until the next command.
                if (_state != PillState.Problem) _state = PillState.Idle;
                if (!_speaking) _captions.Finish();
                break;
        }
        Paint();
    });

    /// <summary>Speech is coming in right now. May be called from any thread.</summary>
    public void Listening(bool on) => Ui(() =>
    {
        _hearing = on;
        Paint();
    });

    public void SetLive(bool on) => Ui(() =>
    {
        _live = on;
        if (!on) _hearing = false;
        Paint();
    });

    public void SetSpeaking(bool on) => Ui(() =>
    {
        if (_speaking && !on && _state != PillState.Working) _captions.Finish();
        _speaking = on;
        Paint();
    });

    /// <summary>
    /// Call this with the real screen point before the mouse of VoiceDesk acts there. When the pill is
    /// in the way it turns to glass for a moment: clicks fall through it, and it stays where the
    /// person put it. May be called from any thread; when it returns, the way is free.
    /// </summary>
    public void StepAside(int screenX, int screenY)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => StepAside(screenX, screenY));
            return;
        }
        if (_handle == IntPtr.Zero || WindowNative.Place(_handle) is not { } here) return;
        if (!PillRules.IsNear(here, screenX, screenY)) return;
        WindowNative.AddStyles(_handle, WindowNative.Transparent);
        Opacity = 0.25;
        _back.Stop();
        _back.Start();
    }

    private void ComeBack()
    {
        _back.Stop();
        Opacity = 1;
        if (_handle != IntPtr.Zero) WindowNative.DropStyles(_handle, WindowNative.Transparent);
    }

    /// <summary>What a key in the text box does. True when the box must not see it.</summary>
    internal bool BoxKey(Key key)
    {
        if (key == Key.Escape)
        {
            CloseBox();
            return true;
        }
        if (key != Key.Enter) return false;

        string text = _box.Text.Trim();
        _box.Clear();
        if (text.Length == 0) return true;
        // First the keyboard goes back, then the work starts: the first key VoiceDesk presses must not land here.
        CloseBox();
        Typed?.Invoke(text);
        return true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        WindowNative.AddStyles(_handle, WindowNative.NoActivate | WindowNative.ToolWindow);
        LeftOutOfScreenPictures = WindowNative.LeaveOutOfScreenPictures(_handle);
        _captions.Show();
        PlaceCaptions();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        _before = IntPtr.Zero;
        if (_handle != IntPtr.Zero) WindowNative.AddStyles(_handle, WindowNative.NoActivate);
        // The person went to another window. An open box would keep the microphone on hold unseen. The
        // keyboard is not handed back: it already went where the person clicked.
        HideBox();
    }

    private void ToggleBox()
    {
        if (_box.Visibility == Visibility.Visible)
        {
            CloseBox();
            return;
        }
        _box.Visibility = Visibility.Visible;
        _typing = true;
        Typing?.Invoke(true);
        TakeKeyboard();
        // The box takes the keyboard once it is laid out.
        Dispatcher.BeginInvoke(() => _box.Focus(), DispatcherPriority.Input);
    }

    private void CloseBox()
    {
        HandBack();
        HideBox();
    }

    private void HideBox()
    {
        _box.Visibility = Visibility.Collapsed;
        if (!_typing) return;
        _typing = false;
        Typing?.Invoke(false);
    }

    private void TakeKeyboard()
    {
        if (_handle == IntPtr.Zero) return;
        IntPtr front = WindowNative.GetForegroundWindow();
        if (front == _handle) return;
        _before = front;
        // WPF gives no keyboard focus inside a window that may not be active, so the mark comes off while the person types.
        WindowNative.DropStyles(_handle, WindowNative.NoActivate);
        WindowNative.SetForegroundWindow(_handle);
    }

    private void HandBack()
    {
        IntPtr back = _before;
        _before = IntPtr.Zero;
        if (_handle == IntPtr.Zero || WindowNative.GetForegroundWindow() != _handle) return;
        Keyboard.ClearFocus();
        if (back == IntPtr.Zero || !WindowNative.SetForegroundWindow(back))
            WindowNative.SetForegroundWindow(WindowNative.GetShellWindow());
        WindowNative.AddStyles(_handle, WindowNative.NoActivate);
    }

    private void Paint()
    {
        Color color = PillRules.Mark(_state, _hearing, _speaking, _live);
        _mark.Fill = new SolidColorBrush(color);
        string word = PillRules.Word(_state, _hearing, _speaking, _live);
        _mark.ToolTip = word;
        AutomationProperties.SetName(_mark, word);

        bool moves = _hearing || _speaking || _state == PillState.Working;
        _mark.BeginAnimation(OpacityProperty, moves
            ? new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(_hearing ? 260 : 600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);

        ((Path)_mic.Content).Data = Geometry.Parse(_live ? MicOn : MicOff);
        _mic.Foreground = _live ? On : Bright;
        _mic.ToolTip = _live ? "Turn the microphone off" : "Turn the microphone on";
        AutomationProperties.SetName(_mic, (string)_mic.ToolTip);
        _stop.Visibility = _speaking || _running ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Keeps the pill on the screen after it grew or was dropped over the edge.</summary>
    private void Settle()
    {
        if (!_placed || ActualWidth <= 0) return;
        Point at = PillRules.Inside(SystemParameters.WorkArea, new Size(ActualWidth, ActualHeight), new Point(Left, Top));
        if (at.X != Left) Left = at.X;
        if (at.Y != Top) Top = at.Y;
        PlaceCaptions();
    }

    private void PlaceCaptions()
    {
        if (ActualWidth <= 0 || _captions.ActualWidth <= 0) return;
        Point at = PillRules.Captions(SystemParameters.WorkArea, new Rect(Left, Top, ActualWidth, ActualHeight),
            new Size(_captions.ActualWidth, _captions.ActualHeight));
        (_captions.Left, _captions.Top) = (at.X, at.Y);
    }

    private void Ui(Action work)
    {
        if (Dispatcher.CheckAccess()) work();
        else Dispatcher.BeginInvoke(work);
    }

    private static Button Icon(string id, string shape, string tip, Action click)
    {
        var icon = new Path
        {
            Data = Geometry.Parse(shape),
            StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 16,
            Height = 16,
            Stretch = Stretch.None,
        };
        var button = new Button
        {
            Content = icon,
            Width = 32,
            Height = 32,
            Foreground = Bright,
            Cursor = Cursors.Hand,
            // A button that can hold the keyboard would pull it away from the window the person works in.
            Focusable = false,
            ToolTip = tip,
            Style = RoundLook(),
        };
        icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = button });
        button.Click += (_, _) => click();
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, tip);
        return button;
    }

    private static Style RoundLook()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(Button)) { VisualTree = border }));
        style.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        var over = new Trigger { Property = IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(BackgroundProperty, Solid(0x3A, 0x3D, 0x43)));
        style.Triggers.Add(over);
        return style;
    }

    private static Brush Solid(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
